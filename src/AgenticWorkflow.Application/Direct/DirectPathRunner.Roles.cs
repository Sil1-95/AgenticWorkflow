using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Direct;

// Whose turn it is: the Primary's, or the Worker's while execution is delegated. A Worker is materialized in one place, DelegateAsync, for a delegation the
// task's execution strategy allows; the delegation is recorded only once that Worker has started. Which profiles are selected, and whether they differ, plays no part.
public sealed partial class DirectPathRunner
{
    /// <summary>The conversation whose turn it is: which of the run's conversations, the bound profile it runs under and, for the Primary, whether it may delegate.</summary>
    private sealed record Actor(AgentSessionPurpose Purpose, ProfileId Profile, DelegationOrigin? Delegation = null)
    {
        public bool IsWorker => Purpose == AgentSessionPurpose.Worker;

        /// <summary>True for a Primary whose task requires that execution is delegated: it changes nothing itself.</summary>
        public bool MustDelegate => Delegation == DelegationOrigin.UserForced;

        public PromptAudience Audience => (IsWorker, Delegation) switch
        {
            (true, _) => PromptAudience.Worker,
            (false, DelegationOrigin.Adaptive) => PromptAudience.AdaptivePrimary,
            (false, DelegationOrigin.UserForced) => PromptAudience.DelegatingPrimary,
            _ => PromptAudience.Primary,
        };
    }

    /// <summary>
    /// Read from the authoritative state alone, so that a run, its recovery and any later process agree: the work is the Primary's unless a delegation is active.
    /// A new semantic revision (a human decision, new evidence) or the Worker's handback returns it to the Primary.
    /// </summary>
    private static Actor ActorFor(WorkflowTask task, DirectTaskDefinition definition)
        => task.ActiveDelegation is { } delegation
            ? new Actor(AgentSessionPurpose.Worker, delegation.WorkerProfile)
            : new Actor(AgentSessionPurpose.Primary, task.GetBinding(DirectPathRoles.PrimaryRoleId).Profile.Id, task.ExecutionStrategy.DelegationOrigin());

    private bool CanSignal(Actor actor)
        => _clarifications is { } support && support.Signals.CanSignal(actor.Profile, actor.Purpose);

    /// <summary>Where the Primary's or the Worker's conversation is kept; null when it is not kept.</summary>
    private static IAgentConversationStore? StoreFor(AgentConversationSupport support, bool worker)
        => worker ? support.WorkerStore : support.Store;

    private AgentSessionRequest RequestFor(RunState run, DirectTaskDefinition definition, Actor actor)
        => new(actor.Profile, definition.WorkspacePath, $"{(actor.IsWorker ? "worker" : "task")} {run.TaskId}")
        {
            Purpose = actor.Purpose,
            ObservableChecks = _evidence is null ? [] : definition.Checks,
        };

    /// <summary>
    /// Passes the turn to <paramref name="actor"/>'s own conversation. The session in hand is stopped first (only one agent writes at a time); then the first
    /// delegation of a task starts the Worker, and otherwise the actor's own conversation is resumed, with a fresh session only under the explicit fallback
    /// conditions. Returns the session and whether it is an earlier conversation resumed.
    /// </summary>
    private async Task<(AgentSessionId Session, bool Resumed)> HandOverAsync(RunState run, DirectTaskDefinition definition, Actor actor, CancellationToken ct)
    {
        if (run.Session is { } previous)
        {
            if (!await StopSessionAsync(previous, run).ConfigureAwait(false))
            {
                throw new RunStop(
                    DirectRunStatus.ExecutionFailure,
                    $"handover_failed: agent session {previous} could not be stopped, so no other agent was started beside it",
                    run.Snapshot);
            }

            run.Session = null;
        }

        run.Phase = Phases.HandingOver;

        var task = run.Snapshot!.Task;
        var request = RequestFor(run, definition, actor);
        var fits = TryRenderHistory(task, out _, toWorker: actor.IsWorker);

        // How the stretch began stays what the run reports; a failed resume is the exception, and is reported as such.
        var stretchContinuation = run.Continuation;
        (AgentSessionId Session, bool Resumed) entered;

        // The task's first delegation: there is no Worker conversation to return to.
        if (actor.IsWorker && task.Delegations.IsEmpty && fits)
            entered = (await StartNewConversationAsync(run, request, actor, ct).ConfigureAwait(false), false);
        else
            entered = await ContinueConversationAsync(run, request, actor, fits, noFreshStartMessage: null, ct).ConfigureAwait(false);

        run.Continuation = stretchContinuation;
        run.Notes.Add(actor.IsWorker
            ? $"execution was delegated to a Worker (profile '{actor.Profile}'), in its own conversation"
            : $"the work returned to the Primary (profile '{actor.Profile}')");

        return entered;
    }

