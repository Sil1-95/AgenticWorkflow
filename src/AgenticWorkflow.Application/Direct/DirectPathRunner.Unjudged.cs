using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Application.Direct;

// A task with specification files in force has files no turn may change. A turn that ends is judged; one that is interrupted is not, and whoever continues must not
// take what it left as the new starting point. So what each turn started from is kept until it has been judged, and compared before anything else is done.
public sealed partial class DirectPathRunner
{
    /// <summary>
    /// Keeps <paramref name="before"/>, the workspace as the turn about to be sent finds it, until that turn is judged. A turn whose start cannot be kept is not
    /// sent. Nothing is kept for a task without specification files in force.
    /// </summary>
    private async Task KeepUnjudgedTurnAsync(RunState run, ImplementationState before, CancellationToken ct)
    {
        if (before.Specification is null || _clarifications is not { } support)
            return;

        try
        {
            await support.UnjudgedTurns.SaveAsync(run.TaskId, new UnjudgedTurn(before, SpecificationLayout.ApprovedBy(run.Snapshot!.Task)), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new RunStop(
                DirectRunStatus.ExecutionFailure,
                $"turn_record_unavailable: the workspace the next turn starts from could not be kept ({e.GetType().Name}: {e.Message}), so the turn was not sent",
                run.Snapshot);
        }
    }

    /// <summary>Forgets what was kept for the turn that started from <paramref name="before"/>, which has now been judged.</summary>
    private async Task SettleTurnAsync(RunState run, ImplementationState before, CancellationToken ct)
    {
        if (before.Specification is null || _clarifications is not { } support)
            return;

        try
        {
            await support.UnjudgedTurns.ClearAsync(run.TaskId, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new RunStop(
                DirectRunStatus.ExecutionFailure,
                $"turn_record_not_cleared: the judged turn could not be forgotten ({e.GetType().Name}: {e.Message}), so nothing further was done",
                run.Snapshot);
        }
    }

    /// <summary>
    /// Judges a reviewer's or a prover's turn as soon as it has ended, whatever it reported: if it left the controller-owned files alone it is forgotten, so that
    /// what changes later is not laid to it. One that did not end, or that changed them, stays on record.
    /// </summary>
    private async Task SettleEndedReadOnlyTurnAsync(RunState run, DirectTaskDefinition definition, ImplementationState before, AgentTurnOutcome outcome, CancellationToken ct)
    {
        if (before.Specification is null || outcome.Status is not (AgentTurnStatus.Done or AgentTurnStatus.Error))
            return;

        var after = await ObserveAsync(run, definition, ct).ConfigureAwait(false);

        if (new UnjudgedTurn(before, SpecificationLayout.ApprovedBy(run.Snapshot!.Task)).ControllerOwnedChanges(after).Count == 0)
            await SettleTurnAsync(run, before, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Before a stretch takes anything as its starting point: whether a turn that was interrupted changed files the controller owns. If it did, the run ends as a
    /// specification violation, as it would had the turn been judged when it was made; nothing is reverted. A kept turn that cannot be read, or that does not agree
    /// with the task, stops the run and stays on record. Null when no turn was left unjudged, or the one that was left those files alone.
    /// </summary>
    private async Task<DirectRunResult?> TryRefuseInterruptedChangesAsync(RunState run, DirectTaskDefinition definition, CancellationToken ct)
    {
        if (definition.SpecificationFor(run.Snapshot!.Task) is not { } layout || _clarifications is not { } support)
            return null;

        UnjudgedTurn? interrupted;

        try
        {
            interrupted = await support.UnjudgedTurns.FindAsync(run.TaskId, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Build(
                run,
                DirectRunStatus.ExecutionFailure,
                $"turn_record_unreadable: what an interrupted turn started from cannot be read ({e.Message}), so whether it changed controller-owned files cannot be judged and nothing was started",
                run.Snapshot);
        }

        if (interrupted is null)
            return null;

        // Checked before the record is relied on for anything: it never chooses which files are looked at, and never narrows what was the controller's.
        if (interrupted.DisagreementWith(layout, SpecificationLayout.ApprovedBy(run.Snapshot.Task)) is { } disagreement)
        {
            return Build(
                run,
                DirectRunStatus.ExecutionFailure,
                $"turn_record_untrusted: what was kept for an interrupted turn does not agree with the task ({disagreement}), so whether it changed controller-owned files cannot be judged and nothing was started",
                run.Snapshot);
        }

        var current = await ObserveAsync(run, definition, ct).ConfigureAwait(false);
        var changed = interrupted.ControllerOwnedChanges(current);

        if (changed.Count > 0)
        {
            return Build(
                run,
                DirectRunStatus.SpecificationViolation,
                $"specification_violation: {interrupted.Approved.ControllerOwnedFiles()} are controller-owned, and they changed during a turn that was interrupted before it could be judged ({ListPaths(changed)}). Nothing was recorded as implemented and nothing was reverted",
                run.Snapshot);
        }

        await SettleTurnAsync(run, interrupted.Before, ct).ConfigureAwait(false);

        return null;
    }
}
