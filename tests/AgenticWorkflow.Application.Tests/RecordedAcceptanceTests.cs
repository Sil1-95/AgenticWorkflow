using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Specifications;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// The boundary of a finalizing ACCEPT: once it is appended to the run's history nothing afterwards may report it as refused or unrecorded, and where it cannot be told
/// whether it was appended, nothing says it was not and nothing prepared is thrown away.
/// </summary>
public sealed class RecordedAcceptanceTests
{
    private const string Workspace = DirectHarness.WorkspacePath;

    /// <summary>The real in-memory history, made to fail around the ACCEPT or the COMPLETED the way a store or a process can.</summary>
    private sealed class FaultingHistory(ITaskEventStore inner) : ITaskEventStore
    {
        private int _appends;

        /// <summary>Runs after the append with this number (from 1) was stored.</summary>
        public (int Append, Action Fault)? AfterAppend { get; set; }

        /// <summary>Thrown by every append, which then stores nothing.</summary>
        public Exception? RefuseAppends { get; set; }

        public bool Unreadable { get; set; }

        public Task<IReadOnlyList<EventEnvelope>> LoadAsync(TaskId taskId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Unreadable ? throw new IOException("The history is held.") : inner.LoadAsync(taskId, cancellationToken);
        }

        public async Task<long> AppendAsync(TaskId taskId, long expectedVersion, IReadOnlyList<EventEnvelope> events, CancellationToken cancellationToken = default)
        {
            if (RefuseAppends is { } refusal)
                throw refusal;

            var version = await inner.AppendAsync(taskId, expectedVersion, events, cancellationToken);

            if (AfterAppend is { } after && ++_appends == after.Append)
                after.Fault();

            return version;
        }
    }

    private sealed class NewIds : IIdSource
    {
        public Guid Next() => Guid.NewGuid();
    }

    private sealed class Finalizer : ISpecificationFinalizer
    {
        public Exception? FailPromotion { get; set; }

        public int Discards { get; private set; }

