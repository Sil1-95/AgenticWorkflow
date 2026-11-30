using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Direct;

// The file-backed WHAT and HOW. The project's files hold them; the controller reads them itself, offers a person exactly what it read, keeps a copy of those
// bytes, and relies on an approval only while the files still say what was approved. When they no longer do, the stage is reopened as any invalidated stage is.
public sealed partial class DirectPathRunner
{
    private const string DriftReason = "A person approved what the files said before; what they say now needs a person's approval before anything relies on it.";

    /// <summary>The prompt that continues the work, or the result that ends the run, after a WHAT or HOW proposal.</summary>
    private sealed record SignalStep(DirectRunResult? Stop, string? Reminder = null);

    /// <summary>A WHAT or HOW proposal that could not be offered for a reason its author can repair.</summary>
    private sealed class CandidateRejectedException(string problem) : Exception(problem);

    private ISpecificationDocumentReader SpecificationReader => (ISpecificationDocumentReader)_workspace;

    /// <summary>
    /// Whether a task's specification files can be taken into account: listed beside the workspace, read for a proposal, and what an unjudged turn may not change
    /// kept until it is judged.
    /// </summary>
    private bool CanSpecify => _workspace is IWorkspaceStateProvider and ISpecificationDocumentReader;

    /// <summary>
    /// Offers the WHAT the agent wrote: the files are read once, composed into the set the gate will name, kept byte for byte, and read again to establish that
    /// they held still. Only then is the gate opened, over exactly what was read. A candidate that cannot be offered records nothing and the agent is told why,
    /// while it has a turn left.
    /// </summary>
    private async Task<SignalStep> OpenWhatAsync(
        RunState run,
        AgentClarificationSupport support,
        AgentSessionId session,
        AgentTurnNumber turnNumber,
        int turn,
        bool turnsLeft,
        ImplementationState baseline,
        ImplementationState untouched,
        ImplementationState turnStart,
        DirectTaskDefinition definition,
        Actor actor,
        IReadOnlyList<AgentWhatSignal> proposals,
        CancellationToken ct)
    {
        if (definition.Specification is null)
        {
            return new SignalStep(Build(
                run,
                DirectRunStatus.ExecutionFailure,
                "what_unavailable: the agent proposed a WHAT, but this run names no place in the project for its files; nothing was recorded",
                run.Snapshot));
        }

        // A task gets its WHAT stage from what requires it or from what the agent reports, and only then a WHAT to write: a proposal does neither.
        if (!run.Snapshot!.Task.HasWhatStage)
        {
            run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));
            run.Notes.Add("the agent proposed a WHAT for a task that has no WHAT stage; nothing was recorded");

