using System.Diagnostics;
using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Cli.Controller;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Events;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Specifications;
using AgenticWorkflow.Execution.Local;
using AgenticWorkflow.Persistence.Sqlite;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// What happens once the ACCEPT is recorded and finalizing it does not finish: it is said to be accepted and pending, never refused; and a running controller finishes
/// by itself whatever needs no person, with a delay that is bounded and attempts that are not.
/// </summary>
public sealed partial class FinalizationCliTests
{
    private const string NothingRecorded = "Nothing was recorded";

    /// <summary>The real finalizer, whose promotion fails the way a held file fails it for as long as <see cref="Held"/> is set.</summary>
    private sealed class HeldFinalizer : ISpecificationFinalizer
    {
        private readonly LocalSpecificationFinalizer _inner = new();
        private readonly object _gate = new();
        private readonly List<long> _attempts = [];
        private volatile bool _held = true;

        public bool Held
        {
            get => _held;
            set => _held = value;
        }

        public TimeProvider Time { get; init; } = TimeProvider.System;

        public Action? BeforePromote { get; set; }

        public Action? BeforeDiscard { get; set; }

        /// <summary>When each promotion was attempted, on <see cref="Time"/>.</summary>
        public IReadOnlyList<long> Attempts
        {
            get
            {
                lock (_gate)
                    return [.. _attempts];
            }
        }

        public Task<bool> ArchiveExistsAsync(string workspacePath, SpecificationChange change, CancellationToken cancellationToken = default)
            => _inner.ArchiveExistsAsync(workspacePath, change, cancellationToken);

        public Task<bool> HasJournalAsync(string journalDirectory, CancellationToken cancellationToken = default) => _inner.HasJournalAsync(journalDirectory, cancellationToken);

        public Task PrepareAsync(string workspacePath, string journalDirectory, FinalizationPlan plan, string taskId, string gateId, CancellationToken cancellationToken = default)
            => _inner.PrepareAsync(workspacePath, journalDirectory, plan, taskId, gateId, cancellationToken);

        public Task PromoteAsync(PendingFinalization record, CancellationToken cancellationToken = default)
        {
            lock (_gate)
                _attempts.Add(Time.GetTimestamp());

            BeforePromote?.Invoke();

            return Held ? throw new UnauthorizedAccessException("Access to the path is denied.") : _inner.PromoteAsync(record, cancellationToken);
        }

        public Task DiscardAsync(string journalDirectory, CancellationToken cancellationToken = default)
        {
            BeforeDiscard?.Invoke();

            return _inner.DiscardAsync(journalDirectory, cancellationToken);
        }
    }

    /// <summary>A console whose first write fails, as a reader that went away in the middle of a report makes one.</summary>
    private sealed class BreakingWriter : StringWriter
    {
        private bool _broken;

        public override void Write(string? value)
        {
            Break();
            base.Write(value);
        }

        public override void WriteLine(string? value)
        {
            Break();
            base.WriteLine(value);
        }

        private void Break()
        {
            if (_broken)
                return;

            _broken = true;

            throw new InvalidOperationException("the report cannot be written");
        }
    }

    /// <summary>A clock that stops working when told to, which the automatic recovery cannot get past: a failure nothing in it foresees.</summary>
    private sealed class BreakingClock : TimeProvider
    {
        private volatile bool _broken;

        public void Break() => _broken = true;

        public override long GetTimestamp() => _broken ? throw new InvalidOperationException(@"C:\somewhere\private") : base.GetTimestamp();
    }

    private static readonly string[] SaysNotRecorded = ["REFUSED", "refused", NothingRecorded, "nothing was recorded", "not known", "may or may not", "could not be confirmed"];

    private static void AssertSaysRecorded(string told)
    {
        Assert.Contains("Your ACCEPT is recorded", told);
        Assert.All(SaysNotRecorded, phrase => Assert.DoesNotContain(phrase, told));
    }

