using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// Reads, from the run's own files and from the process that holds it, the facts a <see cref="TaskReadModel"/> carries as <see cref="OperationalView"/>: where the run
/// lives, whether a process holds it, where its agent waits for a person, whether a native conversation is recorded, how its process last ended and whether the working
/// tree still matches a pending ACCEPT. None of them is workflow state and none can change it. What cannot be read is reported as unavailable, never guessed or repaired.
/// </summary>
internal sealed class RunOperationalReader(CliServices services, RunStore store)
{
    public async Task<OperationalView> ReadAsync(TaskId runId, WorkflowTask task, CancellationToken cancellationToken)
    {
        var unavailable = new List<string>();

        var (metadata, metadataProblem) = store.ReadMetadata(runId);

        if (metadata is null && metadataProblem is not null)
            unavailable.Add($"run metadata: {metadataProblem}");

        var (outcome, outcomeProblem) = store.ReadOutcome(runId);

        if (outcome is null && outcomeProblem is not null && !outcomeProblem.Contains("missing", StringComparison.Ordinal))
            unavailable.Add($"last run result: {outcomeProblem}");

        var live = store.IsLive(runId);

        var view = new OperationalView
        {
            Project = metadata is null
                ? null
                : new ProjectView { Workspace = metadata.Workspace, ConfigPath = metadata.ConfigPath, ConfigSha256 = metadata.ConfigSha256, RunCreatedAt = metadata.CreatedAt },
            Liveness = live ? Liveness.Live : Liveness.NotLive,
            NativeInteraction = live && task.WorkflowState == WorkflowState.AwaitingHuman && task.PendingGate is null ? ReadNativeInteraction(runId) : null,
            NativeConversation = ReadConversation(runId, unavailable),
            LastProcess = outcome is null || outcome.IsSupersededBy(task) ? null : LastProcess(task, outcome),
            WorkingTree = await ReadWorkingTreeAsync(task, metadata, unavailable, cancellationToken).ConfigureAwait(false),
            ContinuationBaselineRecorded = ReadBaseline(runId, task),
            WhatFiles = await ReadFilesAsync(task, GateType.What, metadata, cancellationToken).ConfigureAwait(false),
            HowFiles = await ReadFilesAsync(task, GateType.How, metadata, cancellationToken).ConfigureAwait(false),
            Finalization = await ReadFinalizationAsync(task, metadata, cancellationToken).ConfigureAwait(false),
            FinalizationRecovery = await ReadFinalizationRecoveryAsync(task, metadata, cancellationToken).ConfigureAwait(false),
            Review = await ReadReviewAsync(task, cancellationToken).ConfigureAwait(false),
            Unavailable = unavailable,
        };

        return view with { UnavailableActions = await ReadUnavailableActionsAsync(task, metadata, view.FinalizationRecovery, cancellationToken).ConfigureAwait(false) };
    }

    /// <summary>The decisions known to be refused now: an answer and an approval, each by the same finding <c>aw status</c> prints.</summary>
    private async Task<IReadOnlyList<UnavailableActionView>> ReadUnavailableActionsAsync(WorkflowTask task, RunMetadata? metadata, FinalizationRecoveryView? recovery, CancellationToken cancellationToken)
    {
        var unavailable = new List<UnavailableActionView>();

        if (await AnswerAvailability.FindUnavailableAsync(services.SpecificationDocuments, task, metadata?.Workspace, recovery, cancellationToken).ConfigureAwait(false) is { } answer)
            unavailable.Add(answer);

        if (await ApprovalAvailability.FindUnavailableAsync(services.SpecificationDocuments, new RunSpecificationSnapshotStore(store), task, metadata?.Workspace, recovery, cancellationToken).ConfigureAwait(false) is { } approve)
            unavailable.Add(approve);

        return unavailable;
    }

    private NativeInteractionView? ReadNativeInteraction(TaskId runId)
    {
        var (record, _) = store.ReadNativeInteraction(runId);

        return record is null
            ? null
            : new NativeInteractionView
            {
                Kind = Format.Bounded(record.Kind, 40),
                Description = record.Description is null ? null : Format.Bounded(record.Description, NativeInteractionRecord.MaxDescriptionLength),
                HostSession = record.HostSession,
                Terminal = record.Terminal,
                ObservedAt = record.ObservedAt,
            };
    }

