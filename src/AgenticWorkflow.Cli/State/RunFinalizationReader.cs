using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// What accepting a run's pending ACCEPT gate will do to its specification workspace, observed from the project's files now. It is the same plan <c>aw accept</c> applies
/// (<see cref="FinalizationPlanner"/>), computed without writing anything, so what a person is shown and what is done cannot differ. While a finalization of the workspace
/// is interrupted its files are not authoritative: nothing is planned from them, and <see cref="ReadRecovery"/> says so instead. Reading never repairs.
/// </summary>
internal sealed class RunFinalizationReader(CliServices services, RunStore store)
{
    /// <summary>The owner reported for a record that cannot be read.</summary>
    public const string UnknownOwner = "unknown";

    /// <summary>The plan, or null when no ACCEPT gate is pending, the task has no specification change, the workspace is unknown, or its finalization is interrupted.</summary>
    public async Task<FinalizationPlan?> ReadAsync(WorkflowTask task, RunMetadata? metadata, CancellationToken cancellationToken)
    {
        if (task.PendingGate is not { Type: GateType.Accept } || metadata is null || await ReadRecoveryAsync(metadata.Workspace, task, cancellationToken).ConfigureAwait(false) is not null)
            return null;

        return await services.FinalizationFor(store).PlanAsync(services.SpecificationDocuments, metadata.Workspace, task, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The unfinished finalization of the workspace, or null when there is none. Whether the person's ACCEPT stands, and whether the run is completed, is read from the owning
    /// run's history (<paramref name="task"/> when it is that run); the workspace record's own note only stands in for a run that cannot be read. An accepted task whose
    /// record is gone is reported too: it cannot be completed.
    /// </summary>
    public async Task<FinalizationRecoveryView?> ReadRecoveryAsync(string workspacePath, WorkflowTask? task, CancellationToken cancellationToken)
    {
        PendingFinalization? pending;

        try
        {
            pending = services.PendingFinalizations.Find(workspacePath);
        }
        catch (FinalizationConflictException e)
        {
            return new FinalizationRecoveryView { Owner = UnknownOwner, Accepted = false, Conflict = e.Message };
        }

        if (task?.AcceptedPendingCompletion is not null && !IsOwner(pending, task))
        {
            // The record is made before the ACCEPT and removed only after COMPLETED, so a history read after it was found absent decides: still accepted means it is lost.
            task = await TryReplayAsync(task.Id, cancellationToken).ConfigureAwait(false);

            if (task?.AcceptedPendingCompletion is not null)
            {
                return new FinalizationRecoveryView
                {
                    Owner = task.Id.ToString(),
                    Accepted = true,
                    Conflict = SpecificationFinalization.MissingRecord(services.FinalizationFor(store).JournalDirectory(task.Id)),
                };
            }
        }

        if (pending is null)
            return null;

        var owner = IsOwner(pending, task) ? task : await TryReplayAsync(new TaskId(Guid.Parse(pending.RunId)), cancellationToken).ConfigureAwait(false);
        var accepted = owner is null ? pending.Accepted : owner.DecisionFor(new GateId(Guid.Parse(pending.GateId))) is { Action: GateAction.Accept };
        var completed = accepted && owner?.WorkflowState == WorkflowState.Completed;

        // A completed run's result was verified before its COMPLETED was recorded: whatever an earlier attempt noted no longer asks anything of anyone.
        return new FinalizationRecoveryView
        {
            Owner = pending.RunId,
            Accepted = accepted,
            Completed = completed,
            ConflictPath = completed ? null : pending.BlockedPath,
            Conflict = completed ? null : pending.BlockedReason,
        };
    }

    private static bool IsOwner(PendingFinalization? pending, WorkflowTask? task)
        => pending is not null && task is not null && Guid.TryParse(pending.RunId, out var run) && task.Id.Value == run;

    private async Task<WorkflowTask?> TryReplayAsync(TaskId runId, CancellationToken cancellationToken)
    {
        try
        {
            return await store.ReplayAsync(runId, cancellationToken).ConfigureAwait(false);
        }
        catch (RunStateException)
        {
            return null;
        }
    }
}
