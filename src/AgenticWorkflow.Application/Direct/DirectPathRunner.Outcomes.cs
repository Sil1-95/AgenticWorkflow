using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.Direct;

// What has to hold before an agent's turn can count as the task's work. A task that requires formal PROVE is locked against modification until its Proof
// Contract is bound; and a project left unchanged is the task's result only when the Primary says so explicitly (report_no_change), never because a turn
// ended and the checks happened to pass.
public sealed partial class DirectPathRunner
{
    private bool CanGuard(Actor actor)
        => _guard is { } guard && guard.CanGuard(actor.Profile, actor.Purpose);

    /// <summary>
    /// Tells the runtime, before every turn of the Primary, what it may change in it. A turn that must be locked is never sent without the lock. A Worker is never
    /// locked: no delegation exists while the Proof Contract it would work against is missing.
    /// </summary>
    /// <summary>
    /// Tells the runtime, before every turn of the Primary or a Worker, what it may change in it. A turn that must be held still is never sent without that lock;
    /// where only files are fenced, a runtime that cannot fence them is judged by what the turn changed.
    /// </summary>
    private async Task ApplyWriteAuthorityAsync(RunState run, Actor actor, AgentSessionId session, WriteAuthority authority, CancellationToken ct)
    {
        if (CanGuard(actor))
        {
            await _guard!.SetWriteAuthorityAsync(session, authority, ct).ConfigureAwait(false);
            return;
        }

        if (!authority.IsImplementation && authority.RestrictsCommands)
        {
            throw new RunStop(
                DirectRunStatus.ExecutionFailure,
                "proof_lock_unavailable: formal PROVE is required and no Proof Contract exists, but this runtime cannot keep the agent from changing the project until one does, so no turn was sent",
                run.Snapshot);
        }
    }

    /// <summary>The no-change conclusions the Primary raised in the turn. A Worker's are never read: the conclusion is not the Worker's to draw.</summary>
    private async Task<IReadOnlyList<AgentNoChangeSignal>> ReadNoChangeReportsAsync(RunState run, Actor actor, AgentSessionId session, AgentTurnNumber turnNumber, CancellationToken ct)
        => actor.IsWorker || _clarifications is not { } support || !CanSignal(actor)
            ? []
            : await ReadSignalsAsync(run, "agent no-change reports", () => support.Signals.CollectNoChangeReportsAsync(session, turnNumber, ct)).ConfigureAwait(false);

    /// <summary>
    /// Records the Primary's no-change conclusion over exactly <paramref name="current"/>, when it holds: the controller checks what it can (the state, the
    /// authority, the bounds) and leaves the meaning to the Primary and to any reviewer, prover or person who judges it. Returns why nothing was recorded, or
    /// null when it was.
    /// </summary>
    private async Task<string?> TryRecordNoChangeAsync(RunState run, DirectTaskDefinition definition, AgentNoChangeSignal report, ImplementationState baseline, ImplementationState current, AgentSessionId session, AgentTurnNumber turnNumber, CancellationToken ct)
    {
        var task = run.Snapshot!.Task;

        if (task.NoChangeRefusal() is { } refusal)
            return refusal;

        if (!IsUnimplemented(task, definition, baseline, current))
            return "the project differs from the state the task started from, so it was changed";

        if (!Enum.IsDefined(report.Category))
            return "the category is unknown";

        if (NoChangeDisposition.TextProblem(report.Rationale, report.Evidence) is { } problem)
            return Bound(problem);

        run.Snapshot = await CommitAsync(
            run,
            () => _tasks.ReportNoChangeAsync(run.Snapshot!, report.Category, report.Rationale, report.Evidence, turnNumber.Value, run.Identities[session], current.Fingerprint, current.SpecificationIdentity, ct)).ConfigureAwait(false);

        run.Notes.Add("the Primary concluded that no project change is required; the unchanged project goes to verification and is judged as the task's result");
        return null;
    }

    /// <summary>Records RUNNING to BLOCKED for work that ended with the project unchanged and no conclusion that it should be. Not recoverable.</summary>
    private Task<TaskSnapshot?> TryBlockUnchangedAsync(RunState run, DirectRunResult result)
        => TryBlockRunningAsync(
            run,
            task => task.WorkflowState == WorkflowState.Running,
            UnchangedWorkspaceBlock.BlockedReason(result.Reason),
            "after the project stayed unchanged without a no-change conclusion");
}