    private static async Task AssertAcceptedOnceAsync(CliHarness harness, TaskId runId, GateId gate)
        => Assert.Single((await HistoryOfAsync(harness, runId)).Select(e => e.Payload).OfType<GateDecided>(), d => d.Decision.GateId == gate);

    private static string ControllerLogOf(CliHarness harness)
    {
        using var stream = new FileStream(new ControllerPaths(harness.Home).Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }

    private static readonly FinalizationRetryPolicy Quickly = new() { FirstDelay = TimeSpan.FromMilliseconds(20), LongestDelay = TimeSpan.FromMilliseconds(80) };

    /// <summary>For a test about what is answered at once: no automatic attempt gets in its way.</summary>
    private static readonly FinalizationRetryPolicy NotDuringThisTest = new() { FirstDelay = TimeSpan.FromHours(1), LongestDelay = TimeSpan.FromHours(1) };

    private static async Task<AcceptTaskRequest> AcceptRequestOfAsync(CliHarness harness, TaskId runId, GateId gate)
    {
        var shown = await FingerprintAsync(harness, runId);
        var task = await LoadAsync(harness, runId);
        var asked = task.Gates.Single(g => g.Id == gate);

        return new AcceptTaskRequest
        {
            TaskId = runId.ToString(),
            GateId = gate.ToString(),
            SemanticRevisionId = asked.SemanticRevisionId.ToString(),
            ImplementationRevisionId = asked.ImplementationRevisionId!.Value.ToString(),
            VerificationRunId = asked.VerificationRunId!.Value.ToString(),
            Finalization = shown,
        };
    }

    private static async Task<IReadOnlyList<EventEnvelope>> HistoryOfAsync(CliHarness harness, TaskId runId)
    {
        var store = await SqliteEventStore.OpenAsync(new RunStore(harness.Home).DatabasePath(runId));

        return await store.LoadAsync(runId);
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var clock = Stopwatch.StartNew();

        while (!await condition())
        {
            Assert.True(clock.Elapsed < ControllerTestSupport.Patience, $"Timed out waiting for: {what}.");
            await Task.Delay(20);
        }
    }

    private static AutomaticFinalizationRecovery RecoveryOver(CliHarness harness, FinalizationRetryPolicy policy)
        => new(harness.Services().FinalizationFor(new RunStore(harness.Home)), policy, _ => { });

    /// <summary>Lets simulated seconds pass one at a time, looking at the records after each, and returns at which of them a promotion was attempted.</summary>
    private static async Task<List<int>> PassSecondsAsync(AutomaticFinalizationRecovery recovery, ManualTimeProvider clock, HeldFinalizer finalizer, int seconds)
    {
        var attempted = new List<int>();

        for (var second = 0; second <= seconds; second++)
        {
            var before = finalizer.Attempts.Count;
            await recovery.SweepAsync(CancellationToken.None);

            if (finalizer.Attempts.Count > before)
                attempted.Add(second);

            clock.Advance(TimeSpan.FromSeconds(1));
        }

        return attempted;
    }

    // ---- a recorded ACCEPT is never refused --------------------------------------------------------------------------------------

    [Fact]
    public async Task An_ACCEPT_whose_promotion_is_interrupted_is_reported_as_recorded_and_pending_and_never_as_refused()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var finalizer = new HeldFinalizer();
        harness.Finalizer = finalizer;

        var exit = await AcceptShownAsync(harness, runId, gate);

        Assert.Equal(ExitCodes.AcceptedNotCompleted, exit);
        var told = harness.Out.ToString() + harness.Error;
        Assert.Contains("Your ACCEPT is recorded and stands. Finalization was interrupted and is still pending; the run is not completed yet.", told);
        Assert.Contains("Access to the path is denied.", told);
        Assert.DoesNotContain("REFUSED", told);
        Assert.DoesNotContain("refused", told);
        Assert.DoesNotContain(NothingRecorded, told);
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);

