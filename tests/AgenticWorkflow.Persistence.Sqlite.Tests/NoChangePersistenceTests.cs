using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Verification;
using static AgenticWorkflow.Persistence.Sqlite.Tests.Fixture;

namespace AgenticWorkflow.Persistence.Sqlite.Tests;

/// <summary>
/// An explicit no-change conclusion is stored as one additive event (<c>no_change_reported</c> v1) that carries the disposition together with the implementation
/// revision naming the unchanged state. It replays to exactly the live state, currentness included; a damaged or forged record fails loudly instead of letting an
/// unchanged project count as a result.
/// </summary>
public sealed class NoChangePersistenceTests : IDisposable
{
    private const string PrimarySession = "primary-1";

    private readonly TempDatabase _db = new();

    public void Dispose() => _db.Dispose();

    /// <summary>The Primary concludes no change; the state is verified and the task completes.</summary>
    private static TaskStream Concluded()
    {
        var stream = TaskStream.Create(TaskOne, "Add retry to the importer", CompletionBoundary.WorkingTree, T0, new GuidIdSource(), AcceptanceRequirement.NotRequired, strategy: ExecutionStrategy.PrimaryOnly);
        stream.BindRole(Role("primary", "code_edit"), Profile("p-impl", null, "code_edit"), At(1), Launch);
        stream.RecordRoleMaterialization(new RoleInstance(new RoleId("primary"), new ProfileId("p-impl"), PrimarySession), At(2));
        stream.ReportNoChange(NoChangeCategory.NoProjectChangeRequired, "An analysis changes nothing.", "Read Importer.cs.", 1, PrimarySession, new ImplementationFingerprint("tree:1"), At(3));
        stream.RecordVerification(stream.State.CurrentImplementationRevisionId!.Value, [new VerificationCheckResult(new VerificationCheckId("t"), VerificationOutcome.Passed, "ok", 0)], At(4));
        stream.CompleteVerified(At(5));
        return stream;
    }

    private async Task<SqliteEventStore> SeedAsync()
    {
        var store = await _db.OpenStoreAsync();
        await PersistAsync(store, Concluded());
        return store;
    }

    private void Damage(string expression)
        => Assert.True(_db.Execute($"UPDATE task_events SET payload_json = {expression} WHERE event_kind = 'no_change_reported'", []) > 0, "The damaging statement must change something, or the test proves nothing.");

    [Fact]
    public async Task The_conclusion_is_one_additive_event_with_a_stable_kind_version_and_vocabulary()
    {
        await SeedAsync();

        Assert.Equal(1L, _db.Scalar<long>("SELECT COUNT(*) FROM task_events WHERE event_kind = 'no_change_reported' AND payload_schema_version = 2"));
        Assert.Equal(0L, _db.Scalar<long>("SELECT COUNT(*) FROM task_events WHERE event_kind = 'implementation_revision_recorded'"));
        var json = _db.Scalar<string>("SELECT payload_json FROM task_events WHERE event_kind = 'no_change_reported'");

        foreach (var member in new[] { "no_project_change_required", "rationale", "evidence", "primary_session", "implementation_revision_id", "semantic_revision_id" })
            Assert.Contains(member, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fresh_store_replays_the_conclusion_and_its_currentness()
    {
        var original = Concluded();
        await SeedAsync();

        var replayed = (await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne)).State;

        Assert.Equal(WorkflowState.Completed, replayed.WorkflowState);
        var disposition = Assert.Single(replayed.NoChanges);
        Assert.Same(disposition, replayed.CurrentNoChange);
        Assert.False(replayed.HasMaterialImplementation);
        Assert.Equal(original.State.NoChanges[0].Evidence, disposition.Evidence);
        Assert.Equal(PrimarySession, disposition.PrimarySession);
    }

    [Theory]
    [InlineData("json_set(payload_json, '$.disposition.category', 'looks_fine')")]
    [InlineData("json_set(payload_json, '$.disposition.evidence', '   ')")]
    [InlineData("json_remove(payload_json, '$.disposition.rationale')")]
    [InlineData("json_remove(payload_json, '$.disposition')")]
    [InlineData("json_set(payload_json, '$.disposition.turn', 0)")]
    public async Task A_damaged_record_is_corruption(string damage)
    {
        var store = await SeedAsync();
        Damage(damage);

        await Assert.ThrowsAsync<EventStoreCorruptionException>(() => store.LoadAsync(TaskOne));
    }

    [Theory]
    [InlineData("json_set(payload_json, '$.disposition.primary_session', 'someone-else')")]
    [InlineData("json_set(payload_json, '$.disposition.primary_profile', 'p-other')")]
    [InlineData("json_set(payload_json, '$.disposition.implementation_revision_id', '0a0a0a0a-0a0a-0a0a-0a0a-0a0a0a0a0a0a')")]
    [InlineData("json_set(payload_json, '$.disposition.semantic_revision_id', '0a0a0a0a-0a0a-0a0a-0a0a-0a0a0a0a0a0a')")]
    public async Task A_forged_authority_or_binding_fails_replay(string damage)
    {
        var store = await SeedAsync();
        Damage(damage);

        await Assert.ThrowsAnyAsync<DomainException>(() => LoadAndReplayAsync(store, TaskOne));
    }

    [Fact]
    public async Task A_conclusion_moved_before_the_Primarys_conversation_existed_fails_replay()
    {
        var events = Concluded().Events.ToList();
        var materialized = events.FindIndex(e => e.Payload is RoleMaterialized);
        events.RemoveAt(materialized);
        var reordered = events.Select((e, i) => new EventEnvelope(e.Id, e.TaskId, i + 1, e.Timestamp, e.Payload)).ToList();
        var store = await _db.OpenStoreAsync();
        await store.AppendAsync(TaskOne, 0, reordered);

        await Assert.ThrowsAnyAsync<DomainException>(() => LoadAndReplayAsync(store, TaskOne));
    }
}
