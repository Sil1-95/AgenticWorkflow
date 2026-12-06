using System.Text;
using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Verification;
using AgenticWorkflow.Persistence.Sqlite;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>
/// <c>aw status &lt;run-id&gt;</c>: loads the run's durable event stream and replays it through the same Core/Application code the run used. Every
/// workflow fact it prints comes from that replay. Metadata supplies the workspace path only, and the recorded process outcome is shown as an
/// annotation; neither can change the state shown. Works in a fresh process, long after the run's process ended.
/// </summary>
internal sealed class StatusCommand(CliServices services)
{
    public async Task<int> ExecuteAsync(StatusRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(request.RunId, "D", out var guid) || guid == Guid.Empty)
        {
            var message = $"'{request.RunId}' is not a run id (expected a GUID such as 0197d2e1-5c3a-7b8e-9f10-2a3b4c5d6e7f).";

            if (!request.Json)
                throw new UsageException(message);

            services.Out.Write(TaskReadModelJson.Serialize(new TaskReadFailure(TaskReadFailureCodes.InvalidTaskId, message)));

            return ExitCodes.UsageOrConfiguration;
        }

        var runId = new TaskId(guid);
        var store = new RunStore(RunStore.ResolveRoot(services.GetEnvironmentVariable, services.LocalApplicationData));

