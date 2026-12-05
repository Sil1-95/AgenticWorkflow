using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Application.Acceptance;

/// <summary>Why a person's decision on a gate was refused. Nothing was written in any of these cases.</summary>
public enum GateRefusal
{
    /// <summary>The run was created without a final acceptance (<c>acceptance: none</c>): it has no gate to decide, and none is ever created for it afterwards.</summary>
    AcceptanceNotRequired,

    /// <summary>The run has no gate awaiting a decision (it never reached one, or it was already decided and the run moved on).</summary>
    NoPendingGate,

    /// <summary>The named gate is not a gate of this run (another run's gate, or an invented id).</summary>
    UnknownGate,

    /// <summary>The named gate was decided before; a gate is decided once.</summary>
    AlreadyDecided,

    /// <summary>The gate no longer describes the task: its semantic revision, implementation revision or verification is not the current one.</summary>
    NotCurrent,

    /// <summary>The working tree is no longer the exact state that was verified and shown to the person.</summary>
    WorkspaceChanged,

    /// <summary>The working tree could not be inspected, so it cannot be confirmed to be the reviewed state.</summary>
    WorkspaceUnavailable,

    /// <summary>The gate is of another kind than the command decides (an answer to an ACCEPT gate, an acceptance of a CLARIFY question, an approval of an ACCEPT gate...).</summary>
    WrongGateKind,

    /// <summary>The run's history moved while the decision was being made.</summary>
    StateMoved,

    /// <summary>The specification files no longer say what the WHAT gate offered, or what was approved.</summary>
    WhatChanged,

    /// <summary>The preserved copy of the offered specification files is missing or damaged, so what was offered could not be shown again.</summary>
    SnapshotUnavailable,

    /// <summary>The design files no longer say what the HOW gate offered, or what was approved.</summary>
    HowChanged,

    /// <summary>
    /// The run's recorded agent conversation is corrupt or belongs to another run, profile or runtime. Continuing would mean either resuming something that
    /// cannot be trusted or silently starting fresh and losing the context, so the request is refused before anything is recorded.
    /// </summary>
    ConversationUnusable,

    /// <summary>
    /// The accepted change cannot be finalized into the specifications now (it no longer applies cleanly to the current specifications, a destination is not as it was
    /// approved against, or the work failed). Nothing was recorded and nothing in the specification workspace was left changed.
    /// </summary>
    FinalizationBlocked,

    /// <summary>What accepting would do to the specifications is not what the person was shown.</summary>
    FinalizationChanged,

    /// <summary>The acceptance of a task whose specifications are finalized names no finalization preview, so nothing says what the person was shown.</summary>
    FinalizationNotBound,
}

/// <summary>A decision on a gate was refused; <see cref="Reason"/> says why in a form a caller can act on.</summary>
public sealed class GateRefusedException(GateRefusal reason, string message) : Exception(message)
{
    public GateRefusal Reason { get; } = reason;
}

/// <summary>A decision that was recorded: the gate it closed and the task as it now stands.</summary>
/// <param name="Finalization">What accepting does to the specification workspace; null for any other decision and for a task without a specification change.</param>
/// <param name="Unfinished">Set when an ACCEPT is recorded and its finalization did not finish: the task is accepted and not completed.</param>
public sealed record GateOutcome(Gate Gate, TaskChange Change, FinalizationPlan? Finalization = null, UnfinishedFinalization? Unfinished = null);

/// <summary>
/// The person's side of the workflow-owned ACCEPT gate, for runs that require acceptance (a run created with no acceptance has no gate and every decision is refused). It works from nothing but the durable event stream (and, for ACCEPT, a read of the
/// working tree), so it is usable from any later process: the gate does not need the agent session that produced the work.
/// <para>
/// Every decision is an explicit structured action on a named (or the only open) gate. No text is interpreted as a decision. ACCEPT is
/// refused unless the gate is the open one, still current (semantic revision, implementation revision and verification), the approved WHAT and HOW (if any) still
/// match the project files, and the working tree is still exactly the implementation state the gate binds; the controller then records the acceptance and completion in one atomic append, with no
/// agent or model involved. REQUEST CHANGES and cancel only close the gate and are allowed for any open gate, stale or not.
/// </para>
/// </summary>
public sealed class AcceptGateService
{
    private readonly WorkflowTaskService _tasks;
    private readonly IImplementationStateProvider _workspace;
    private readonly SpecificationFinalization? _finalization;