            return turnsLeft
                ? new SignalStep(null, DirectPathPrompts.WhatStageNotOpen())
                : new SignalStep(Build(run, DirectRunStatus.ExecutionFailure, "what_invalid: the agent proposed a WHAT for a task that has no WHAT stage. Nothing was recorded.", run.Snapshot));
        }

        var layout = definition.SpecificationFor(run.Snapshot!.Task)!;

        return await OpenCandidateAsync(
            run,
            turn,
            turnsLeft,
            session,
            ProposalStage.What,
            AgentWhatSignal.ToolName,
            layout,
            () => OpenProposalAsync(
                run, support, session, turnNumber, turn, baseline, untouched, turnStart, definition, AuthorityBeforeImplementation(run.Snapshot!.Task, definition, actor),
                ProposalStage.What, proposals.Count,
                () => CaptureWhatAsync(run, support, definition, layout, proposals[0], turnNumber, ct),
                (basis, gateId, proposal) => _tasks.OpenWhatGateAsync(basis, gateId, proposal, ct),
                ct)).ConfigureAwait(false);
    }

    /// <summary>
    /// Offers the design the agent wrote, against the intent that stands, exactly as <see cref="OpenWhatAsync"/> offers a WHAT: where an approved WHAT is part of
    /// that intent nothing is offered unless its files still say what was approved, and nothing is opened for a task whose HOW stage nothing opened.
    /// </summary>
    private async Task<SignalStep> OpenHowAsync(
        RunState run,
        AgentClarificationSupport support,
        AgentSessionId session,
        AgentTurnNumber turnNumber,
        int turn,
        bool turnsLeft,
        ImplementationState baseline,
        ImplementationState untouched,
        ImplementationState turnStart,
        DirectTaskDefinition definition,
        Actor actor,
        IReadOnlyList<AgentHowSignal> proposals,
        CancellationToken ct)
    {
        if (definition.Specification is null)
        {
            return new SignalStep(Build(
                run,
                DirectRunStatus.ExecutionFailure,
                "how_unavailable: the agent proposed a HOW, but this run names no place in the project for its files; nothing was recorded",
                run.Snapshot));
        }

        // As for the WHAT, a task gets its HOW stage from what requires it or from what the agent reports; a proposal does neither.
        if (!run.Snapshot!.Task.HasHowStage)
        {
            run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));
            run.Notes.Add("the agent proposed a HOW for a task that has no HOW stage; nothing was recorded");

            return turnsLeft
                ? new SignalStep(null, DirectPathPrompts.HowStageNotOpen())
                : new SignalStep(Build(run, DirectRunStatus.ExecutionFailure, "how_invalid: the agent proposed a HOW for a task that has no HOW stage. Nothing was recorded.", run.Snapshot));
        }

        // A design reaches this point only over a settled intent: where the task has a WHAT stage, that stage is approved.
        var basis = run.Snapshot.Task.CurrentHowBasis!;
        var what = run.Snapshot.Task.ApprovedWhat?.Artifacts;
        var layout = definition.SpecificationFor(run.Snapshot.Task)!;

        return await OpenCandidateAsync(
            run,
            turn,
            turnsLeft,
            session,
            ProposalStage.How,
            AgentHowSignal.ToolName,
            layout,
            () => OpenProposalAsync(
                run, support, session, turnNumber, turn, baseline, untouched, turnStart, definition, AuthorityBeforeImplementation(run.Snapshot!.Task, definition, actor),
                ProposalStage.How, proposals.Count,
                () => CaptureHowAsync(run, support, definition, layout, what, basis, proposals[0], turnNumber, ct),
                (snapshot, gateId, proposal) => _tasks.OpenHowGateAsync(snapshot, gateId, proposal, ct),
                ct)).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs <paramref name="open"/>. A candidate that cannot be offered records nothing and its author is told why, while it has a turn left.
    /// </summary>
    private async Task<SignalStep> OpenCandidateAsync(
        RunState run,
        int turn,
        bool turnsLeft,
        AgentSessionId session,
        ProposalStage stage,
        string tool,
        SpecificationLayout layout,
        Func<Task<DirectRunResult>> open)
    {
        try
        {
            return new SignalStep(await open().ConfigureAwait(false));
        }
        catch (CandidateRejectedException e)
        {
            run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));
            run.Notes.Add($"the agent's {stage.Label} proposal was not recorded: {e.Message}");

            return turnsLeft
                ? new SignalStep(null, DirectPathPrompts.ProposalNotRecorded(stage.Label, tool, layout, e.Message))
                : new SignalStep(Build(run, DirectRunStatus.ExecutionFailure, $"{stage.Name}_invalid: {e.Message} Nothing was recorded.", run.Snapshot));
        }
    }

    private Task<WhatProposal> CaptureWhatAsync(
        RunState run,
        AgentClarificationSupport support,
        DirectTaskDefinition definition,
        SpecificationLayout layout,
        AgentWhatSignal signal,
        AgentTurnNumber turnNumber,
        CancellationToken ct)
        => CaptureAsync(
            run,
            support,
            ProposalStage.What,
            async () =>
            {
                var candidate = WhatSets.Compose(layout, await ReadFilesAsync(definition, layout, ct).ConfigureAwait(false), signal.BaseSpecs);

                return (candidate.Set, candidate.Documents);
            },
            set => new WhatProposal(set, SurfaceOf(signal.Summary, signal.Decisions, path => set.Find(path)?.Path), turnNumber.Value),
            ct);

    private Task<HowProposal> CaptureHowAsync(
        RunState run,
        AgentClarificationSupport support,
        DirectTaskDefinition definition,
        SpecificationLayout layout,
        WhatArtifactSet? what,
        HowBasis basis,
        AgentHowSignal signal,
        AgentTurnNumber turnNumber,
        CancellationToken ct)
        => CaptureAsync(
            run,
            support,
            ProposalStage.How,
            async () =>
            {
                var documents = await ReadFilesAsync(definition, layout, ct).ConfigureAwait(false);

                // The same read answers for both: a design is never offered beside an approved WHAT the files no longer say.
                if (what is not null && WhatSets.Differences(what, documents) is { Count: > 0 } drift)
                    throw new CandidateRejectedException($"the approved WHAT's files no longer say what was approved ({string.Join(", ", drift)}).");

                var candidate = HowSets.Compose(layout, basis, what, documents, signal.BaseDesigns);

                return (candidate.Set, candidate.Documents);
            },
            set => new HowProposal(set, SurfaceOf(signal.Summary, signal.Decisions, path => set.Find(path)?.Path), turnNumber.Value),
            ct);

    /// <summary>
    /// The proposal over the files as they are: <paramref name="compose"/> reads them once into the set the gate will name, their bytes are kept exactly, and they
    /// are read again to establish that they held still. Only what survives that is offered.
    /// </summary>
    private async Task<TProposal> CaptureAsync<TSet, TProposal>(
        RunState run,
        AgentClarificationSupport support,
        ProposalStage stage,
        Func<Task<(TSet Set, IReadOnlyList<SpecificationDocument> Documents)>> compose,
        Func<TSet, TProposal> propose,
        CancellationToken ct)
        where TSet : IEquatable<TSet>
    {
        var candidate = await Repairable(compose).ConfigureAwait(false);
        var proposal = await Repairable(() => Task.FromResult(propose(candidate.Set))).ConfigureAwait(false);

        // Kept before the gate names them: what a person is asked to approve can always be shown as it was.
        try
        {
            await support.Snapshots.PreserveAsync(run.TaskId, candidate.Documents, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new RunStop(
                DirectRunStatus.ExecutionFailure,
                $"{stage.Name}_snapshot_unavailable: the proposed files could not be preserved ({e.GetType().Name}: {e.Message}), so the proposal was not recorded",
                run.Snapshot);
        }

        // The same files must still be there, byte for byte, once everything about them was established.
        var again = await Repairable(compose).ConfigureAwait(false);

        return again.Set.Equals(candidate.Set)
            ? proposal
            : throw new CandidateRejectedException("the specification files changed while the proposal was being read.");
    }

    /// <summary>What is wrong with the files or with what the agent said about them is the agent's to repair.</summary>
    private static async Task<T> Repairable<T>(Func<Task<T>> step)
    {
        try
        {
            return await step().ConfigureAwait(false);
        }
        catch (ArgumentException e)
        {
            throw new CandidateRejectedException(Problem(e));
        }
    }

    private async Task<IReadOnlyList<SpecificationDocument>> ReadFilesAsync(DirectTaskDefinition definition, SpecificationLayout layout, CancellationToken ct)
    {
        try
        {
            return await SpecificationReader.ReadDocumentsAsync(definition.WorkspacePath, layout, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new CandidateRejectedException($"the specification files could not be read: {e.Message}");
        }
    }

    /// <summary>The decision surface as the agent wrote it, each decision naming its file as the set spells it.</summary>
    private static DecisionSurface SurfaceOf(string? summary, IReadOnlyList<AgentSurfaceDecision> decisions, Func<string, string?> inSet)
        => new(
            summary,
            decisions.Select(d =>
            {
                var path = WhatSets.Normalize(d.Artifact);

                return new SurfaceDecision(d.Decision, inSet(path) ?? path, d.Section);
            }).ToList());

    private static string Problem(ArgumentException e) => e.Message.Split(" (Parameter", 2)[0];

    /// <summary>
    /// Before anything relies on an approved WHAT or HOW: whether the project files still say them. When they do not, the controller records that the first such
    /// stage is reopened (exactly as evidence the agent reports does; reopening the WHAT also invalidates the HOW designed against it) and returns the delta for
    /// the Primary; nothing is rebound to the new files. Files that cannot be read stop the run instead. Null when nothing is approved or everything is current.
    /// </summary>
    private async Task<ReclassificationStep?> TryReopenDriftedAsync(RunState run, DirectTaskDefinition definition, ImplementationState baseline, int turn, CancellationToken ct)
    {
        if (SpecificationLayout.ApprovedBy(run.Snapshot!.Task) == ApprovedSpecification.Nothing)
            return null;

        if (await StaleApproval.FindAsync(SpecificationReader, definition.WorkspacePath, run.Snapshot.Task, ct).ConfigureAwait(false) is not { } stale)
            return null;

        var (name, token) = (stale.StageName, stale.StageName.ToLowerInvariant());
        var differences = Bound(stale.Currency.Describe());

        if (stale.Currency.Status == SpecificationCurrencyStatus.Unavailable)
            return Stopped(run, $"approved_{token}_unavailable: whether the approved {name} still stands could not be established ({differences}), so nothing relied on it");

        if (_clarifications is not { } support)
            return Stopped(run, $"approved_{token}_drifted: the approved {name} no longer matches the project files ({differences}) and this run cannot reopen it");

        if (run.Snapshot.Task.ReclassificationRefusal(stale.Stage) is { } refusal)
            return Stopped(run, $"approved_{token}_drifted: the approved {name} no longer matches the project files ({differences}) and it cannot be reopened: {refusal}");

        var evidence = Bound($"The approved {name}'s files no longer say what was approved: {stale.Currency.Describe()}", Reclassification.MaxEvidenceLength);
        var current = await ObserveAsync(run, definition, ct).ConfigureAwait(false);

        var step = await RecordReclassificationAsync(
            run, support, definition, stale.Stage, evidence, DriftReason, turn, session: null, baseline, current, ReclassificationOrigin.Controller, ct).ConfigureAwait(false);

        if (step.Stop is null)
            run.Notes.Add($"the approved {name} no longer matched the project files and was reopened for a new proposal: {differences}");

        return step;
    }

    /// <summary>
    /// A resumed conversation may no longer hold where the approved files are, so what takes it up again points at them. Unchanged without anything approved.
    /// </summary>
    /// <param name="task">The task as it stands.</param>
    /// <param name="prompt">What the conversation is about to be sent.</param>
    /// <param name="carried">The approval <paramref name="prompt"/> is itself about, whose anchor it already carries.</param>
    private static string WithAnchors(WorkflowTask task, string prompt, HumanInputKind? carried = null)
    {
        if (task.ApprovedWhat is { } what && carried != HumanInputKind.WhatApproved)
            prompt = $"{prompt}{Environment.NewLine}{Environment.NewLine}The approved WHAT in force:{Environment.NewLine}{WhatText.Anchor(what, forWork: true)}";

        if (task.ApprovedHow is { } how && carried != HumanInputKind.HowApproved)
            prompt = $"{prompt}{Environment.NewLine}{Environment.NewLine}The approved HOW in force:{Environment.NewLine}{HowText.Anchor(task, how, forWork: true)}";

        return prompt;
    }

    private static DirectRunResult UnresolvedDrift(RunState run, int limit)
    {
        var stage = run.Snapshot!.Task.Reclassifications[^1].StageName;

        return Build(
            run,
            DirectRunStatus.ExecutionFailure,
            $"reclassification_unresolved: the approved {stage} no longer matches the project files and was reopened, but no turn is left for a new proposal in {limit} turn(s)",
            run.Snapshot);
    }

    /// <summary>
    /// Gives a reopened stage to the Primary, whoever was working: a Worker's delegation ended with the semantic revision it was made for.
    /// </summary>
    private async Task<(Actor Actor, AgentSessionId Session, string Prompt)> HandReopenedToPrimaryAsync(
        RunState run,
        DirectTaskDefinition definition,
        Actor actor,
        AgentSessionId session,
        ReclassificationStep step,
        CancellationToken ct)
        => actor.IsWorker
            ? await ReturnToPrimaryAsync(run, definition, step.Prompt!, ct).ConfigureAwait(false)
            : (actor, session, RolePrompts.WithDirective(actor.Audience, step.Prompt!));
}
