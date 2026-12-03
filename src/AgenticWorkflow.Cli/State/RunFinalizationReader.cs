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
    /// <summary>The plan, or null when no ACCEPT gate is pending, the task has no specification change, the workspace is unknown, or its finalization is interrupted.</summary>
    public async Task<FinalizationPlan?> ReadAsync(WorkflowTask task, RunMetadata? metadata, CancellationToken cancellationToken)
    {
        if (task.PendingGate is not { Type: GateType.Accept } || metadata is null || ReadRecovery(metadata, task) is not null)
            return null;

        return await services.FinalizationFor(store).PlanAsync(services.SpecificationDocuments, metadata.Workspace, task, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The interrupted finalization of the run's workspace, or null when there is none. Whether the person's ACCEPT stands is read from <paramref name="task"/>'s history when
    /// the finalization is that task's; the workspace record's own note of it only stands in for a task that is not at hand.
    /// </summary>
    public FinalizationRecoveryView? ReadRecovery(RunMetadata metadata, WorkflowTask? task = null)
    {
        try
        {
            return services.PendingFinalizations.Find(metadata.Workspace) is { } pending
                ? new FinalizationRecoveryView { Owner = pending.RunId, Accepted = IsAccepted(pending, task), ConflictPath = pending.BlockedPath, Conflict = pending.BlockedReason }
                : null;
        }
        catch (FinalizationConflictException e)
        {
            return new FinalizationRecoveryView { Owner = "unknown", Accepted = false, Conflict = e.Message };
        }
    }

    private static bool IsAccepted(PendingFinalization pending, WorkflowTask? task)
        => task is not null && Guid.TryParse(pending.RunId, out var run) && task.Id.Value == run && Guid.TryParse(pending.GateId, out var gate)
            ? task.DecisionFor(new GateId(gate)) is { Action: GateAction.Accept }
            : pending.Accepted;
}
