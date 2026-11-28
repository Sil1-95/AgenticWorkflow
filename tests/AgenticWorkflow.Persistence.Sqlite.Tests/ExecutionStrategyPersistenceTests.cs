using static AgenticWorkflow.Persistence.Sqlite.Tests.Fixture;

namespace AgenticWorkflow.Persistence.Sqlite.Tests;

/// <summary>
/// The execution strategy is stored in the task's first event (<c>task_created</c>), and delegations and handbacks are events of their own.
/// </summary>
public sealed class ExecutionStrategyPersistenceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private async Task SeedAsync(TaskStream stream) => await PersistAsync(await _db.OpenStoreAsync(), stream);

    private void Damage(string sql)
        => Assert.True(_db.Execute(sql) > 0, "The damaging statement must change something, or the test proves nothing.");

    private string CreatedPayload() => _db.Scalar<string>("SELECT payload_json FROM task_events WHERE sequence = 1");

    [Theory]
    [InlineData(ExecutionStrategy.Adaptive, "adaptive")]
    [InlineData(ExecutionStrategy.PrimaryOnly, "primary_only")]
    [InlineData(ExecutionStrategy.DelegateExecution, "delegate_execution")]
    public async Task A_strategy_is_stored_in_the_first_event_with_a_stable_name_and_replays_in_a_fresh_store(ExecutionStrategy strategy, string name)
    {
        var stream = NewTask(strategy: strategy);
        await SeedAsync(stream);

        Assert.Contains($"\"execution_strategy\":\"{name}\"", CreatedPayload());

        var replayed = await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne);

        Assert.Equal(strategy, replayed.State.ExecutionStrategy);
        Assert.Equal(stream.State, replayed.State);
    }

    [Fact]
    public async Task An_unknown_strategy_is_corruption_not_a_default()
    {
        await SeedAsync(NewTask(strategy: ExecutionStrategy.Adaptive));
        Damage("""UPDATE task_events SET payload_json = replace(payload_json, '"execution_strategy":"adaptive"', '"execution_strategy":"swarm"') WHERE sequence = 1""");

        var store = await _db.OpenStoreAsync();

        await Assert.ThrowsAsync<EventStoreCorruptionException>(() => store.LoadAsync(TaskOne));
    }

    [Fact]
    public async Task Delegations_and_handbacks_replay_exactly_and_say_whose_turn_the_work_is()
    {
        var stream = RichCompletedTask();
        await SeedAsync(stream);

        var replayed = await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne);

        Assert.Equal(stream.State.Delegations.AsEnumerable(), replayed.State.Delegations.AsEnumerable());
        Assert.Equal(2, replayed.State.Delegations.Length);
        var first = replayed.State.Delegations[0];
        Assert.Equal((DelegationOrigin.Adaptive, DelegationReasonCategory.ContextIsolation, "session-é"), (first.Origin, first.Category, first.PrimarySession));
        Assert.Equal("worker-session-é", first.Handback!.WorkerSession);
        Assert.Null(replayed.State.Delegations[1].Handback);
        Assert.Contains(replayed.Events, e => e.Kind == "execution_returned");
    }
}