    /// <summary>
    /// Gives the work back to the Primary in its own conversation after the Worker's report ended its delegation. <paramref name="delta"/> is what a resumed Primary
    /// is told; a fresh one is told the task and its history first.
    /// </summary>
    private async Task<(Actor Actor, AgentSessionId Session, string Prompt)> ReturnToPrimaryAsync(RunState run, DirectTaskDefinition definition, string delta, CancellationToken ct)
    {
        var actor = ActorFor(run.Snapshot!.Task, definition);
        var (session, resumed) = await HandOverAsync(run, definition, actor, ct).ConfigureAwait(false);
        var task = run.Snapshot!.Task;

        if (resumed)
            return (actor, session, RolePrompts.WithDirective(actor.Audience, delta));

        var maySignal = CanSignal(actor);
        TryRenderHistory(task, out var history);

        var packet = history.Length == 0
            ? DirectPathPrompts.Initial(task, definition, maySignal, maySignal, maySignal, actor.Audience)
            : DirectPathPrompts.FreshContinuation(task, definition, history, recovering: false, maySignal, maySignal, maySignal, actor.Audience);

        return (actor, session, $"{packet}{Environment.NewLine}{Environment.NewLine}{delta}");
    }

    /// <summary>What a fresh session is told of what happened since the task began; false when it cannot be told all of it (nothing is cut, and no session is started on a partial account).</summary>
    /// <param name="toWorker">True when the account is for a Worker, which proposes nothing.</param>
    private static bool TryRenderHistory(WorkflowTask task, out string text, bool toWorker = false)
    {
        var history = HumanInputHistory.Of(task);

        return HumanInputHistory.TryRender(history, out text, toProposer: !toWorker && task.Delegations.IsEmpty)
               && (history.Count > 0 || (task.GateDecisions.IsEmpty && task.Reclassifications.IsEmpty));
    }

    /// <summary>The Worker's context packet for the active delegation, over the workspace as it is now.</summary>
    private async Task<string> WorkerPromptAsync(RunState run, DirectTaskDefinition definition, Actor actor, ImplementationState baseline, bool resumed, bool recovering, CancellationToken ct)
    {
        var current = await _workspace.CaptureAsync(definition.WorkspacePath, ct).ConfigureAwait(false);

        return RolePrompts.Worker(run.Snapshot!.Task, definition, DifferingPaths(baseline, current), resumed, recovering, CanSignal(actor));
    }

    /// <summary>
    /// Keeps the workspace state a first attempt starts from, so that an attempt the runtime cannot carry out can be retried ('aw continue') with its scope judged
    /// against it. Never fails the run: without it, such a failure is simply not recoverable in place.
    /// </summary>
    private async Task KeepOriginalBaselineAsync(RunState run, ImplementationState baseline, CancellationToken ct)
    {
        if (_clarifications is not { } support)
            return;

        try
        {
            await support.Baselines.SaveAsync(run.TaskId, new GateId(run.Snapshot!.Task.CurrentSemanticRevisionId.Value), baseline, ct).ConfigureAwait(false);
            run.OriginalWorkKept = true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            run.Notes.Add($"the workspace baseline of this attempt could not be kept ({e.GetType().Name}: {e.Message}); if the runtime fails, it cannot be retried in place");
        }
    }

