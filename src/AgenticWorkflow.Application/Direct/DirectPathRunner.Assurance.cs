using System.Runtime.ExceptionServices;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Application.Direct;

// What REVIEW and PROVE share. A reviewer or prover may execute whatever shows it what it needs, and may not change the candidate it judges. The controller does not
// predict what a command will do: it starts a judge only on the verified candidate, and compares the workspace once that judge's session has ended, however its
// turns went. A candidate that moved is never judged, recorded or taken as a new starting point.
public sealed partial class DirectPathRunner
{
    /// <summary>
    /// What the turns of one judge came to, with nothing recorded yet: why the run stops, or how the verdict is recorded once the candidate is seen to be as the judge
    /// found it.
    /// </summary>
    private sealed record Judgement(DirectRunResult? Stop, Func<Task>? Record)
    {
        public static Judgement Stopped(DirectRunResult stop) => new(stop, null);

        public static Judgement Recorded(Func<Task> record) => new(null, record);
    }

    /// <summary>Who is judging, and how the run ends when it changed the candidate.</summary>
    private sealed record Judge(string Name, string Verdict, DirectRunStatus ModifiedCandidate)
    {
        public static Judge Reviewer { get; } = new("reviewer", "report", DirectRunStatus.ReviewerModifiedWorkspace);

        public static Judge Prover { get; } = new("prover", "proof", DirectRunStatus.ProverModifiedWorkspace);
    }

    /// <summary>
    /// Why no judge may be started on <paramref name="current"/>, or null: it must be exactly the implementation that was verified. Anything else is left as it is,
    /// neither adopted nor verified again; the run is stranded as recoverable, so it goes on once the verified files are back, or is aborted.
    /// </summary>
    private static DirectRunResult? RefuseUnverifiedCandidate(RunState run, ImplementationState current)
        => WorkspaceChanges.IsAt(current, run.Snapshot!.Task.CurrentImplementationRevision!)
            ? null
            : Build(
                run,
                DirectRunStatus.ExecutionFailure,
                "candidate_changed: the workspace is no longer the verified candidate, so its verification does not apply and nothing was judged. Restore the verified files, then continue; or abort the run",
                run.Snapshot);

    /// <summary>
    /// Keeps the verified candidate as the baseline of a retry, so that a judge started again is never given a changed workspace to start from. One that cannot be kept
    /// is noted: such a retry is then accepted only while the workspace still is the candidate.
    /// </summary>
    private async Task KeepCandidateBaselineAsync(RunState run, ImplementationState candidate, CancellationToken ct)
    {
        if (_clarifications is not { } support)
            return;

        try
        {
            await support.Baselines.SaveAsync(run.TaskId, new GateId(run.Snapshot!.Task.CurrentVerification!.Id.Value), candidate, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            run.Notes.Add($"the workspace baseline of the verified candidate could not be kept ({e.GetType().Name}: {e.Message}); a retry is accepted only while the workspace still is that candidate");
        }
    }

    /// <summary>
    /// Holds one judge to its candidate. <paramref name="turns"/> runs the judge's turns and says what they came to. However they ended (a verdict, none, an unusable
    /// one, a failed turn or a failed runtime), the session is then stopped and the workspace compared with <paramref name="candidate"/>. A candidate that moved
    /// blocks the run whatever the turns came to; only an unchanged one lets the verdict be recorded, or the other stop stand.
    /// </summary>
    private async Task<ReviewStep> JudgeCandidateAsync(
        RunState run,
        DirectTaskDefinition definition,
        Judge judge,
        AgentSessionId session,
        ImplementationState candidate,
        Func<Task<Judgement>> turns,
        CancellationToken ct)
    {
        Judgement? judgement = null;
        ExceptionDispatchInfo? failure = null;
        bool stopped;

        try
        {
            judgement = await turns().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            failure = ExceptionDispatchInfo.Capture(e);
        }
        finally
        {
            // Stopped before the candidate is looked at, so that a session still at work is not compared while it writes.
            stopped = await StopSessionAsync(session, run).ConfigureAwait(false);
        }

        var after = await ObserveAsync(run, definition, ct).ConfigureAwait(false);

        if (WorkspaceChanges.Any(candidate, after))
        {
            if ((failure?.SourceException.Message ?? judgement!.Stop?.Reason) is { } alsoEnded)
                run.Notes.Add($"the {judge.Name}'s turn had also ended without a usable {judge.Verdict}: {Bound(alsoEnded)}");

            return new ReviewStep(ModifiedCandidate(run, judge, candidate, after));
        }

        // The judge's last turn is judged by the same comparison, however it ended: what changes from here on is not laid to it.
        await SettleTurnAsync(run, candidate, ct).ConfigureAwait(false);

        failure?.Throw();

        if (judgement!.Stop is { } stop)
        {
            // A wait nobody could answer ends with its session: confirmed gone, the workflow no longer claims to be waiting.
            if (stop.Status == DirectRunStatus.NativeInteractionUnavailable && stopped
                && await TryBlockAfterSessionEndedAsync(run, session).ConfigureAwait(false) is { } blocked)
            {
                stop = stop with { Task = blocked };
            }

            return new ReviewStep(stop);
        }

        await judgement.Record!().ConfigureAwait(false);

        return new ReviewStep(null);
    }

    private static DirectRunResult ModifiedCandidate(RunState run, Judge judge, ImplementationState candidate, ImplementationState after)
    {
        var paths = WorkspaceChanges.Between(candidate, after);
        var changed = paths.Count == 0 ? "the workspace fingerprint moved" : ListPaths(paths);

        return Build(
            run,
            judge.ModifiedCandidate,
            $"{judge.Name}_modified_workspace: the {judge.Name} changed the workspace ({changed}); its {judge.Verdict} was not recorded and nothing was reverted",
            run.Snapshot);
    }
}