    /// <param name="finalization">
    /// How the specifications of a change-based task are finalized when it is accepted. Without it a task with an approved WHAT or HOW cannot be accepted: promoting
    /// and archiving are the controller's, never skipped.
    /// </param>
    public AcceptGateService(WorkflowTaskService tasks, IImplementationStateProvider workspace, SpecificationFinalization? finalization = null)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(workspace);

        _tasks = tasks;
        _workspace = workspace;
        _finalization = finalization;
    }

    /// <param name="gateId">The gate being accepted; null means "the open gate".</param>
    /// <param name="workspacePath">Where the reviewed working tree is; it must still be exactly the verified state.</param>
    /// <param name="expectedFinalization">
    /// The fingerprint of the finalization preview the person was shown (<see cref="FinalizationPlan.Fingerprint"/>). Required whenever accepting finalizes a
    /// specification change, and refused unless what it would do is exactly that; a task without one needs none.
    /// </param>
    public async Task<GateOutcome> AcceptAsync(
        TaskId taskId,
        GateId? gateId,
        string workspacePath,
        CancellationToken cancellationToken = default,
        string? expectedFinalization = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspacePath);

        // An interrupted finalization of this workspace is completed first (never undone), and nobody else finalizes it meanwhile. It comes before the run is read: the
        // recovery may be what completes this very run, and everything below is checked against the authoritative specifications.
        using var ownership = _finalization is null ? null : await _finalization.EnterAsync(workspacePath, cancellationToken).ConfigureAwait(false);

        var snapshot = await _tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);
        var gate = Resolve(snapshot.Task, gateId, GateType.Accept);

        var eligibility = DirectPathCompletion.Evaluate(snapshot.Task);
        if (!snapshot.Task.IsCurrent(gate) || !eligibility.IsEligible)
        {
            throw new GateRefusedException(
                GateRefusal.NotCurrent,
                $"Gate {gate.Id} no longer describes the run ({(eligibility.IsEligible ? "its implementation or verification is not the current one" : string.Join(", ", eligibility.Reasons))}); it cannot be accepted.");
        }

        // A result is only accepted against the requirement that was approved: the files that state it must still say the same.
        await ApprovedSpecificationRequirement.RequireAsync(
            _workspace as ISpecificationDocumentReader,
            snapshot.Task,
            workspacePath,
            $"gate {gate.Id} cannot be accepted",
            stage => $"request changes to continue, which asks for the {stage} to be approved again",
            cancellationToken).ConfigureAwait(false);
        await RequireUnchangedWorkspaceAsync(snapshot.Task, gate, workspacePath, cancellationToken).ConfigureAwait(false);

        var plan = await PlanFinalizationAsync(snapshot.Task, workspacePath, expectedFinalization, cancellationToken).ConfigureAwait(false);

        if (plan is null)
        {
            var completed = await DecideAsync(() => _tasks.AcceptGateAsync(snapshot, gate.Id, cancellationToken)).ConfigureAwait(false);
            return new GateOutcome(gate, completed);
        }

        // ACCEPT authorizes this exact finalization and is recorded in the run's history before the first current specification changes; COMPLETED is a separate event, recorded once the finalization is done and verified.
        var accepted = await _finalization!.AcceptAsync(_tasks, taskId, gate.Id, plan, workspacePath, cancellationToken).ConfigureAwait(false);

        return new GateOutcome(gate, accepted.Change, plan, accepted.Unfinished);
    }

    /// <summary>
    /// What accepting does to the specifications, refused when it cannot be done or is not what the person was shown. Null when the task has no specification change:
    /// nothing about specifications applies to it.
    /// </summary>
    private async Task<FinalizationPlan?> PlanFinalizationAsync(WorkflowTask task, string workspacePath, string? expected, CancellationToken cancellationToken)
    {
        if (FinalizationPlanner.ChangeOf(task) is null)
            return null;

        if (_finalization is null || _workspace is not ISpecificationDocumentReader reader)
        {
            throw new GateRefusedException(
                GateRefusal.FinalizationBlocked,
                "The task has an approved WHAT or HOW, whose change is finalized into the current specifications when it is accepted, and that cannot be done here. Nothing was recorded.");
        }

        var plan = await _finalization.PlanAsync(reader, workspacePath, task, cancellationToken).ConfigureAwait(false)
                   ?? throw new InvalidOperationException("A task with a specification change has a finalization plan.");

        if (plan.IsBlocked)
        {
            throw new GateRefusedException(
                GateRefusal.FinalizationBlocked,
                $"The accepted change cannot be finalized into the current specifications: {string.Join(" ", plan.Blockers)} Nothing was recorded and nothing was changed; request changes to continue.");
        }

        // What a person accepts is exactly the preview they were shown, whoever asks on their behalf: an acceptance that names none is refused here, not by the caller.
        if (string.IsNullOrWhiteSpace(expected))
        {
            throw new GateRefusedException(
                GateRefusal.FinalizationNotBound,
                "Accepting this task finalizes its specifications, and the acceptance must name the finalization preview it was given. Nothing was recorded. "
                + $"Read the run's status for the preview and its fingerprint, then accept with that fingerprint (aw accept --finalization {plan.Fingerprint}).");
        }

        if (!string.Equals(expected, plan.Fingerprint, StringComparison.Ordinal))
        {
            throw new GateRefusedException(
                GateRefusal.FinalizationChanged,
                "What accepting would do to the specifications is not what you were shown (the files changed since). Nothing was recorded and nothing was changed; read the run's status for the current preview and accept with its current fingerprint.");
        }

        return plan;
    }

    /// <summary>
    /// Closes the gate as not approved and returns the run to RUNNING under a new semantic revision. <paramref name="feedback"/> is required and bounded. It applies
    /// to an ACCEPT gate (the result is changed), to a WHAT gate and to a HOW gate (the proposal is revised, nothing is implemented); never to a CLARIFY question.
    /// </summary>
    public async Task<GateOutcome> RequestChangesAsync(TaskId taskId, GateId? gateId, string feedback, CancellationToken cancellationToken = default, string? workspacePath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feedback);

        if (feedback.Length > GateDecision.MaxFeedbackLength)
            throw new ArgumentException($"Feedback must not exceed {GateDecision.MaxFeedbackLength} characters (was {feedback.Length}).", nameof(feedback));

        using var ownership = _finalization is null || workspacePath is null ? null : await _finalization.EnterAsync(workspacePath, cancellationToken).ConfigureAwait(false);

        var snapshot = await _tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);
        var gate = Resolve(snapshot.Task, gateId, GateType.Accept, alsoGate: GateType.What, andAlsoGate: GateType.How);

        var change = await DecideAsync(() => _tasks.RequestChangesAsync(snapshot, gate.Id, feedback.Trim(), cancellationToken)).ConfigureAwait(false);
        await DiscardPreparedAsync(taskId, ownership, cancellationToken).ConfigureAwait(false);

        return new GateOutcome(gate, change);
    }

    /// <summary>Closes the gate without accepting it and cancels the run.</summary>
    public async Task<GateOutcome> CancelAsync(TaskId taskId, GateId? gateId, CancellationToken cancellationToken = default, string? workspacePath = null)
    {
        using var ownership = _finalization is null || workspacePath is null ? null : await _finalization.EnterAsync(workspacePath, cancellationToken).ConfigureAwait(false);

        var snapshot = await _tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);
        var gate = Resolve(snapshot.Task, gateId, kind: null);

        var change = await DecideAsync(() => _tasks.CancelGateAsync(snapshot, gate.Id, cancellationToken)).ConfigureAwait(false);
        await DiscardPreparedAsync(taskId, ownership, cancellationToken).ConfigureAwait(false);

        return new GateOutcome(gate, change);
    }

    /// <summary>A preparation a crash left behind for a gate that is now closed without acceptance is removed, while the workspace's ownership is still held.</summary>
    private Task DiscardPreparedAsync(TaskId taskId, IDisposable? ownership, CancellationToken cancellationToken)
        => ownership is null ? Task.CompletedTask : _finalization!.TryDiscardPreparedAsync(taskId, cancellationToken);

    /// <summary>
    /// The gate a decision is about: the named one if it belongs to the run and is open, otherwise the run's only open gate. <paramref name="kind"/> is the
    /// gate kind the decision applies to (null for cancel, which closes any gate). Shared by <see cref="ClarificationService"/>.
    /// </summary>
    internal static Gate Resolve(WorkflowTask task, GateId? requested, GateType? kind, GateType? alsoGate = null, GateType? andAlsoGate = null)
    {
        var gate = requested is { } id ? task.Gates.FirstOrDefault(g => g.Id == id) : task.PendingGate;

        if (gate is null)
        {
            // A run created without acceptance has no ACCEPT gate to decide, and none is ever created for it afterwards (a CLARIFY question can still be open).
            if (kind is not (GateType.Clarify or GateType.What or GateType.How) && task.EffectiveAcceptance == AcceptanceRequirement.NotRequired)
            {
                throw new GateRefusedException(
                    GateRefusal.AcceptanceNotRequired,
                    $"Run {task.Id} does not require acceptance (it is {task.WorkflowState}), so it has no ACCEPT gate to decide. Nothing was recorded. "
                    + "Start runs that need your review with 'aw run --acceptance human'.");
            }

            throw requested is { } missing
                ? new GateRefusedException(GateRefusal.UnknownGate, $"Gate {missing} is not a gate of run {task.Id}.")
                : new GateRefusedException(GateRefusal.NoPendingGate, $"Run {task.Id} has no gate awaiting a decision (it is {task.WorkflowState}).");
        }

        if (task.DecisionFor(gate.Id) is { } decision)
            throw new GateRefusedException(GateRefusal.AlreadyDecided, $"Gate {gate.Id} was already decided ({Describe(decision.Action)}); a gate is decided once.");

        if (kind is { } expected && gate.Type != expected && gate.Type != alsoGate && gate.Type != andAlsoGate)
        {
            throw new GateRefusedException(
                GateRefusal.WrongGateKind,
                gate.Type switch
                {
                    GateType.Clarify => $"Gate {gate.Id} is a CLARIFY question, not {Article(expected)} {Name(expected)}; it is answered with 'aw answer {task.Id} --question {gate.Id} --text \"...\"'. Nothing was recorded.",
                    GateType.What => $"Gate {gate.Id} is a WHAT proposal, not {Article(expected)} {Name(expected)}; it is decided with 'aw approve {task.Id} --gate {gate.Id}' or 'aw request-changes {task.Id} --gate {gate.Id} --feedback \"...\"'. Nothing was recorded.",
                    GateType.How => $"Gate {gate.Id} is a HOW proposal, not {Article(expected)} {Name(expected)}; it is decided with 'aw approve {task.Id} --gate {gate.Id}' or 'aw request-changes {task.Id} --gate {gate.Id} --feedback \"...\"'. Nothing was recorded.",
                    _ => $"Gate {gate.Id} is an ACCEPT gate, not {Article(expected)} {Name(expected)}; it is decided with 'aw accept' or 'aw request-changes'. Nothing was recorded.",
                });
        }

        return gate;
    }

    private static string Name(GateType kind) => kind switch
    {
        GateType.Clarify => "clarification question",
        GateType.What => "WHAT proposal",
        GateType.How => "HOW proposal",
        _ => "ACCEPT gate",
    };

    private static string Article(GateType kind) => kind == GateType.Accept ? "an" : "a";

    private async Task RequireUnchangedWorkspaceAsync(WorkflowTask task, Gate gate, string workspacePath, CancellationToken cancellationToken)
    {
        var reviewed = task.ImplementationRevisions.First(r => r.Id == gate.ImplementationRevisionId);

        ImplementationState current;
        try
        {
            current = await _workspace.CaptureAsync(workspacePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new GateRefusedException(
                GateRefusal.WorkspaceUnavailable,
                $"The working tree '{workspacePath}' could not be inspected ({e.Message}), so it cannot be confirmed to be the state the gate describes.");
        }

        if (current.Fingerprint != reviewed.Fingerprint)
        {
            throw new GateRefusedException(
                GateRefusal.WorkspaceChanged,
                $"The working tree changed after its result was recorded, so gate {gate.Id} does not describe it. Nothing was accepted; request changes to continue from the working tree as it is now.");
        }
    }

    internal static async Task<TaskChange> DecideAsync(Func<Task<TaskChange>> decision)
    {
        try
        {
            return await decision().ConfigureAwait(false);
        }
        catch (StaleWorkflowStateException e)
        {
            throw new GateRefusedException(GateRefusal.StateMoved, $"The run changed while the decision was being made; nothing was recorded. {e.Message}");
        }
    }

    internal static string Describe(GateAction action) => action switch
    {
        GateAction.Accept => "accepted",
        GateAction.RequestChanges => "changes requested",
        GateAction.Answer => "answered",
        GateAction.Approve => "approved",
        _ => "cancelled",
    };
}
