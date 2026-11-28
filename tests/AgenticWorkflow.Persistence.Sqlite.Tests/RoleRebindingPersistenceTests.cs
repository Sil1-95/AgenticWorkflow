using static AgenticWorkflow.Persistence.Sqlite.Tests.Fixture;

namespace AgenticWorkflow.Persistence.Sqlite.Tests;

/// <summary>
/// A replaced binding (<c>role_rebound</c>) and a started role (<c>role_materialized</c>) are events of their own: stored beside the original binding, replayed
/// exactly, and refused as corruption when malformed. A delegation alone also shows that the Worker took part.
/// </summary>
public sealed class RoleRebindingPersistenceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private async Task SeedAsync(TaskStream stream) => await PersistAsync(await _db.OpenStoreAsync(), stream);

    private void Damage(string sql)
        => Assert.True(_db.Execute(sql) > 0, "The damaging statement must change something, or the test proves nothing.");

    [Fact]
    public async Task The_original_binding_its_replacement_and_the_instances_replay_exactly_in_a_fresh_store()
    {
        var stream = RichCompletedTask();
        await SeedAsync(stream);

        var replayed = await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne);

        Assert.Equal(stream.State, replayed.State);
        Assert.Equal(stream.State.RoleInstances.AsEnumerable(), replayed.State.RoleInstances.AsEnumerable());
        var reviewer = new RoleId("reviewer");
        Assert.Equal("p-reviewer", replayed.State.GetBinding(reviewer).Profile.Id.Value);
        Assert.Equal(
            ["role_bound:p-unavailable", "role_rebound:p-reviewer"],
            replayed.Events.Select(e => e.Payload switch
            {
                RoleBound b when b.Binding.Role.Id == reviewer => $"{b.Kind}:{b.Binding.Profile.Id}",
                RoleRebound r when r.Binding.Role.Id == reviewer => $"{r.Kind}:{r.Binding.Profile.Id}",
                _ => null,
            }).OfType<string>());
        Assert.Contains("\"previous_profile\":\"p-unavailable\"", _db.Scalar<string>("SELECT payload_json FROM task_events WHERE event_kind = 'role_rebound'"));
        Assert.Contains("\"origin\":\"human\"", _db.Scalar<string>("SELECT payload_json FROM task_events WHERE event_kind = 'role_rebound'"));
    }

    [Theory]
    [InlineData("""UPDATE task_events SET payload_json = replace(payload_json, '"origin":"human"', '"origin":"agent"') WHERE event_kind = 'role_rebound'""")]
    [InlineData("""UPDATE task_events SET payload_json = json_remove(payload_json, '$.origin') WHERE event_kind = 'role_rebound'""")]
    [InlineData("""UPDATE task_events SET payload_json = json_remove(payload_json, '$.previous_profile') WHERE event_kind = 'role_rebound'""")]
    [InlineData("""UPDATE task_events SET payload_json = json_remove(payload_json, '$.binding.execution') WHERE event_kind = 'role_rebound'""")]
    [InlineData("""UPDATE task_events SET payload_json = json_set(payload_json, '$.session', ' ') WHERE event_kind = 'role_materialized'""")]
    [InlineData("""UPDATE task_events SET payload_json = json_set(payload_json, '$.reason', 'x') WHERE event_kind = 'role_materialized'""")]
    [InlineData("""UPDATE task_events SET payload_schema_version = 2 WHERE event_kind = 'role_materialized'""")]
    public async Task A_malformed_replacement_or_instance_is_corruption_not_a_default(string damage)
    {
        await SeedAsync(RichCompletedTask());
        Damage(damage);

        var store = await _db.OpenStoreAsync();

        await Assert.ThrowsAsync<EventStoreCorruptionException>(() => store.LoadAsync(TaskOne));
    }

    [Fact]
    public async Task A_delegation_shows_the_Worker_took_part_without_a_recorded_instance()
    {
        var stream = NewTask(strategy: ExecutionStrategy.Adaptive);
        stream.BindRole(Role("primary", "repository_tools"), Profile("p-primary", null, "repository_tools"), At(1), Launch);
        stream.BindRole(Role("worker", "repository_tools"), Profile("p-worker", null, "repository_tools"), At(1), Launch);
        stream.BindRole(Role("reviewer", "repository_tools"), Profile("p-reviewer", null, "repository_tools"), At(1), Launch);
        stream.DelegateExecution("Do it.", DelegationReasonCategory.Specialization, "It has the tooling.", 1, "primary-session", At(2));
        await SeedAsync(stream);

        var replayed = (await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne)).State;

        Assert.Empty(replayed.RoleInstances);
        Assert.True(replayed.HasMaterialized(new RoleId("primary")));
        Assert.True(replayed.HasMaterialized(new RoleId("worker")));
        Assert.False(replayed.HasMaterialized(new RoleId("reviewer")));
    }
}
