using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Finalization;

namespace AgenticWorkflow.Cli.Controller;

/// <summary>
/// How often the controller retries an interrupted finalization: first after <see cref="FirstDelay"/>, then after twice the previous delay, never more than
/// <see cref="LongestDelay"/> apart. The delay is bounded, the number of attempts is not.
/// </summary>
internal sealed record FinalizationRetryPolicy
{
    public TimeSpan FirstDelay { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan LongestDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The clock the delays are measured on.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>
/// Finishes interrupted specification finalizations for as long as the controller runs, so what needs no person never waits for one to do something. It looks at the
/// workspace records under the state root and, for each that nothing has stopped, makes exactly the recovery every other path makes (forward after an ACCEPT, discarded
/// without one): no agent, no model, no decision. A record noted as blocked, or one that cannot be read, waits for a person and is left alone; once it changes it is
/// looked at afresh. A finalization another process owns right now is left to it.
/// </summary>
internal sealed class AutomaticFinalizationRecovery(SpecificationFinalization finalization, FinalizationRetryPolicy policy, Action<string> log)
{
    private static readonly TimeSpan LongestLookInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ShortestLookInterval = TimeSpan.FromMilliseconds(10);

    private readonly Dictionary<string, Schedule> _schedules = new(StringComparer.Ordinal);

    public async Task RunAsync(CancellationToken stopped)
    {
        var interval = TimeSpan.FromTicks(Math.Clamp(policy.FirstDelay.Ticks, ShortestLookInterval.Ticks, LongestLookInterval.Ticks));

        while (true)
        {
            await Task.Delay(interval, policy.Time, stopped).ConfigureAwait(false);
            await SweepAsync(stopped).ConfigureAwait(false);
        }
    }

    /// <summary>One look at the records: attempts whatever is due now.</summary>
    internal async Task SweepAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, PendingFinalization> waiting;

        try
        {
            waiting = finalization.Pending.List().Where(record => !record.IsBlocked).ToDictionary(record => record.Workspace, StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var gone in _schedules.Keys.Where(workspace => !waiting.ContainsKey(workspace)).ToList())
            _schedules.Remove(gone);

        foreach (var (workspace, record) in waiting)
        {
            // A record not seen before, or one that changed, starts over.
            if (!_schedules.TryGetValue(workspace, out var schedule) || schedule.Record != record)
            {
                _schedules[workspace] = new Schedule(record, policy.Time.GetTimestamp(), policy.FirstDelay, Failures: 0);

                continue;
            }

            if (policy.Time.GetElapsedTime(schedule.Since) >= schedule.Delay)
                await AttemptAsync(schedule, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task AttemptAsync(Schedule schedule, CancellationToken cancellationToken)
    {
        var record = schedule.Record;

        try
        {
            if (!await finalization.TryRecoverAsync(record.Workspace, cancellationToken).ConfigureAwait(false))
                return;

            _schedules.Remove(record.Workspace);
            log($"run {record.RunId}: its specification finalization was recovered automatically (after {schedule.Failures} failed attempts)");
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromTicks(Math.Min(schedule.Delay.Ticks * 2, policy.LongestDelay.Ticks));
            var failures = schedule.Failures + 1;
            _schedules[record.Workspace] = schedule with { Since = policy.Time.GetTimestamp(), Delay = delay, Failures = failures };

            // Never the message: it carries paths. An attempt that simply could not finish yet arrives as the refusal other callers get, which is no news of its own here.
            var outcome = e is GateRefusedException ? "did not finish" : $"failed unexpectedly ({e.GetType().Name})";

            log(NeedsPerson(record.Workspace)
                ? $"run {record.RunId}: automatic recovery attempt {failures} stopped at something only a person can resolve; automatic retries have stopped"
                : $"run {record.RunId}: automatic recovery attempt {failures} {outcome}; next in {delay.TotalSeconds:0.###}s");
        }
    }

    private bool NeedsPerson(string workspace)
    {
        try
        {
            return finalization.Pending.Find(workspace) is { IsBlocked: true };
        }
        catch (FinalizationConflictException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not known: the next attempt finds out.
            return false;
        }
    }

    /// <param name="Since">When the current delay started, as a timestamp of the policy's clock.</param>
    private sealed record Schedule(PendingFinalization Record, long Since, TimeSpan Delay, int Failures);
}
