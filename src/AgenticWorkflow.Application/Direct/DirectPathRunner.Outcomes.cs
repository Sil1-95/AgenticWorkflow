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
    /// Tells the runtime, before every turn of the Primary, whether it may change the project in it. A turn that must be locked is never sent without the lock.
    /// A Worker is never locked: no delegation exists while the Proof Contract it would work against is missing.
    /// </summary>
    private async Task ApplyImplementationLockAsync(RunState run, Actor actor, AgentSessionId session, bool locked, CancellationToken ct)
    {
        if (actor.IsWorker)
            return;

        if (CanGuard(actor))
        {
            await _guard!.SetImplementationLockedAsync(session, locked, ct).ConfigureAwait(false);
            return;
        }

        if (locked)
        {
            throw new RunStop(
                DirectRunStatus.ExecutionFailure,
                "proof_lock_unavailable: formal PROVE is required and no Proof Contract exists, but this runtime cannot keep the agent from changing the project until one does, so no turn was sent",
                run.Snapshot);
        }
    }

    /// <summary>
    /// The second line of defence behind the harness's own refusal: a turn that was locked must leave the project as it found it, whether or not it also
    /// submitted the contract. Nothing is reverted or recorded as implemented. Null when the project is unchanged, or while a stage is unapproved (the stage's
    /// own rule judges that turn).
    /// </summary>
    private async Task<DirectRunResult?> TryRefuseWorkBeforeContractAsync(RunState run, DirectTaskDefinition definition, ImplementationState before, AgentSessionId session, int turn, CancellationToken ct)
    {
        if (!run.Snapshot!.Task.MayImplement)
            return null;

        var changed = DifferingPaths(before, await _workspace.CaptureAsync(definition.WorkspacePath, ct).ConfigureAwait(false));
        if (changed.Count == 0)
            return null;

        run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));

        return Build(
            run,
            DirectRunStatus.ProofContractMissing,
            $"work_before_proof_contract: formal PROVE is required and the project was changed before its Proof Contract was bound ({ListPaths(changed)}). Nothing was recorded as implemented and nothing was reverted",
            run.Snapshot);
    }

    /// <summary>The no-change conclusions the Primary raised in the turn. A Worker's are never read: the conclusion is not the Worker's to draw.</summary>
    private async Task<IReadOnlyList<AgentNoChangeSignal>> ReadNoChangeReportsAsync(RunState run, Actor actor, AgentSessionId session, AgentTurnNumber turnNumber, CancellationToken ct)
        => actor.IsWorker || _clarifications is not { } support || !CanSignal(actor)
            ? []
            : await ReadSignalsAsync(run, "agent no-change reports", () => support.Signals.CollectNoChangeReportsAsync(session, turnNumber, ct)).ConfigureAwait(false);

    /// <summary>
    /// The state the project has when nothing was implemented under the current semantics: what an earlier revision left, or, when none ever recorded an
    /// implementation, the state this stretch of work began with.
    /// </summary>
    private static ImplementationFingerprint UnimplementedState(WorkflowTask task, ImplementationState baseline)
        => task.LatestImplementationOfEarlierSemantics?.Fingerprint ?? baseline.Fingerprint;

    /// <summary>
    /// Records the Primary's no-change conclusion over exactly <paramref name="current"/>, when it holds: the controller checks what it can (the state, the
    /// authority, the bounds) and leaves the meaning to the Primary and to any reviewer, prover or person who judges it. Returns why nothing was recorded, or
    /// null when it was.
    /// </summary>
    private async Task<string?> TryRecordNoChangeAsync(RunState run, AgentNoChangeSignal report, ImplementationState baseline, ImplementationState current, AgentSessionId session, AgentTurnNumber turnNumber, CancellationToken ct)
    {
        var task = run.Snapshot!.Task;

        if (task.NoChangeRefusal() is { } refusal)
            return refusal;

        if (current.Fingerprint != UnimplementedState(task, baseline))
            return "the project differs from the state the task started from, so it was changed";

        if (!Enum.IsDefined(report.Category))
            return "the category is unknown";

        if (NoChangeDisposition.TextProblem(report.Rationale, report.Evidence) is { } problem)
            return Bound(problem);

        run.Snapshot = await CommitAsync(
            run,
            () => _tasks.ReportNoChangeAsync(run.Snapshot!, report.Category, report.Rationale, report.Evidence, turnNumber.Value, run.Identities[session], current.Fingerprint, ct)).ConfigureAwait(false);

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