        public Task<bool> ArchiveExistsAsync(string workspacePath, SpecificationChange change, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> HasJournalAsync(string journalDirectory, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task PrepareAsync(string workspacePath, string journalDirectory, FinalizationPlan plan, string taskId, string gateId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task PromoteAsync(PendingFinalization record, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return FailPromotion is { } failure ? throw failure : Task.CompletedTask;
        }

        public Task DiscardAsync(string journalDirectory, CancellationToken cancellationToken = default)
        {
            Discards++;

            return Task.CompletedTask;
        }
    }

    private sealed class Records : IPendingFinalizationStore
    {
        public PendingFinalization? Record { get; private set; }

        public PendingFinalization? Find(string workspacePath) => Record;

        public IReadOnlyList<PendingFinalization> List() => Record is null ? [] : [Record];

        public IDisposable? TryAcquireOwnership(string workspacePath) => new MemoryStream();

        public void Write(PendingFinalization record) => Record = record;

        public void Clear(string workspacePath) => Record = null;
    }

    private sealed record Setup(DirectHarness Harness, FaultingHistory History, WorkflowTaskService Tasks, Finalizer Finalizer, Records Records, SpecificationFinalization Finalization, GateId Gate)
    {
        public Task<AcceptedFinalization> AcceptAsync(CancellationToken cancellationToken = default)
        {
            var plan = new FinalizationPlan(new SpecificationChange("openspec", "change"), null, null, [], [], []);

            return Finalization.AcceptAsync(Tasks, Harness.Snapshot.Task.Id, Gate, plan, Workspace, cancellationToken);
        }

        public async Task<WorkflowTask> ReloadAsync() => await Harness.ReloadAsync();

        public int Acceptances()
            => Harness.Store.History(Harness.Snapshot.Task.Id).Select(e => e.Payload).OfType<GateDecided>().Count(d => d.Decision.GateId == Gate);
    }

    private static async Task<Setup> AtAcceptAsync()
    {
        var harness = await DirectHarness.CreateAsync();
        harness.Snapshot = (await harness.Service.RecordImplementationRevisionAsync(harness.Snapshot, new ImplementationFingerprint("fp"))).Snapshot;
        harness.Snapshot = (await harness.Service.RecordLightweightVerificationAsync(
            harness.Snapshot,
            [new VerificationCheckResult(DirectHarness.TestsCheck, VerificationOutcome.Passed, "ok", 0)])).Snapshot;
        harness.Snapshot = (await harness.Service.OpenAcceptGateAsync(harness.Snapshot)).Snapshot;

        var history = new FaultingHistory(harness.Store);
        var tasks = new WorkflowTaskService(history, new NewIds(), new SteppingClock(Fixture.T0.AddDays(1)));
        var finalizer = new Finalizer();
        var records = new Records();
        var finalization = new SpecificationFinalization(finalizer, records, _ => "journal", (_, _) => Task.FromResult(tasks));

        return new Setup(harness, history, tasks, finalizer, records, finalization, harness.Snapshot.Task.PendingGate!.Id);
    }

    private static async Task AssertAcceptedNotCompletedAsync(Setup setup)
    {
        var task = await setup.ReloadAsync();

        Assert.Equal(WorkflowState.Running, task.WorkflowState);
        Assert.Equal(setup.Gate, task.AcceptedPendingCompletion!.Id);
        Assert.Equal(1, setup.Acceptances());
        Assert.NotNull(setup.Records.Record);
        Assert.Equal(0, setup.Finalizer.Discards);
    }

    [Fact]
    public async Task An_unexpected_failure_while_promoting_is_returned_as_a_recorded_ACCEPT_that_names_it()
    {
        var setup = await AtAcceptAsync();
        setup.Finalizer.FailPromotion = new InvalidOperationException("a defect");

        var result = await setup.AcceptAsync();

        Assert.False(result.Unfinished!.NeedsPerson);
        Assert.Equal(nameof(InvalidOperationException), result.Unfinished.UnexpectedFailure);
        Assert.Contains("An unexpected failure occurred while finalizing", result.Unfinished.Detail);
        await AssertAcceptedNotCompletedAsync(setup);

        setup.Finalizer.FailPromotion = null;
        await setup.Finalization.RecoverAsync(Workspace, CancellationToken.None);

        Assert.Equal(WorkflowState.Completed, (await setup.ReloadAsync()).WorkflowState);
        Assert.Equal(1, setup.Acceptances());
    }

    [Fact]
    public async Task A_cancellation_that_arrives_as_the_ACCEPT_is_appended_still_reports_it_as_recorded()
    {
        var setup = await AtAcceptAsync();
        using var cancel = new CancellationTokenSource();
        setup.History.AfterAppend = (1, () =>
        {
            cancel.Cancel();
            cancel.Token.ThrowIfCancellationRequested();
        });

        var result = await setup.AcceptAsync(cancel.Token);

        Assert.Equal("The finalization was cancelled before it finished.", result.Unfinished!.Detail);
        Assert.Null(result.Unfinished.UnexpectedFailure);
        await AssertAcceptedNotCompletedAsync(setup);
    }

    [Fact]
    public async Task A_failure_after_the_COMPLETED_was_appended_reports_the_task_as_completed()
    {
        var setup = await AtAcceptAsync();
        setup.History.AfterAppend = (2, () => throw new InvalidOperationException("after the append"));

        var result = await setup.AcceptAsync();

        Assert.Null(result.Unfinished);
        Assert.Equal(WorkflowState.Completed, result.Change.Task.WorkflowState);
        Assert.Equal(1, setup.Acceptances());
        Assert.Null(setup.Records.Record);
    }

    [Fact]
    public async Task When_nobody_can_tell_whether_the_ACCEPT_was_appended_nothing_says_it_was_not_and_nothing_prepared_is_discarded()
    {
        var setup = await AtAcceptAsync();
        setup.History.AfterAppend = (1, () =>
        {
            setup.History.Unreadable = true;

            throw new IOException("The connection broke.");
        });

        var failure = await Assert.ThrowsAsync<AcceptanceUnconfirmedException>(() => setup.AcceptAsync());

        Assert.Contains("could not be confirmed", failure.Message);
        Assert.DoesNotContain("Nothing was recorded", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(setup.Records.Record);
        Assert.Equal(0, setup.Finalizer.Discards);

        setup.History.Unreadable = false;
        await setup.Finalization.RecoverAsync(Workspace, CancellationToken.None);

        Assert.Equal(WorkflowState.Completed, (await setup.ReloadAsync()).WorkflowState);
        Assert.Equal(1, setup.Acceptances());
    }

    [Fact]
    public async Task An_ACCEPT_that_is_known_not_to_have_been_appended_is_still_refused_and_forgotten()
    {
        var setup = await AtAcceptAsync();
        setup.History.RefuseAppends = new IOException("The disk is full.");

        var refused = await Assert.ThrowsAsync<GateRefusedException>(() => setup.AcceptAsync());

        Assert.Contains("Nothing was recorded", refused.Message);
        Assert.Equal(0, setup.Acceptances());
        Assert.Null(setup.Records.Record);
        Assert.Equal(1, setup.Finalizer.Discards);
    }
}
