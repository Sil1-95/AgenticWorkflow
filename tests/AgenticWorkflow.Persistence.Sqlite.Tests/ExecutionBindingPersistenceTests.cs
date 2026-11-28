using static AgenticWorkflow.Persistence.Sqlite.Tests.Fixture;

namespace AgenticWorkflow.Persistence.Sqlite.Tests;

/// <summary>
/// The execution configuration a role binding records (harness, model, reasoning, fingerprint): stored with the binding event and replayed exactly. A stored binding
/// without it is refused; nothing supplies it.
/// </summary>
public sealed class ExecutionBindingPersistenceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private static string BindingPayload(TempDatabase db, long sequence)
        => db.Scalar<string>("SELECT payload_json FROM task_events WHERE event_kind = 'role_bound' AND sequence = $s", ("$s", sequence));

    [Fact]
    public async Task A_recorded_execution_configuration_is_stored_with_the_binding_and_replays_exactly()
    {
        var stream = NewTask();
        var execution = new ExecutionConfiguration("claude-code", "opus", "high", "abc123");
        stream.BindRole(Role("primary", "code_edit"), Profile("claude-main", null, "code_edit"), At(1), execution);
        var store = await _db.OpenStoreAsync();
        await PersistAsync(store, stream);

        var state = (await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne)).State;

        var binding = state.RoleBindings[new RoleId("primary")];
        Assert.Equal(execution, binding.Execution);
        Assert.Equal(new ProfileId("claude-main"), binding.Profile.Id);
        var json = BindingPayload(_db, 2);
        Assert.Contains("\"harness\":\"claude-code\"", json);
        Assert.Contains("\"model\":\"opus\"", json);
        Assert.Contains("\"reasoning\":\"high\"", json);
        Assert.Contains("\"fingerprint\":\"abc123\"", json);
    }

    [Fact]
    public async Task A_profile_that_chooses_no_model_or_reasoning_records_them_as_absent_not_as_a_default()
    {
        var stream = NewTask();
        stream.BindRole(Role("primary", "code_edit"), Profile("claude-default", null, "code_edit"), At(1), new ExecutionConfiguration("claude-code", null, null, "fp"));
        await PersistAsync(await _db.OpenStoreAsync(), stream);

        var execution = (await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne)).State.RoleBindings[new RoleId("primary")].Execution;

        Assert.Null(execution.Model);
        Assert.Null(execution.Reasoning);
        var json = BindingPayload(_db, 2);
        Assert.DoesNotContain("\"model\"", json);
        Assert.DoesNotContain("\"reasoning\"", json);
    }

    [Theory]
    [InlineData("$.binding.execution")]
    [InlineData("$.binding.execution.harness")]
    [InlineData("$.binding.execution.fingerprint")]
    public async Task A_stored_binding_without_its_launch_settings_is_corruption(string member)
    {
        var stream = NewTask();
        stream.BindRole(Role("primary", "code_edit"), Profile("claude-default", null, "code_edit"), At(1), Launch);
        var store = await _db.OpenStoreAsync();
        await PersistAsync(store, stream);

        Assert.Equal(
            1,
            _db.Execute("UPDATE task_events SET payload_json = json_remove(payload_json, $member) WHERE event_kind = 'role_bound'", ("$member", member)));

        var error = await Assert.ThrowsAsync<EventStoreCorruptionException>(() => store.LoadAsync(TaskOne));

        Assert.Equal(2, error.Sequence);
    }

    [Fact]
    public async Task Two_roles_bound_to_different_configurations_each_keep_their_own()
    {
        var stream = NewTask();
        stream.BindRole(Role("primary", "code_edit"), Profile("claude-main", null, "code_edit"), At(1), new ExecutionConfiguration("claude-code", "opus", "high", "a"));
        stream.BindRole(Role("reviewer", "repository_tools"), Profile("claude-review", null, "repository_tools"), At(2), new ExecutionConfiguration("claude-code", "sonnet", "low", "b"));
        await PersistAsync(await _db.OpenStoreAsync(), stream);

        var bindings = (await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne)).State.RoleBindings;

        Assert.Equal("opus", bindings[new RoleId("primary")].Execution.Model);
        Assert.Equal("sonnet", bindings[new RoleId("reviewer")].Execution.Model);
    }
}