        // it cannot be accepted a second time, and asking records nothing
        var recorded = (await LoadAsync(harness, runId)).LastSequence;
        harness.ResetOutput();
        Assert.NotEqual(0, await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString()));
        Assert.Contains($"run {runId}, whose ACCEPT is recorded", harness.Error.ToString());
        Assert.Equal(recorded, (await LoadAsync(harness, runId)).LastSequence);
        Assert.DoesNotContain($"aw accept {runId}", await StatusAsync(harness, runId));

        finalizer.Held = false;
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));
        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task An_ACCEPT_whose_promotion_stops_at_a_conflict_is_recorded_and_needs_the_person_and_is_still_not_refused()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = new FaultingFinalizer(new LocalSpecificationFinalizer()) { BeforePromote = () => EditSomeoneElses(harness) };

        var exit = await AcceptShownAsync(harness, runId, gate);

        Assert.Equal(ExitCodes.AcceptedNotCompleted, exit);
        var told = harness.Out.ToString() + harness.Error;
        Assert.Contains("Your ACCEPT is recorded and stands. Finalization stopped and needs you; the run is not completed yet. Automatic retries have stopped.", told);
        Assert.Contains($"Automatic retries have stopped: once that is repaired, 'aw continue {runId}' tries again.", told);
        Assert.Contains(OtherSpecPath, told);
        Assert.DoesNotContain("REFUSED", told);
        Assert.DoesNotContain(NothingRecorded, told);
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);
        Assert.Equal(OtherSpecPath, PendingOf(harness)!.BlockedPath);
    }

    [Fact]
    public async Task The_controller_answers_an_interrupted_ACCEPT_with_a_result_that_says_it_is_recorded_and_pending()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = new HeldFinalizer();
        var request = await AcceptRequestOfAsync(harness, runId, gate);
        await using var controller = await SupervisedController.StartAsync(harness, retry: NotDuringThisTest);

        var reply = await controller.SendAsync(request);

        Assert.True(reply.Ok);
        Assert.Null(reply.Error);
        var accepted = Assert.IsType<WorkflowAcceptedResult>(reply.Result);
        Assert.False(accepted.UnfinishedFinalization!.NeedsPerson);
        Assert.Contains("Access to the path is denied.", accepted.UnfinishedFinalization.Detail);
        Assert.Equal(StageReason.AcceptedAwaitingCompletion, accepted.Task.StageReason);
        Assert.Null(accepted.Task.PendingRequest);
        Assert.False(accepted.Task.Operational!.FinalizationRecovery!.NeedsPerson);
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);

        // the wire form a client of 'aw ctl send' reads
        var decoded = ControllerWire.DecodeFromController<ControllerReply>(ControllerWire.Encode(reply));
        Assert.Equal(accepted.UnfinishedFinalization, Assert.IsType<WorkflowAcceptedResult>(decoded.Result).UnfinishedFinalization);
    }

    [Fact]
    public async Task An_ACCEPT_handed_to_a_running_controller_says_it_is_recorded_when_its_finalization_is_interrupted()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = new HeldFinalizer();
        var shown = await FingerprintAsync(harness, runId);
        await using var controller = await SupervisedController.StartAsync(harness, retry: NotDuringThisTest);
        harness.ResetOutput();

        var exit = await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown);

        Assert.Equal(ExitCodes.AcceptedNotCompleted, exit);
        var told = harness.Out.ToString() + harness.Error;
        Assert.Contains("ACCEPT RECORDED", told);
        Assert.DoesNotContain("refused", told);
        Assert.DoesNotContain(NothingRecorded, told);
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);
    }

    // ---- nothing after the ACCEPT can take it back -----------------------------------------------------------------------------------

    [Fact]
    public async Task An_unexpected_failure_during_promotion_is_told_as_a_recorded_ACCEPT_and_a_later_recovery_rolls_it_forward()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var finalizer = new HeldFinalizer { Held = false, BeforePromote = () => throw new InvalidOperationException("a defect") };
        harness.Finalizer = finalizer;

        var exit = await AcceptShownAsync(harness, runId, gate);

        Assert.Equal(ExitCodes.AcceptedNotCompleted, exit);
        var told = harness.Out.ToString() + harness.Error;
        AssertSaysRecorded(told);
        Assert.Contains("An unexpected failure occurred while finalizing (InvalidOperationException: a defect).", told);
        Assert.Contains($"'aw status {runId}' shows where the run stands.", told);
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);
        await AssertAcceptedOnceAsync(harness, runId, gate);

        finalizer.BeforePromote = null;
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));
        await AssertRolledForwardAsync(harness, runId, clean);
        await AssertAcceptedOnceAsync(harness, runId, gate);
    }

    [Fact]
    public async Task The_controller_answers_an_unexpected_failure_after_the_ACCEPT_as_recorded_logs_its_type_and_keeps_retrying()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var finalizer = new HeldFinalizer { Held = false, BeforePromote = () => throw new InvalidOperationException("a defect") };
        harness.Finalizer = finalizer;
        var request = await AcceptRequestOfAsync(harness, runId, gate);
        await using var controller = await SupervisedController.StartAsync(harness, retry: Quickly);

        var reply = await controller.SendAsync(request);

        var accepted = Assert.IsType<WorkflowAcceptedResult>(reply.Result);
        Assert.Equal(nameof(InvalidOperationException), accepted.UnfinishedFinalization!.UnexpectedFailure);
        await UntilAsync(() => Task.FromResult(finalizer.Attempts.Count >= 3), "automatic attempts");
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);
        var log = ControllerLogOf(harness);
        Assert.Contains("unexpected failure: InvalidOperationException", log);
        Assert.Contains("failed unexpectedly (InvalidOperationException)", log);
        Assert.DoesNotContain("a defect", log);
        Assert.False(controller.Exit.IsCompleted);

        finalizer.BeforePromote = null;
        await UntilAsync(async () => (await LoadAsync(harness, runId)).WorkflowState == WorkflowState.Completed, "the automatic completion");
        await UntilAsync(() => Task.FromResult(PendingOf(harness) is null), "the cleanup");
        await AssertRolledForwardAsync(harness, runId, clean);
        await AssertAcceptedOnceAsync(harness, runId, gate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cancellation_after_the_ACCEPT_is_told_as_a_recorded_ACCEPT_that_is_not_completed(bool atTheNoteOfIt)
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var shown = await FingerprintAsync(harness, runId);
        using var cancel = new CancellationTokenSource();

        void Cancel()
        {
            cancel.Cancel();
            cancel.Token.ThrowIfCancellationRequested();
        }

        if (atTheNoteOfIt)
        {
            harness.PendingFinalizations = new FaultingPendingStore(harness.Services().PendingFinalizations, _ => false, afterWrite: record =>
            {
                if (record.Accepted)
                    Cancel();
            });
        }
        else
        {
            harness.Finalizer = new HeldFinalizer { Held = false, BeforePromote = Cancel };
        }

        harness.ResetOutput();

        var exit = await harness.RunAsync(cancel.Token, "accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown);

        Assert.Equal(ExitCodes.AcceptedNotCompleted, exit);
        var told = harness.Out.ToString() + harness.Error;
        AssertSaysRecorded(told);
        Assert.Contains("The finalization was cancelled before it finished.", told);
        Assert.DoesNotContain("cancelled.\r", harness.Error.ToString());
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);
        await AssertAcceptedOnceAsync(harness, runId, gate);

        harness.Finalizer = null;
        harness.PendingFinalizations = null;
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));
        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task A_report_that_cannot_be_written_after_the_ACCEPT_still_says_it_is_recorded()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = new HeldFinalizer();
        var shown = await FingerprintAsync(harness, runId);
        var error = new StringWriter();

        var exit = await new CliApp(harness.Services(new BreakingWriter(), error))
            .RunAsync(["accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown], CancellationToken.None);

        Assert.Equal(ExitCodes.AcceptedNotCompleted, exit);
        AssertSaysRecorded(error.ToString());
        Assert.Contains($"'aw status {runId}' shows where the run stands.", error.ToString());
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);
        await AssertAcceptedOnceAsync(harness, runId, gate);
    }

    [Fact]
    public async Task A_failure_while_removing_what_a_completed_finalization_leaves_does_not_change_that_it_completed()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = new HeldFinalizer { Held = false, BeforeDiscard = () => throw new InvalidOperationException("a defect") };

        Assert.Equal(ExitCodes.Success, await AcceptShownAsync(harness, runId, gate));

        Assert.Contains("COMPLETED", harness.Out.ToString());
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
        await AssertAcceptedOnceAsync(harness, runId, gate);
    }

    // ---- what is promised depends on who is there to keep it --------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_an_ACCEPT_a_running_controller_answered_says_that_nothing_is_asked(bool routed)
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = new HeldFinalizer();
        var shown = await FingerprintAsync(harness, runId);
        await using var controller = routed ? await SupervisedController.StartAsync(harness, retry: NotDuringThisTest) : null;
        harness.ResetOutput();
        string[] direct = routed ? [] : ["--direct"];

        var exit = await harness.RunAsync(["accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown, .. direct]);

        Assert.Equal(ExitCodes.AcceptedNotCompleted, exit);
        var told = harness.Out.ToString();
        Assert.Contains($"'aw continue {runId}' tries", told);

        if (routed)
        {
            Assert.Contains("Nothing is asked of you: the controller retries it by itself while it runs", told);
        }
        else
        {
            Assert.DoesNotContain("Nothing is asked of you", told);
            Assert.Contains("The finalization is pending. A running controller retries it automatically", told);
            Assert.Contains("the next controller start also recovers it.", told);
        }

        Assert.DoesNotContain("Nothing is asked of you", await StatusAsync(harness, runId));
    }

    // ---- recovery is automatic -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_running_controller_finishes_an_interrupted_acceptance_by_itself_once_what_held_it_is_gone()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var finalizer = new HeldFinalizer();
        harness.Finalizer = finalizer;
        var request = await AcceptRequestOfAsync(harness, runId, gate);
        var agents = harness.Factory.Runtime.StartRequests.Count;
        await using var controller = await SupervisedController.StartAsync(harness, retry: Quickly);
        Assert.True((await controller.SendAsync(request)).Ok);
        var accepted = await HistoryOfAsync(harness, runId);

        await UntilAsync(() => Task.FromResult(finalizer.Attempts.Count >= 6), "several failed automatic attempts");

        var log = ControllerLogOf(harness);
        Assert.Contains("did not finish; next in", log);
        Assert.DoesNotContain("GateRefusedException", log);

        // failing again and again records nothing
        Assert.Equal(accepted.Count, (await HistoryOfAsync(harness, runId)).Count);
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);

        finalizer.Held = false;

        // nothing is sent to the controller from here on
        await UntilAsync(async () => PendingOf(harness) is null && (await LoadAsync(harness, runId)).WorkflowState == WorkflowState.Completed, "the automatic completion");

        var history = await HistoryOfAsync(harness, runId);
        Assert.Equal(accepted.Count + 1, history.Count);
        Assert.Single(history.Select(e => e.Payload).OfType<GateDecided>(), d => d.Decision.GateId == gate);
        Assert.Equal(agents, harness.Factory.Runtime.StartRequests.Count);
        await AssertRolledForwardAsync(harness, runId, clean);

        // and nothing is promoted again afterwards
        var attempts = finalizer.Attempts.Count;
        await Task.Delay(300);
        Assert.Equal(attempts, finalizer.Attempts.Count);
    }

    [Fact]
    public async Task The_next_controller_also_recovers_an_acceptance_the_previous_one_left_interrupted()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var finalizer = new HeldFinalizer();
        harness.Finalizer = finalizer;
        var request = await AcceptRequestOfAsync(harness, runId, gate);

        await using (var first = await SupervisedController.StartAsync(harness, retry: NotDuringThisTest))
            Assert.True((await first.SendAsync(request)).Ok);

        finalizer.Held = false;

        await using var second = await SupervisedController.StartAsync(harness, retry: NotDuringThisTest);
        await second.ReadAsync(runId);

        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task A_controller_whose_automatic_recovery_fails_unexpectedly_stops_and_the_next_one_recovers()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var finalizer = new HeldFinalizer();
        harness.Finalizer = finalizer;
        var request = await AcceptRequestOfAsync(harness, runId, gate);
        var clock = new BreakingClock();
        IReadOnlyList<EventEnvelope> history;
        PendingFinalization pending;

        await using (var broken = await SupervisedController.StartAsync(harness, retry: Quickly with { Time = clock }))
        {
            Assert.True((await broken.SendAsync(request)).Ok);
            await UntilAsync(() => Task.FromResult(finalizer.Attempts.Count >= 2), "automatic attempts");
            history = await HistoryOfAsync(harness, runId);
            pending = PendingOf(harness)!;

            clock.Break();

            Assert.Equal(ControllerExit.MaintenanceFailed, await broken.Exit.WaitAsync(ControllerTestSupport.Patience));
            await Assert.ThrowsAnyAsync<Exception>(() => broken.SendAsync(new HealthRequest()));
        }

        var log = ControllerLogOf(harness);
        Assert.Contains("automatic recovery ended unexpectedly (InvalidOperationException)", log);
        Assert.DoesNotContain("private", log);
        Assert.Equal(history.Count, (await HistoryOfAsync(harness, runId)).Count);
        Assert.Equal(pending, PendingOf(harness));
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);

        finalizer.Held = false;
        await using var replacement = await SupervisedController.StartAsync(harness, retry: NotDuringThisTest);
        await replacement.ReadAsync(runId);

        await AssertRolledForwardAsync(harness, runId, clean);
        await AssertAcceptedOnceAsync(harness, runId, gate);
    }

    [Fact]
    public async Task Automatic_attempts_back_off_to_a_longest_delay_and_never_give_up()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var clock = new ManualTimeProvider();
        var finalizer = new HeldFinalizer { Time = clock };
        harness.Finalizer = finalizer;
        Assert.Equal(ExitCodes.AcceptedNotCompleted, await AcceptShownAsync(harness, runId, gate));
        var recovery = RecoveryOver(harness, new FinalizationRetryPolicy { Time = clock });

        var attempted = await PassSecondsAsync(recovery, clock, finalizer, 400);

        Assert.Equal([1, 3, 7, 15, 31, 61, 91, 121], attempted.Take(8));
        Assert.Equal(391, attempted[^1]);
        Assert.False(PendingOf(harness)!.IsBlocked);
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);

        finalizer.Held = false;
        await PassSecondsAsync(recovery, clock, finalizer, 30);

        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
        Assert.Null(PendingOf(harness));
    }

    [Fact]
    public async Task A_finalization_somebody_else_owns_right_now_is_left_to_them_and_costs_no_attempt()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var clock = new ManualTimeProvider();
        var finalizer = new HeldFinalizer { Time = clock };
        harness.Finalizer = finalizer;
        Assert.Equal(ExitCodes.AcceptedNotCompleted, await AcceptShownAsync(harness, runId, gate));
        var recovery = RecoveryOver(harness, new FinalizationRetryPolicy { Time = clock });

        using (harness.Services().PendingFinalizations.TryAcquireOwnership(harness.Workspace))
            Assert.Empty(await PassSecondsAsync(recovery, clock, finalizer, 10));

        Assert.Equal([0], await PassSecondsAsync(recovery, clock, finalizer, 0));
    }

    [Fact]
    public async Task An_automatic_attempt_that_finds_a_conflict_stops_retrying_and_overwrites_nothing()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var clock = new ManualTimeProvider();
        var finalizer = new HeldFinalizer { Time = clock };
        harness.Finalizer = finalizer;
        Assert.Equal(ExitCodes.AcceptedNotCompleted, await AcceptShownAsync(harness, runId, gate));
        var original = Read(harness, OtherSpecPath);
        EditSomeoneElses(harness);
        finalizer.Held = false;
        var stopped = Snapshot(harness);
        var recovery = RecoveryOver(harness, new FinalizationRetryPolicy { Time = clock });

        Assert.Equal([1], await PassSecondsAsync(recovery, clock, finalizer, 200));

        Assert.Equal(OtherSpecPath, PendingOf(harness)!.BlockedPath);
        Assert.Equal(stopped, Snapshot(harness));
        Assert.True((await StatusJsonAsync(harness, runId)).GetProperty("operational").GetProperty("finalizationRecovery").GetProperty("needsPerson").GetBoolean());
        var status = await StatusAsync(harness, runId);
        Assert.Contains("Automatic retries have stopped.", status);
        Assert.Contains($"Repair is required. After the repair, 'aw continue {runId}' or another recovery trigger resumes recovery.", status);
        Assert.Contains("Repair is required before recovery can resume", status);
        Assert.DoesNotContain("next time the workspace is used", status);
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);

        // repairing it is the person's, and so is saying that it is done
        harness.Write(OtherSpecPath, original);
        Assert.Empty(await PassSecondsAsync(recovery, clock, finalizer, 60));
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    [Fact]
    public async Task A_damaged_record_is_never_retried()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var clock = new ManualTimeProvider();
        var finalizer = new HeldFinalizer { Time = clock };
        harness.Finalizer = finalizer;
        Assert.Equal(ExitCodes.AcceptedNotCompleted, await AcceptShownAsync(harness, runId, gate));
        DamageRecord(harness);
        finalizer.Held = false;

        Assert.Empty(await PassSecondsAsync(RecoveryOver(harness, new FinalizationRetryPolicy { Time = clock }), clock, finalizer, 60));

        Assert.Equal("{ damaged", File.ReadAllText(RecordOf(harness)));
    }

    [WindowsFact]
    public async Task A_history_that_is_only_held_for_a_moment_asks_nothing_of_anyone()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var finalizer = new HeldFinalizer();
        harness.Finalizer = finalizer;
        Assert.Equal(ExitCodes.AcceptedNotCompleted, await AcceptShownAsync(harness, runId, gate));
        finalizer.Held = false;
        var store = new RunStore(harness.Home);

        using (new FileStream(store.DatabasePath(runId), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<Exception>(() => harness.Services().FinalizationFor(store).TryRecoverAsync(harness.Workspace, CancellationToken.None));

            Assert.False(PendingOf(harness)!.IsBlocked);
        }

        Assert.True(await harness.Services().FinalizationFor(store).TryRecoverAsync(harness.Workspace, CancellationToken.None));
        await AssertRolledForwardAsync(harness, runId, clean);
    }

    // ---- whose ACCEPT it is, and what is offered -------------------------------------------------------------------------------------

    [Fact]
    public async Task The_status_of_another_task_says_whose_ACCEPT_it_is_and_offers_nothing_that_would_be_refused()
    {
        using var harness = SeededHarness();
        var (accepted, waiting, question) = await QuestionBesideInterruptedAcceptanceAsync(harness);

        var interrupted = await StatusAsync(harness, waiting);

        Assert.Contains($"Another task's ACCEPT is recorded (run {accepted}), and its specification finalization is not finished yet.", interrupted);
        Assert.DoesNotContain("Your ACCEPT", interrupted);
        Assert.Contains($"aw answer {waiting}", interrupted);

        EditSomeoneElses(harness);
        harness.ResetOutput();
        Assert.NotEqual(0, await harness.RunAsync("continue", accepted.ToString()));
        var blocked = await StatusAsync(harness, waiting);

        Assert.Contains($"Another task's ACCEPT is recorded (run {accepted}), and its specification finalization is blocked.", blocked);
        Assert.DoesNotContain("Your ACCEPT", blocked);
        Assert.Contains("Actions: none while the project's specification recovery is blocked.", blocked);
        Assert.DoesNotContain($"aw answer {waiting}", blocked);
        Assert.DoesNotContain($"aw abort {waiting}", blocked);
        Assert.Contains(question.ToString(), blocked);

        Assert.Contains("ACCEPT: approved. Your ACCEPT is recorded and stands.", await StatusAsync(harness, accepted));
    }
}