        try
        {
            var task = await store.ReplayAsync(runId, cancellationToken).ConfigureAwait(false);

            services.Out.Write(request.Json
                ? await RenderJsonAsync(store, runId, task, cancellationToken).ConfigureAwait(false)
                : await RenderAsync(store, runId, task, cancellationToken).ConfigureAwait(false));

            return ExitCodes.Success;
        }
        catch (RunStateException e)
        {
            if (request.Json)
            {
                services.Out.Write(TaskReadModelJson.Serialize(new TaskReadFailure(
                    e.Problem == RunStateProblem.NotFound ? TaskReadFailureCodes.NotFound : TaskReadFailureCodes.StateUnreadable,
                    e.Message)));
            }
            else
            {
                services.Error.WriteLine($"{(e.Problem == RunStateProblem.NotFound ? "RUN NOT FOUND" : "RUN STATE UNREADABLE")}: {e.Message}");

                if (e.Problem == RunStateProblem.Unreadable)
                    services.Error.WriteLine("Nothing was repaired or guessed; the run's files were left untouched.");
            }

            return e.Problem == RunStateProblem.NotFound ? ExitCodes.RunNotFound : ExitCodes.RunStateUnreadable;
        }
    }

    /// <summary>The structured report: the replayed task projected to the read model, plus the run's operational facts. Nothing but the one JSON document is written.</summary>
    private async Task<string> RenderJsonAsync(RunStore store, TaskId runId, WorkflowTask task, CancellationToken cancellationToken)
    {
        return TaskReadModelJson.Serialize(await new RunReadModelReader(services, store).ProjectAsync(runId, task, cancellationToken).ConfigureAwait(false));
    }

    private async Task<string> RenderAsync(RunStore store, TaskId runId, WorkflowTask task, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var (metadata, metadataProblem) = store.ReadMetadata(runId);
        var (recorded, outcomeProblem) = store.ReadOutcome(runId);
        var recovery = metadata is null
            ? null
            : await new RunFinalizationReader(services, store).ReadRecoveryAsync(metadata.Workspace, task, cancellationToken).ConfigureAwait(false);

        text.AppendLine($"Run: {runId}");
        text.AppendLine($"Workspace: {metadata?.Workspace ?? $"unknown ({metadataProblem})"}");
        text.AppendLine($"State: {Format.State(task.WorkflowState)}");
        text.AppendLine($"Acceptance: {AcceptancePolicy.Describe(task)} (configured when the run was created)");

        if (task.WhatRequired)
            text.AppendLine("Required: WHAT approval (--require what; fixed when the run was created)");

        if (task.HowRequired)
            text.AppendLine("Required: HOW approval (--require how; fixed when the run was created)");

        if (!task.HowRequired && task.HowEscalated)
            text.AppendLine("Required: HOW approval (added by the agent's reclassification; additive, it cannot be lowered)");

        if (!task.WhatRequired && task.WhatEscalated)
            text.AppendLine("Required: WHAT approval (added by the agent's reclassification; additive, it cannot be lowered)");

        ReviewText.AppendRequirement(text, task);
        ProofText.AppendRequirement(text, task);
        AppendComposition(text, task);

        if (task.LatestWhatGate is { } latestWhat)
            text.AppendLine($"WHAT: {RunReportRenderer.StageState(task, latestWhat)}");

        await AppendFilesAsync(text, task, GateType.What, metadata, cancellationToken).ConfigureAwait(false);

        if (task.LatestHowGate is { } latestHow)
            text.AppendLine($"HOW: {RunReportRenderer.StageState(task, latestHow)}");
        else if (task.HasHowStage)
            text.AppendLine("HOW: not proposed yet; nothing may be implemented until it is approved");

        await AppendFilesAsync(text, task, GateType.How, metadata, cancellationToken).ConfigureAwait(false);

        var semantic = task.CurrentSemanticRevision;
        text.AppendLine($"Semantic revision: {semantic.Ordinal} ({semantic.Kind})");

        text.AppendLine(task.Reclassifications.IsEmpty && task.CurrentNoChange is null
            ? task.CurrentImplementationRevision is { } implementation
                ? $"Implementation: {Format.ShortFingerprint(implementation.Fingerprint.Value)}{(implementation.SemanticRevisionId == task.CurrentSemanticRevisionId ? string.Empty : " (targets an earlier semantic revision)")}"
                : "Implementation: none recorded"
            : $"Implementation: {RunReportRenderer.ImplementationState(task)}");

        NoChangeSection.Append(text, task);

        text.AppendLine($"Verification rounds: {task.Verifications.Length}");

        if (task.CurrentVerification is { } verification)
        {
            text.AppendLine(task.IsVerificationStale
                ? $"Verification: STALE {verification.Outcome.ToString().ToUpperInvariant()} (for an implementation that is no longer current; it cannot complete the run)"
                : $"Verification: {verification.Outcome.ToString().ToUpperInvariant()}{UnverifiedNote(verification.Outcome)}");
            RunReportRenderer.AppendChecks(text, verification);
        }
        else
        {
            text.AppendLine("Verification: none recorded for the current implementation");
        }

        ReviewText.Append(text, task);
        ProofText.Append(text, task);

        if (task.AcceptedPendingCompletion is not null)
        {
            text.AppendLine($"Completion: not reached (your ACCEPT is recorded; {AcceptedMeaning(recovery)})");
        }
        else if (task.WorkflowState != WorkflowState.Completed)
        {
            var eligibility = DirectPathCompletion.Evaluate(task);
            text.AppendLine($"Completion: not reached ({(eligibility.IsEligible ? EligibleMeaning(task.EffectiveAcceptance) : string.Join(", ", eligibility.Reasons))})");
        }

        text.AppendLine($"Reason: {task.StateReason}");

        if (!task.Reclassifications.IsEmpty)
        {
            text.AppendLine();
            RunReportRenderer.AppendReclassification(text, task, indent: string.Empty);
        }

        AppendRecovery(text, task, recovery);

        var refused = RefusesOperations(task, recovery);

        await AppendGateAsync(text, runId, task, metadata, recovery, refused, cancellationToken).ConfigureAwait(false);

        var recoverable = RecoverableContinuation.Find(task);

        if (recoverable is not null)
            await AppendRecoverableContinuationAsync(text, store, runId, task, recoverable, recorded, refused, cancellationToken).ConfigureAwait(false);
        else
            AppendExecutionState(text, store, runId, task, recovery);

        AppendRecordedOutcome(text, task, recorded, outcomeProblem);

        return text.ToString();
    }

    /// <summary>Whether the project files still say what the pending or approved WHAT or HOW names. Nothing is said where there is neither.</summary>
    private async Task AppendFilesAsync(StringBuilder text, WorkflowTask task, GateType stage, RunMetadata? metadata, CancellationToken cancellationToken)
    {
        if (metadata is null || SpecificationCurrency.ComparedGate(task, stage) is not { } compared)
            return;

        var currency = await SpecificationCurrency.ObserveAsync(services.SpecificationDocuments, metadata.Workspace, task, compared, cancellationToken).ConfigureAwait(false);
        var label = $"{stage.ToString().ToUpperInvariant()} files";
        var subject = task.PendingGate?.Id == compared.Id ? "offered" : "approved";

        text.AppendLine(currency.Status switch
        {
            SpecificationCurrencyStatus.Current => $"{label}: as {subject}",
            SpecificationCurrencyStatus.Drifted => $"{label}: CHANGED since they were {subject}: {Format.Bounded(currency.Describe(), 400)}",
            _ => $"{label}: not checked ({Format.Bounded(currency.Describe(), 400)})",
        });
    }

    /// <summary>Who may do the work and who does it now: the strategy, the Worker's selection (which starts nothing by itself) and where execution stands.</summary>
    private static void AppendComposition(StringBuilder text, WorkflowTask task)
    {
        text.AppendLine($"Execution strategy: {ExecutionStrategyWords.Describe(task.ExecutionStrategy)}");

        if (task.PrimaryBinding is { } primary)
            text.AppendLine($"Primary: profile '{primary.Profile.Id}'");

        if (task.WorkerBinding is { } worker && WorkerUnavailableBlock.IsBlockedBy(task))
            text.AppendLine(task.HasMaterialized(WellKnownRoles.Worker)
                ? $"Worker: profile '{worker.Profile.Id}' selected; it could not be started when the Primary delegated, so nothing was delegated. It started earlier in this task, so its profile is fixed: make it launchable before 'aw continue'."
                : $"Worker: profile '{worker.Profile.Id}' selected; it could not be started when the Primary delegated, so nothing was delegated. Make it launchable, or bind another with 'aw bind {task.Id} --role worker --profile <profile>', before 'aw continue'.");
        else if (task.WorkerBinding is { } selected)
            text.AppendLine($"Worker: profile '{selected.Profile.Id}' selected, {(task.Delegations.IsEmpty ? "never started" : "execution was delegated to it")}");
        else if (WorkerUnboundBlock.IsBlockedBy(task))
            text.AppendLine($"Worker: no profile selected and the Primary asked to delegate. Bind one with 'aw bind {task.Id} --role worker --profile <profile>' before 'aw continue', or continue without one.");

        if (task.ActiveDelegation is { } active)
            text.AppendLine($"Execution: delegated to the Worker ({Format.Bounded(active.Rationale, 200)}): {Format.Bounded(active.Brief, 300)}");
        else if (task.Delegations is [.., { Handback: { } handback }])
            text.AppendLine($"Execution: the Primary's; the Worker handed its delegation back: {Format.Bounded(handback.Reason, 300)}");
        else
            text.AppendLine("Execution: the Primary's; nothing is delegated");
    }

    private static string AcceptedMeaning(FinalizationRecoveryView? recovery) => recovery switch
    {
        null => "the run's workspace is unknown, so it cannot be completed",
        { NeedsPerson: true } => "specification recovery is blocked and needs you",
        _ => "the controller completes the run once the accepted result is finalized",
    };

    /// <summary>The unfinished finalization of the run's project, before anything that would act on it.</summary>
    private static void AppendRecovery(StringBuilder text, WorkflowTask task, FinalizationRecoveryView? recovery)
    {
        if (recovery is null)
            return;

        var accepted = task.AcceptedPendingCompletion is not null;

        text.AppendLine();
        text.Append(FinalizationText.Recovery(recovery, task.Id.ToString(), accepted));

        if (RefusesOperations(task, recovery))
            text.AppendLine("Until it is repaired, the decisions, 'aw continue' and 'aw abort' of this run are refused and record nothing.");
    }

    /// <summary>Whether the project's recovery is blocked, so that the controller refuses every decision, 'aw continue' and 'aw abort' of this run: none is then offered.</summary>
    private static bool RefusesOperations(WorkflowTask task, FinalizationRecoveryView? recovery)
        => recovery is { NeedsPerson: true, Completed: false } && task.AcceptedPendingCompletion is null && !task.IsTerminal;

    private const string NoActionWhileBlocked = "Actions: none while the project's specification recovery is blocked.";

    /// <summary>What can be done for an accepted run that is not completed: its finalization is rolled forward, unless a person has to repair something first.</summary>
    private static void AppendAcceptedAction(StringBuilder text, TaskId runId, FinalizationRecoveryView? recovery)
    {
        text.AppendLine();

        if (recovery is null)
        {
            text.AppendLine("Action: recovery needs you. The run's workspace is unknown, so its accepted finalization cannot be completed until the run's record of it is restored.");
        }
        else if (recovery.NeedsPerson)
        {
            var where = recovery.ConflictPath is null ? string.Empty : $" at '{recovery.ConflictPath}'";

            text.AppendLine($"Action: repair first. Recovery is blocked{where}: restore or repair what is described under 'Automatic recovery stopped' above.");
            text.AppendLine($"  Only then can 'aw continue {runId}' complete the accepted finalization; automatic retries have stopped. No agent is started and nothing is decided again.");
        }
        else
        {
            text.AppendLine($"Action: 'aw continue {runId}' completes the accepted finalization. No agent is started and nothing is decided again.");
            text.AppendLine("  A running controller retries it automatically, and the next controller start also recovers it.");
        }
    }

    private static string UnverifiedNote(VerificationOutcome outcome)
        => outcome == VerificationOutcome.Unavailable ? " - no check is defined, so nothing was run and the work is not verified" : string.Empty;

    private static string EligibleMeaning(AcceptanceRequirement acceptance) => acceptance == AcceptanceRequirement.HumanRequired
        ? "awaiting the human's ACCEPT"
        : "verified, but the controller has not recorded the completion (the run's process ended first)";

    /// <summary>
    /// The workflow-owned ACCEPT gate, entirely from the replayed stream: the gate awaiting a decision (with what it binds, whether it is still current, and the
    /// actions that decide it) and the history of gates already decided. Whether the working tree still matches the verified state is the one fact read from
    /// outside the stream, and it is only informational here: <c>aw accept</c> checks it again at the moment of the decision.
    /// </summary>
    private async Task AppendGateAsync(StringBuilder text, TaskId runId, WorkflowTask task, RunMetadata? metadata, FinalizationRecoveryView? recovery, bool refused, CancellationToken cancellationToken)
    {
        if (task.PendingGate is { Type: GateType.Clarify } question)
        {
            var blocker = await AnswerAvailability.FindStaleApprovalAsync(services.SpecificationDocuments, task, metadata?.Workspace, recovery, cancellationToken).ConfigureAwait(false);

            AppendQuestion(text, runId, task, question, blocker, refused);
        }
        else if (task.PendingGate is { Type: GateType.What } proposal)
            AppendWhatProposal(text, runId, task, proposal, await ReviewAsync(task, proposal, cancellationToken).ConfigureAwait(false), await ApprovalBlockAsync(task, metadata, recovery, cancellationToken).ConfigureAwait(false), refused);
        else if (task.PendingGate is { Type: GateType.How } how)
            AppendHowProposal(text, runId, task, how, await ReviewAsync(task, how, cancellationToken).ConfigureAwait(false), await ApprovalBlockAsync(task, metadata, recovery, cancellationToken).ConfigureAwait(false), refused);
        else if (task.PendingGate is { } pending)
        {
            var semantic = task.SemanticRevisions.First(r => r.Id == pending.SemanticRevisionId);
            var implementation = task.ImplementationRevisions.First(r => r.Id == pending.ImplementationRevisionId);
            var verification = task.Verifications.First(v => v.Id == pending.VerificationRunId);
            var current = task.IsCurrent(pending);

            text.AppendLine();
            text.AppendLine($"Pending gate: {pending.Type.ToString().ToUpperInvariant()} (owned by AgenticWorkflow; durable, needs no agent session)");
            text.AppendLine($"  gate: {pending.Id}");
            text.AppendLine($"  semantic revision: {semantic.Ordinal} ({semantic.Kind})");
            if (task.NoChangeFor(implementation.Id) is { } noChange)
            {
                text.AppendLine($"  implementation revision: {RunReportRenderer.NoImplementation(implementation)}");
                NoChangeSection.Append(text, task, noChange, current, indent: "  ");
            }
            else
            {
                text.AppendLine($"  implementation revision: {Format.ShortFingerprint(implementation.Fingerprint.Value)}");
            }

            text.AppendLine($"  verification: {verification.Outcome.ToString().ToUpperInvariant()} ({verification.Id}){UnverifiedNote(verification.Outcome)}");
            text.AppendLine($"  binding: {(current ? "current" : "STALE; it no longer describes the run and cannot be accepted")}");
            text.AppendLine($"  working tree: {await DescribeWorkspaceAsync(metadata, implementation, verification.Outcome, cancellationToken).ConfigureAwait(false)}");
            if (await new RunFinalizationReader(services, new RunStore(RunStore.ResolveRoot(services.GetEnvironmentVariable, services.LocalApplicationData))).ReadAsync(task, metadata, cancellationToken).ConfigureAwait(false) is { } finalization)
            {
                text.AppendLine();
                text.Append(FinalizationText.Preview(runId.ToString(), pending.Id.ToString(), FinalizationView.From(finalization, task.IsAcceptanceEscalated)));
            }

            text.AppendLine();

            if (refused)
            {
                text.AppendLine(NoActionWhileBlocked);
            }
            else
            {
                text.AppendLine("Actions:");

                if (current)
                    text.AppendLine($"  aw accept {runId} --gate {pending.Id}");

                text.AppendLine($"  aw request-changes {runId} --gate {pending.Id} --feedback \"<what to change>\"");
                text.AppendLine($"  aw abort {runId}");
            }
        }

        var closed = task.Gates.Where(g => g.Id != task.PendingGate?.Id).ToList();

        if (closed.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Gate history:");

            foreach (var gate in closed)
            {
                var decision = task.DecisionFor(gate.Id)!;

                if (gate.Clarification is { } asked)
                {
                    text.AppendLine($"  {gate.Type.ToString().ToUpperInvariant()} {gate.Id}: {Describe(decision.Action)} (asked under semantic revision {task.SemanticRevisions.First(r => r.Id == gate.SemanticRevisionId).Ordinal})");
                    text.AppendLine($"    question: {Format.Printable(asked.Question)}");

                    if (decision.Answer is { } answer)
                        text.AppendLine($"    answer: {Format.Printable(answer)}");

                    continue;
                }

                if (gate.What is { } proposed)
                {
                    text.AppendLine($"  {gate.Type.ToString().ToUpperInvariant()} {gate.Id}: {Describe(decision.Action)}{Invalidated(task, gate)} (proposed under semantic revision {task.SemanticRevisions.First(r => r.Id == gate.SemanticRevisionId).Ordinal}, content {Format.ShortFingerprint(proposed.ContentHash)})");
                    text.AppendLine($"    what: {RunReportRenderer.WhatLine(proposed)}");

                    if (decision.Feedback is { } changes)
                        text.AppendLine($"    feedback: {Format.Printable(changes)}");

                    continue;
                }

                if (gate.How is { } design)
                {
                    text.AppendLine($"  {gate.Type.ToString().ToUpperInvariant()} {gate.Id}: {Describe(decision.Action)}{Invalidated(task, gate)} (proposed under semantic revision {task.SemanticRevisions.First(r => r.Id == gate.SemanticRevisionId).Ordinal}, content {Format.ShortFingerprint(design.ContentHash)})");
                    text.AppendLine($"    how: {RunReportRenderer.HowLine(design)}");

                    if (decision.Feedback is { } changes)
                        text.AppendLine($"    feedback: {Format.Printable(changes)}");

                    continue;
                }

                var implementation = task.ImplementationRevisions.First(r => r.Id == gate.ImplementationRevisionId);

                text.AppendLine($"  {gate.Type.ToString().ToUpperInvariant()} {gate.Id}: {Describe(decision.Action)} (implementation {Format.ShortFingerprint(implementation.Fingerprint.Value)})");

                if (decision.Feedback is { } feedback)
                    text.AppendLine($"    feedback: {Format.Printable(feedback)}");
            }
        }
    }

    /// <summary>" -> INVALIDATED" for an approval a reclassification (or a later approved WHAT) made no longer current: the decision itself is never rewritten.</summary>
    private static string Invalidated(WorkflowTask task, Gate gate) => task.StatusOf(gate) == GateStatus.Invalidated ? " -> INVALIDATED" : string.Empty;

    private static string Describe(GateAction action) => action switch
    {
        GateAction.Accept => "ACCEPTED",
        GateAction.RequestChanges => "CHANGES REQUESTED",
        GateAction.Answer => "ANSWERED",
        GateAction.Approve => "APPROVED",
        _ => "CANCELLED",
    };

    /// <summary>
    /// The open WHAT proposal, entirely from the replayed stream: every section, why approval is warranted, what it binds, whether it is still current and the
    /// three actions. It needs no agent session and no <c>hc attach</c>: the decision is a command.
    /// </summary>
    private Task<ProposalReview?> ReviewAsync(WorkflowTask task, Gate gate, CancellationToken cancellationToken)
        => RunProposalReviewReader.TryReadAsync(new RunStore(RunStore.ResolveRoot(services.GetEnvironmentVariable, services.LocalApplicationData)), task, gate, cancellationToken);

    private static void AppendWhatProposal(StringBuilder text, TaskId runId, WorkflowTask task, Gate proposal, ProposalReview? review, ApprovalBlock? block, bool refused)
    {
        text.AppendLine();
        text.AppendLine("Pending gate: WHAT (a requirements proposal the agent made; owned by AgenticWorkflow; durable, needs no agent session)");
        RunReportRenderer.AppendWhat(text, task, proposal, indent: "  ");

        if (review is not null)
            ProposalReviewText.Append(text, review, runId, "  ");

        text.AppendLine($"  binding: {(task.IsCurrent(proposal) ? "current" : "STALE; it was proposed under an earlier semantic revision and cannot be approved")}");
        text.AppendLine("  nothing was implemented, verified or completed; no implementation is bound to this proposal");
        text.AppendLine();

        if (refused)
        {
            text.AppendLine(NoActionWhileBlocked);

            return;
        }

        AppendProposalActions(text, runId, task, proposal, block);
    }

    /// <summary>
    /// What can be done with the open WHAT or HOW proposal. An approval the backend is known to refuse as the files are now is not offered: the reason is told instead,
    /// in the backend's own words. Sending the proposal back and stopping stay.
    /// </summary>
    private static void AppendProposalActions(StringBuilder text, TaskId runId, WorkflowTask task, Gate proposal, ApprovalBlock? block)
    {
        text.AppendLine("Actions:");

        if (!task.IsCurrent(proposal))
        {
            text.AppendLine($"  aw abort {runId}");

            return;
        }

        if (block is null)
        {
            RunReportRenderer.AppendWhatActions(text, runId, proposal, indent: "  ");

            return;
        }

        text.AppendLine($"  aw request-changes {runId} --gate {proposal.Id} --feedback \"<what to change>\"");
        text.AppendLine($"  aw abort {runId}");
        text.AppendLine($"  'aw approve' is not available now: {block.Explanation}");
    }

    /// <summary>The block on approving the open WHAT or HOW proposal as the files are now, by the check the approval itself makes.</summary>
    private async Task<ApprovalBlock?> ApprovalBlockAsync(WorkflowTask task, RunMetadata? metadata, FinalizationRecoveryView? recovery, CancellationToken cancellationToken)
        => await ApprovalAvailability.FindBlockAsync(
            services.SpecificationDocuments,
            new RunSpecificationSnapshotStore(new RunStore(RunStore.ResolveRoot(services.GetEnvironmentVariable, services.LocalApplicationData))),
            task,
            metadata?.Workspace,
            recovery,
            cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The open HOW proposal, entirely from the replayed stream: every section, why approval is warranted, what it binds, whether it is still current and the
    /// actions. It needs no agent session and no <c>hc attach</c>: the decision is a command.
    /// </summary>
    private static void AppendHowProposal(StringBuilder text, TaskId runId, WorkflowTask task, Gate proposal, ProposalReview? review, ApprovalBlock? block, bool refused)
    {
        text.AppendLine();
        text.AppendLine("Pending gate: HOW (a design proposal the agent made; owned by AgenticWorkflow; durable, needs no agent session)");
        RunReportRenderer.AppendHow(text, task, proposal, indent: "  ");

        if (review is not null)
            ProposalReviewText.Append(text, review, runId, "  ");

        text.AppendLine($"  binding: {(task.IsCurrent(proposal) ? "current" : "STALE; it was proposed under an earlier semantic revision and cannot be approved")}");
        text.AppendLine("  nothing was implemented, verified or completed; no implementation is bound to this proposal");
        text.AppendLine();

        if (refused)
        {
            text.AppendLine(NoActionWhileBlocked);

            return;
        }

        AppendProposalActions(text, runId, task, proposal, block);
    }

    /// <summary>
    /// The open CLARIFY question, entirely from the replayed stream: what is asked, why it matters, the semantic revision it was asked under, whether it is
    /// still current, and the two actions. It needs no agent session and no <c>hc attach</c>: the answer is given with a command.
    /// </summary>
    private static void AppendQuestion(StringBuilder text, TaskId runId, WorkflowTask task, Gate question, StaleApproval? blocker, bool refused)
    {
        var asked = question.Clarification!;
        var semantic = task.SemanticRevisions.First(r => r.Id == question.SemanticRevisionId);

        text.AppendLine();
        text.AppendLine("Pending gate: CLARIFY (a question the agent raised; owned by AgenticWorkflow; durable, needs no agent session)");
        text.AppendLine($"  question id: {question.Id}");
        text.AppendLine($"  question: {Format.Printable(asked.Question)}");
        text.AppendLine($"  why it matters: {Format.Printable(asked.Reason)}");
        text.AppendLine($"  asked under semantic revision: {semantic.Ordinal} ({semantic.Kind})");
        text.AppendLine($"  asked in agent turn: {asked.Turn}");
        text.AppendLine($"  binding: {(task.IsCurrent(question) ? "current" : "STALE; it was asked under an earlier semantic revision and cannot be answered")}");
        text.AppendLine("  nothing was verified and nothing is complete; no implementation is bound to this question");
        text.AppendLine();

        if (refused)
        {
            text.AppendLine(NoActionWhileBlocked);

            return;
        }

        text.AppendLine("Actions:");

        if (task.IsCurrent(question) && blocker is null)
            text.AppendLine($"  aw answer {runId} --question {question.Id} --text \"<your answer>\"");

        text.AppendLine($"  aw abort {runId}");

        if (task.IsCurrent(question) && blocker is not null)
        {
            text.AppendLine($"  'aw answer' is not available: the {AnswerAvailability.DescribeStale(blocker)}");
            text.AppendLine($"  {AnswerAvailability.StaleRemedy}");
        }
    }

    private async Task<string> DescribeWorkspaceAsync(RunMetadata? metadata, ImplementationRevision reviewed, VerificationOutcome outcome, CancellationToken cancellationToken)
    {
        if (metadata is null)
            return "not checked (the run's workspace is unknown)";

        try
        {
            var now = await services.Workspace.CaptureAsync(metadata.Workspace, cancellationToken).ConfigureAwait(false);

            // A result no check could verify is compared with the state that was recorded, which is not said to be a verification of it.
            var unverified = outcome == VerificationOutcome.Unavailable;
            var since = unverified ? "the result was recorded" : "verification";

            return now.Fingerprint == reviewed.Fingerprint
                ? $"unchanged since {since}"
                : $"CHANGED since {since} (accepting would be refused; request changes to {(unverified ? "continue from the current state" : "have it verified again")})";
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return $"not checked ({e.Message})";
        }
    }

    /// <summary>
    /// A BLOCKED run whose pending work can be continued (<see cref="RecoverableContinuation"/>): what work is pending (from the
    /// replayed stream), what is known about how it can be continued (the run's own files; the conversation id is never printed) and the two actions.
    /// </summary>
    private async Task AppendRecoverableContinuationAsync(StringBuilder text, RunStore store, TaskId runId, WorkflowTask task, PendingContinuation pending, RunOutcomeRecord? recorded, bool refused, CancellationToken cancellationToken)
    {
        text.AppendLine();
        text.AppendLine("Pending work:");

        if (pending.Kind == HumanInputKind.OriginalTask)
        {
            text.AppendLine($"  The task as given (semantic revision {pending.Revision.Ordinal}); the earlier attempt could not be carried out and nothing was decided or verified for it");
        }
        else if (pending.Reclassification is { } reclassified)
        {
            text.AppendLine($"  The agent's reclassification of the {reclassified.StageName} (semantic revision {pending.Revision.Ordinal}); the report stands and is not repeated; the agent still owes the revised proposal");
            text.AppendLine($"  Evidence: {Format.Bounded(reclassified.Evidence, 300)}");
        }
        else if (pending.Kind == HumanInputKind.WhatApproved)
        {
            text.AppendLine($"  Your approval of the WHAT proposal (semantic revision {pending.Revision.Ordinal}); the decision stands and is not repeated");
            text.AppendLine($"  What: {RunReportRenderer.WhatLine(pending.What!)}");
        }
        else if (pending.Kind == HumanInputKind.ReviewPending)
        {
            text.AppendLine($"  The independent review of the current implementation (semantic revision {pending.Revision.Ordinal}); a FRESH reviewer reviews it. The working agent is not involved");
        }
        else if (pending.Kind == HumanInputKind.ReviewFindings && pending.Review is { } findings)
        {
            text.AppendLine($"  The repair of the independent review's findings (review round {findings.Round}, semantic revision {pending.Revision.Ordinal}); the ORIGINAL working conversation is resumed with the findings only; the report stands and is not repeated");
            text.AppendLine($"  Summary: {Format.Bounded(findings.Report.Summary, 300)}");
        }
        else if (pending.Kind == HumanInputKind.ProvePending)
        {
            text.AppendLine($"  The formal proof of the current work (semantic revision {pending.Revision.Ordinal}); a FRESH prover proves the Proof Contract. The working agent is not involved");
        }
        else if (pending.Kind == HumanInputKind.ProofFindings && pending.Proof is { } proven)
        {
            text.AppendLine($"  The repair of what the independent proof found (proof round {proven.Round}, semantic revision {pending.Revision.Ordinal}); the ORIGINAL working conversation is resumed with a bounded delta only; the proof stands and is not repeated");
            text.AppendLine($"  Summary: {Format.Bounded(proven.Report.Summary, 300)}");
        }
        else if (pending.Kind == HumanInputKind.HowApproved)
        {
            text.AppendLine($"  Your approval of the HOW proposal (semantic revision {pending.Revision.Ordinal}); the decision stands and is not repeated");
            text.AppendLine($"  How: {RunReportRenderer.HowLine(pending.How!)}");
        }
        else if (pending.Kind == HumanInputKind.HowChangesRequested)
        {
            text.AppendLine($"  Your requested changes to the HOW proposal (semantic revision {pending.Revision.Ordinal}); the decision stands and is not repeated");
            text.AppendLine($"  Feedback: {Format.Printable(pending.Text)}");
        }
        else if (pending.Kind == HumanInputKind.WhatChangesRequested)
        {
            text.AppendLine($"  Your requested changes to the WHAT proposal (semantic revision {pending.Revision.Ordinal}); the decision stands and is not repeated");
            text.AppendLine($"  Feedback: {Format.Printable(pending.Text)}");
        }
        else if (pending.Question is { } question)
        {
            text.AppendLine($"  Your answer to the agent's question (semantic revision {pending.Revision.Ordinal}); the decision stands and is not repeated");
            text.AppendLine($"  Question: {Format.Printable(question.Question)}");
            text.AppendLine($"  Answer: {Format.Printable(pending.Text)}");
        }
        else
        {
            text.AppendLine($"  Human-requested changes (semantic revision {pending.Revision.Ordinal}); the decision stands and is not repeated");
            text.AppendLine($"  Feedback: {Format.Printable(pending.Text)}");
        }
        text.AppendLine();
        text.AppendLine("Continuation:");
        var awaitsEvidence = ProofInconclusiveBlock.AwaitsEvidence(task);
        text.AppendLine(awaitsEvidence
            ? "  the proof is blocked awaiting evidence or an external condition; nothing is working on it."
            : ProofInconclusiveBlock.IsBlockedBy(task)
                ? "  the proof was inconclusive and the working agent's one opportunity to make the claim establishable is still pending; nothing is working on it."
                : "  blocked by a runtime failure; nothing is working on it. The agent may already have changed the workspace.");
        text.AppendLine($"  {DescribeConversation(store, runId, task)}");

        var scope = await DescribeScopeAsync(store, runId, task, pending, cancellationToken).ConfigureAwait(false);
        text.AppendLine($"  {scope.Line}");

        if (recorded?.Continuation is { } last)
            text.AppendLine($"  last continuation: {last}");

        text.AppendLine();

        if (refused)
        {
            text.AppendLine(NoActionWhileBlocked);

            return;
        }

        text.AppendLine("Action:");

        // A judge that never started may still be given another profile: that is the way out when the selected one cannot be launched.
        if (JudgeOf(pending.Kind) is { } judge && task.RoleBindings.TryGetValue(judge, out var selected) && !task.HasMaterialized(judge))
            text.AppendLine($"  aw bind {runId} --role {judge} --profile <profile>   (optional: the {judge} never started, so profile '{selected.Profile.Id}' can still be replaced)");

        if (scope.Continuable)
            text.AppendLine(awaitsEvidence ? $"  aw continue {runId}   (once the needed evidence is available: a fresh prover proves the same candidate)" : $"  aw continue {runId}");

        text.AppendLine($"  aw abort {runId}");
    }

    /// <summary>The role whose independent judgement the pending work is, or null when it is the working agent's.</summary>
    private static RoleId? JudgeOf(HumanInputKind kind) => kind switch
    {
        HumanInputKind.ReviewPending => WellKnownRoles.Reviewer,
        HumanInputKind.ProvePending => WellKnownRoles.Prover,
        _ => null,
    };

    private string DescribeConversation(RunStore store, TaskId runId, WorkflowTask task)
    {
        // Whose conversation the retry returns to: the Worker's while a delegation is active, otherwise the Primary's.
        var fileName = task.ActiveDelegation is null ? RunConversationStore.FileName : RunConversationStore.WorkerFileName;

        try
        {
            return new RunConversationStore(store, services.Clock, fileName).Find(runId) is null
                ? "native conversation: none recorded (a fresh session would be started, with the task as given; it reads later changes from the task context)"
                : "native conversation recorded";
        }
        catch (InvalidAgentConversationException e)
        {
            return $"native conversation record cannot be used ({e.Message}); 'aw continue' would be refused";
        }
    }

    /// <summary>
    /// Whether <c>aw continue</c> would accept the pending work as things are now, by the very rule it applies (<see cref="ContinuationPreflight.ScopeBaseline"/>), and what
    /// it would be judged against. The workspace is looked at only where that rule depends on it.
    /// </summary>
    private async Task<(string Line, bool Continuable)> DescribeScopeAsync(RunStore store, TaskId runId, WorkflowTask task, PendingContinuation pending, CancellationToken cancellationToken)
    {
        const string Kept = "scope baseline recorded (the retry is judged against the workspace as it was before this work began)";

        var recorded = new ContinuationBaselineStore(store, services.Clock).Find(runId, pending.BaselineKey);

        try
        {
            var settings = ContinuationPreflight.LoadTrustedSettings(services, store, runId);
            var layout = settings.Specification?.InForceFor(task);
            var usable = ContinuationPreflight.UsableBaseline(layout, recorded);

            if (usable.Baseline is not null)
                return (Kept, true);

            var current = await ContinuationPreflight.CaptureWorkspaceAsync(services, settings.Workspace, layout, cancellationToken).ConfigureAwait(false);
            var (baseline, refusal) = ContinuationPreflight.ScopeBaseline(pending, task, usable, current);

            if (baseline is not null)
                return ("no scope baseline is needed: the workspace is still the candidate to be judged, and the retry is judged from it", true);

            return refusal!.Reason == ContinuationRefusal.CandidateChanged
                ? ("the workspace is no longer the verified candidate; 'aw continue' would be refused until the verified files are restored", false)
                : ($"scope baseline unavailable ({usable.Problem}); 'aw continue' would be refused", false);
        }
        catch (Exception e) when (GateCommandErrors.Handles(e))
        {
            return ($"'aw continue' would be refused: {Format.Bounded(e.Message, 400)}", false);
        }
    }

    /// <summary>
    /// What the run's agent session is doing, concretely, per state: a BLOCKED run says why nothing is working and what (if anything) can be done; an
    /// AWAITING_HUMAN run without a workflow gate was waiting for a person in the agent's own interface. "Live" is the one fact that does not come from the
    /// stream: whether a process still holds the run, where that person can still answer.
    /// </summary>
    private static void AppendExecutionState(StringBuilder text, RunStore store, TaskId runId, WorkflowTask task, FinalizationRecoveryView? recovery)
    {
        // What each of these states offers is among what is refused while the project's recovery is blocked.
        if (task.WorkflowState is WorkflowState.Blocked or WorkflowState.AwaitingHuman && task.PendingGate is null && RefusesOperations(task, recovery))
        {
            text.AppendLine();
            text.AppendLine(NoActionWhileBlocked);

            return;
        }

        if (task.WorkflowState == WorkflowState.Blocked)
        {
            if (WhatStageBlock.IsBlockedBy(task))
            {
                RunReportRenderer.AppendWhatStageBlock(text, runId);
            }
            else if (HowStageBlock.IsBlockedBy(task))
            {
                RunReportRenderer.AppendHowStageBlock(text, runId);
            }
            else if (ExecutionStrategyBlock.IsBlockedBy(task))
            {
                RunReportRenderer.AppendExecutionStrategyBlock(text, runId);
            }
            else if (SpecificationBlock.IsBlockedBy(task))
            {
                RunReportRenderer.AppendSpecificationBlock(text, runId);
            }
            else if (RuntimeFailureBlock.IsBlockedBy(task))
            {
                RunReportRenderer.AppendRuntimeFailureBlock(text, runId);
            }
            else if (UnresolvedVerificationBlock.IsBlockedBy(task))
            {
                RunReportRenderer.AppendUnresolvedVerificationBlock(text, runId);
            }
            else if (UnchangedWorkspaceBlock.IsBlockedBy(task))
            {
                RunReportRenderer.AppendUnchangedWorkspaceBlock(text, runId);
            }
            else if (NativeInteractionBlock.IsBlockedBy(task))
            {
                text.AppendLine();
                text.AppendLine("Agent session: ended; the native interaction it was waiting for can no longer be answered.");
                text.AppendLine($"Action: 'aw abort {runId}' cancels this blocked run, or run the task again (--interactive, and answer the agent's prompt in its Herdr session).");
            }
            else
            {
                text.AppendLine();
                text.AppendLine("No in-place recovery command is currently available for this blocked run.");
                text.AppendLine($"Action: 'aw abort {runId}' cancels it.");
            }

            return;
        }

        // RUNNING is the event stream's word. That no process holds the run is an operational observation, shown as one: a run whose process ended without
        // recording anything still reads RUNNING, and nothing here rewrites or infers a state from it.
        if (task.WorkflowState == WorkflowState.Running)
        {
            if (task.AcceptedPendingCompletion is not null)
            {
                if (!store.IsLive(runId))
                    AppendAcceptedAction(text, runId, recovery);
            }
            else if (!store.IsLive(runId))
            {
                text.AppendLine();
                text.AppendLine("Agent session: no aw process currently holds this run, so nothing is working on it; its process ended without recording what happened.");
                text.AppendLine("RUNNING is only the last durable workflow state, not proof that work is still going: no controller has reconciled this interrupted run yet, so what can be done with it is not known yet.");
                text.AppendLine("Action: start the controller, which reconciles interrupted runs before it serves anyone ('aw ctl health' does; so does any 'aw ctl' command), then read 'aw status " + runId + "' again for its state and legal actions.");
                text.AppendLine("  Do not start a new run for this task before then. The working tree keeps whatever the agent did.");
            }

            return;
        }

        // An AWAITING_HUMAN at the workflow's own gate (ACCEPT, CLARIFY or WHAT) is not a native interaction: it needs no agent session and is shown above.
        if (task.WorkflowState != WorkflowState.AwaitingHuman || task.PendingGate is not null)
            return;

        text.AppendLine();
        text.AppendLine("Owner: the agent's native interface (this wait needs the live agent session).");

        if (store.IsLive(runId))
        {
            // The attach pointer is a display annotation of the live process; a run without a usable one gets the general wording.
            if (!NativeWaitStatus.TryAppend(text, store, runId))
                text.AppendLine("Agent session: live in another process, waiting for a person in its own interface (see that run's output for where to answer).");

            return;
        }

        // Only a run whose process died mid-wait is left here (a clean stop records BLOCKED); the stream could not say the session ended.
        text.AppendLine("Agent session: not live (the run's process ended without recording what happened); whatever the agent was waiting for can no longer be answered.");
        text.AppendLine($"Action: 'aw abort {runId}' cancels the run, or run the task again.");
    }

    /// <summary>The process-level result is shown for context only; where it contradicts the replayed state, the replay is what the output already says.</summary>
    private static void AppendRecordedOutcome(StringBuilder text, WorkflowTask task, RunOutcomeRecord? recorded, string? problem)
    {
        if (recorded is null)
        {
            text.AppendLine(problem is not null && !problem.Contains("missing", StringComparison.Ordinal)
                ? $"Last run result: unavailable ({problem})"
                : "Last run result: not recorded (the run may still be in progress, or its process ended abnormally)");
            return;
        }

        if (recorded.IsSupersededBy(task))
        {
            text.AppendLine("Last run result: superseded by your ACCEPT, which was recorded after that process ended.");
            return;
        }

        var agrees = (recorded.Outcome == nameof(RunOutcome.Completed)) == (task.WorkflowState == WorkflowState.Completed);

        text.AppendLine($"Last run result: {recorded.Outcome} (exit {recorded.ExitCode}) - {recorded.Reason}");

        if (!agrees)
            text.AppendLine("Warning: the recorded run result disagrees with the event stream; the event stream is authoritative.");
    }
}