    // ---- delegation ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Where the strategy requires delegation, the Primary changes nothing: the workspace must be what it was when the Primary began (or, while new evidence holds
    /// provisional work, exactly what it was when the evidence was reported). Null when it is.
    /// </summary>
    private async Task<DirectRunResult?> TryRefusePrimaryChangesAsync(RunState run, DirectTaskDefinition definition, ImplementationState reference, AgentSessionId session, int turn, CancellationToken ct)
    {
        var task = run.Snapshot!.Task;
        var current = await _workspace.CaptureAsync(definition.WorkspacePath, ct).ConfigureAwait(false);
        var changed = task.MayImplement ? DifferingPaths(reference, current) : StageViolationPaths(task, reference, current);

        if (changed.Count == 0)
            return null;

        run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));

        if (task.MayImplement)
        {
            return Build(
                run,
                DirectRunStatus.ExecutionStrategyViolation,
                $"primary_changed_workspace: the task's execution strategy is 'delegate execution', so only a Worker changes the workspace, and the Primary did ({ListPaths(changed)})",
                run.Snapshot);
        }

        var stage = task.WhatSatisfied ? ProposalStage.How : ProposalStage.What;
        return Build(run, stage.Violation, WorkBeforeApprovalReason(stage, changed), run.Snapshot);
    }

    /// <summary>A delegation the Primary raised and the controller accepts, not yet recorded: that needs a Worker that started.</summary>
    private sealed record PendingDelegation(string Brief, DelegationReasonCategory Category, string Rationale, int Turn, string PrimarySession);

    /// <summary>What a delegation signal leads to, exactly one of: the run stops, the Primary is reminded of what is missing first, or a Worker is to be started for it.</summary>
    private sealed record DelegationStep(DirectRunResult? Stop = null, string? Reminder = null, PendingDelegation? Delegation = null);

    /// <summary>
    /// Judges the delegation the Primary raised in <paramref name="turnNumber"/>, the only signal that may end that turn. Null when none was raised, or when it was
    /// raised before the task may be implemented: it is then not accepted, and the turn counts as one without a proposal. Delegating asks for no formal proof of its
    /// own; a task that independently requires PROVE is not delegated before its Proof Contract exists (the Primary is reminded once). A delegation with no Worker
    /// selected stops the run until a person selects one. Nothing is recorded here (<see cref="DelegateAsync"/>).
    /// </summary>
    private async Task<DelegationStep?> TryDelegateAsync(RunState run, Actor actor, DirectTaskDefinition definition, AgentSessionId session, AgentTurnNumber turnNumber, int turn, CancellationToken ct)
    {
        if (_clarifications is not { } support || !CanSignal(actor))
            return null;

        var delegations = await ReadSignalsAsync(run, "agent delegations", () => support.Signals.CollectDelegationsAsync(session, turnNumber, ct)).ConfigureAwait(false);
        if (delegations.Count == 0)
            return null;

        run.Phase = Phases.Delegating;

        if (actor.Delegation is not { } origin)
            return Refused(run, "delegation_refused: the task's execution strategy is 'primary only', so execution cannot be delegated; nothing was recorded");

        var others = (await ReadSignalsAsync(run, "agent signals", () => support.Signals.CollectClarificationsAsync(session, turnNumber, ct)).ConfigureAwait(false)).Count
                     + (await ReadSignalsAsync(run, "agent WHAT proposals", () => support.Signals.CollectWhatProposalsAsync(session, turnNumber, ct)).ConfigureAwait(false)).Count
                     + (await ReadSignalsAsync(run, "agent HOW proposals", () => support.Signals.CollectHowProposalsAsync(session, turnNumber, ct)).ConfigureAwait(false)).Count
                     + (await ReadSignalsAsync(run, "agent reclassifications", () => support.Signals.CollectReclassificationsAsync(session, turnNumber, ct)).ConfigureAwait(false)).Count
                     + (await ReadNoChangeReportsAsync(run, actor, session, turnNumber, ct).ConfigureAwait(false)).Count;

        if (delegations.Count > 1 || others > 0)
            return Refused(run, $"delegation_conflict: the Primary raised {delegations.Count} delegation(s) and {others} other workflow signal(s) in one turn; none was recorded");

        var task = run.Snapshot!.Task;

        if (!task.MayImplement)
        {
            run.Notes.Add("the Primary delegated before the task's WHAT or HOW was approved; nothing was recorded");
            return null;
        }

        var signal = delegations[0];
        var forced = origin == DelegationOrigin.UserForced;
        var category = forced ? DelegationReasonCategory.UserForced : signal.Category;
        var rationale = signal.Rationale ?? (forced ? ExecutionDelegation.UserForcedRationale : null);

        if (category is not { } reason)
            return Refused(run, "delegation_invalid: a delegation the Primary chooses needs a concrete reason category; nothing was recorded");

        if ((ExecutionDelegation.TextProblem(signal.Brief) ?? ExecutionDelegation.ReasonProblem(origin, reason, rationale)) is { } problem)
            return Refused(run, $"delegation_invalid: {problem} Nothing was recorded.");

        if (task.WorkerBinding is null)
        {
            run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));

            return new DelegationStep(
                Build(
                    run,
                    DirectRunStatus.WorkerUnbound,
                    $"{WorkerUnboundBlock.Marker}: the Primary delegated execution, but no Worker profile is selected for this task and none was chosen for it. Bind the worker role explicitly (bind_role / 'aw bind'), then continue; or abort this run",
                    run.Snapshot));
        }

        if (task.IsProofContractMissing)
        {
            run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));

            if (!run.ContractReminded.Add(task.CurrentSemanticRevisionId))
            {
                return new DelegationStep(
                    Build(
                        run,
                        DirectRunStatus.ProofContractMissing,
                        $"proof_contract_missing: formal PROVE is required and the Primary submitted no valid Proof Contract{(run.ContractProblem is null ? string.Empty : $" ({run.ContractProblem})")} after the one reminder; execution was not delegated",
                        run.Snapshot));
            }

            return new DelegationStep(Reminder: RolePrompts.ContractBeforeDelegation(task, definition, run.ContractProblem));
        }

        run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));

        return new DelegationStep(Delegation: new PendingDelegation(signal.Brief, reason, rationale!, turnNumber.Value, session.Value));
    }

    private static DelegationStep Refused(RunState run, string message)
        => new(Build(run, DirectRunStatus.ExecutionFailure, message, run.Snapshot));

    /// <summary>
    /// Starts the Worker (after the Primary's session stopped) and only then records the delegation to it, so a delegation is never active for a Worker that could not
    /// be started. When it could not, nothing is recorded, the Primary's conversation is kept, and the run stops as work to be continued: no other profile is tried.
    /// </summary>
    private async Task<(Actor Actor, AgentSessionId Session, bool Resumed)> DelegateAsync(RunState run, DirectTaskDefinition definition, PendingDelegation pending, CancellationToken ct)
    {
        var worker = new Actor(AgentSessionPurpose.Worker, run.Snapshot!.Task.WorkerBinding!.Profile.Id);
        (AgentSessionId Session, bool Resumed) entered;

        try
        {
            entered = await HandOverAsync(run, definition, worker, ct).ConfigureAwait(false);
        }
        catch (AgentRuntimeException e)
        {
            var wayOut = run.Snapshot!.Task.HasMaterialized(WellKnownRoles.Worker)
                ? "The Worker already started once for this task, so its profile is fixed: make it launchable, then continue; or abort this run"
                : "Make that profile launchable, or bind the worker role to another profile ('aw bind'), then continue; or abort this run";

            throw new RunStop(
                DirectRunStatus.WorkerUnavailable,
                $"{WorkerUnavailableBlock.Marker}: the Worker (profile '{worker.Profile}') could not be started, so no delegation was recorded: {Bound(e.Message)} {wayOut}",
                run.Snapshot);
        }

        run.Snapshot = await CommitAsync(
            run,
            () => _tasks.DelegateExecutionAsync(run.Snapshot!, pending.Brief, pending.Category, pending.Rationale, pending.Turn, pending.PrimarySession, ct)).ConfigureAwait(false);

        return (worker, entered.Session, entered.Resumed);
    }

    /// <summary>
    /// Records the handback the Worker raised in <paramref name="turnNumber"/>, the only signal that may end that turn: execution is the Primary's again and the
    /// workspace stays as the Worker left it. Returns the stop when it could not be recorded, or <see cref="HandbackStep.Recorded"/>; null when none was raised.
    /// </summary>
    private async Task<HandbackStep?> TryHandBackAsync(RunState run, Actor actor, AgentSessionId session, AgentTurnNumber turnNumber, int turn, CancellationToken ct)
    {
        if (_clarifications is not { } support || !CanSignal(actor))
            return null;

        var handbacks = await ReadSignalsAsync(run, "agent handbacks", () => support.Signals.CollectHandbacksAsync(session, turnNumber, ct)).ConfigureAwait(false);
        if (handbacks.Count == 0)
            return null;

        run.Phase = Phases.Returning;

        var others = (await ReadSignalsAsync(run, "agent signals", () => support.Signals.CollectClarificationsAsync(session, turnNumber, ct)).ConfigureAwait(false)).Count
                     + (await ReadSignalsAsync(run, "agent reclassifications", () => support.Signals.CollectReclassificationsAsync(session, turnNumber, ct)).ConfigureAwait(false)).Count;

        if (handbacks.Count > 1 || others > 0)
            return HandbackStep.Refused(run, $"handback_conflict: the Worker raised {handbacks.Count} handback(s) and {others} other workflow signal(s) in one turn; none was recorded");

        var reason = handbacks[0].Reason;

        if (ExecutionHandback.TextProblem(reason) is { } problem)
            return HandbackStep.Refused(run, $"handback_invalid: {problem} Nothing was recorded.");

        run.Snapshot = await CommitAsync(run, () => _tasks.ReturnExecutionAsync(run.Snapshot!, reason, turnNumber.Value, session.Value, ct)).ConfigureAwait(false);
        run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));

        return HandbackStep.Recorded;
    }

    private sealed record HandbackStep(DirectRunResult? Stop)
    {
        public static HandbackStep Recorded { get; } = new((DirectRunResult?)null);

        public static HandbackStep Refused(RunState run, string message) => new(Build(run, DirectRunStatus.ExecutionFailure, message, run.Snapshot));
    }

    /// <summary>Records RUNNING to BLOCKED for a Primary that did the work, or never delegated it, where the strategy requires delegation. Not recoverable.</summary>
    private Task<TaskSnapshot?> TryBlockExecutionStrategyAsync(RunState run, DirectRunResult result)
        => TryBlockRunningAsync(
            run,
            task => task.WorkflowState == WorkflowState.Running,
            ExecutionStrategyBlock.BlockedReason(result.Reason),
            "after the execution strategy was violated");
}