    private NativeConversationView ReadConversation(TaskId runId, List<string> unavailable)
    {
        try
        {
            return new RunConversationStore(store, services.Clock).Find(runId) is { } recorded
                ? new NativeConversationView { Recorded = true, Profile = recorded.Conversation.Profile.Value, Runtime = recorded.Conversation.Runtime }
                : new NativeConversationView { Recorded = false, Profile = null, Runtime = null };
        }
        catch (InvalidAgentConversationException e)
        {
            unavailable.Add($"native conversation: {e.Message}");

            return new NativeConversationView { Recorded = false, Profile = null, Runtime = null };
        }
    }

    private static LastProcessView LastProcess(WorkflowTask task, RunOutcomeRecord recorded) => new()
    {
        Outcome = recorded.Outcome,
        ExitCode = recorded.ExitCode,
        Reason = recorded.Reason,
        EndedAt = recorded.EndedAt,
        Continuation = recorded.Continuation,
        AgreesWithWorkflow = (recorded.Outcome == nameof(RunOutcome.Completed)) == (task.WorkflowState == WorkflowState.Completed),
    };

    /// <summary>The same check <c>aw status</c> prints for a pending ACCEPT gate: whether the working tree is still exactly the state that was verified.</summary>
    private async Task<WorkingTreeState> ReadWorkingTreeAsync(WorkflowTask task, RunMetadata? metadata, List<string> unavailable, CancellationToken cancellationToken)
    {
        if (task.PendingGate is not { Type: GateType.Accept } gate || metadata is null)
            return WorkingTreeState.NotChecked;

        var reviewed = task.ImplementationRevisions.FirstOrDefault(r => r.Id == gate.ImplementationRevisionId);

        if (reviewed is null)
            return WorkingTreeState.NotChecked;

        try
        {
            var now = await services.Workspace.CaptureAsync(metadata.Workspace, cancellationToken).ConfigureAwait(false);

            return now.Fingerprint == reviewed.Fingerprint ? WorkingTreeState.Unchanged : WorkingTreeState.Changed;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            unavailable.Add($"working tree: {e.Message}");

            return WorkingTreeState.NotChecked;
        }
    }

    /// <summary>The same comparison an approval, an ACCEPT and every turn that relies on a WHAT or HOW make: the files the gate named against the project's files now.</summary>
    private async Task<SpecificationFilesView?> ReadFilesAsync(WorkflowTask task, GateType stage, RunMetadata? metadata, CancellationToken cancellationToken)
    {
        if (SpecificationCurrency.ComparedGate(task, stage) is not { } gate || metadata is null)
            return null;

        var currency = await SpecificationCurrency.ObserveAsync(services.SpecificationDocuments, metadata.Workspace, task, gate, cancellationToken).ConfigureAwait(false);

        return new SpecificationFilesView { GateId = gate.Id.Value, Status = currency.Status, Differences = [.. currency.Differences] };
    }

    private async Task<FinalizationRecoveryView?> ReadFinalizationRecoveryAsync(WorkflowTask task, RunMetadata? metadata, CancellationToken cancellationToken)
        => metadata is null ? null : await new RunFinalizationReader(services, store).ReadRecoveryAsync(metadata.Workspace, task, cancellationToken).ConfigureAwait(false);

    /// <summary>What accepting the pending ACCEPT gate will do to the specifications, the same plan the acceptance applies.</summary>
    private async Task<FinalizationView?> ReadFinalizationAsync(WorkflowTask task, RunMetadata? metadata, CancellationToken cancellationToken)
        => await new RunFinalizationReader(services, store).ReadAsync(task, metadata, cancellationToken).ConfigureAwait(false) is { } plan ? FinalizationView.From(plan, task.IsAcceptanceEscalated) : null;

    /// <summary>The review of the pending WHAT or HOW gate: the same one <c>aw status</c> and <c>aw spec show --changes</c> print.</summary>
    private Task<ProposalReview?> ReadReviewAsync(WorkflowTask task, CancellationToken cancellationToken)
        => task.PendingGate is { Type: GateType.What or GateType.How } gate ? RunProposalReviewReader.TryReadAsync(store, task, gate, cancellationToken) : Task.FromResult<ProposalReview?>(null);

    private bool? ReadBaseline(TaskId runId, WorkflowTask task)
        => RecoverableContinuation.Find(task) is { } pending
            ? new ContinuationBaselineStore(store, services.Clock).Find(runId, pending.BaselineKey).Baseline is not null
            : null;
}
