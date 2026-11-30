using AgenticWorkflow.Core.Tests;
using static AgenticWorkflow.Persistence.Sqlite.Tests.Fixture;

namespace AgenticWorkflow.Persistence.Sqlite.Tests;

/// <summary>
/// A <c>gate_opened</c> row is written at the version of the gate it holds: 3 for a HOW, whose design is identified by files, and 2 for every other gate, so a
/// reader of version 2 gets as far as the first HOW. Each gate is read only at its own version.
/// </summary>
public sealed class GateVersionPersistenceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public void Dispose() => _db.Dispose();

    /// <summary>One task that opens a CLARIFY, a WHAT, a HOW and an ACCEPT gate, in that order, and is accepted.</summary>
    private static TaskStream EveryGate()
    {
        var stream = TaskStream.Create(TaskOne, "Add retry to the importer", CompletionBoundary.LocalCommit, T0, new GuidIdSource(), AcceptanceRequirement.HumanRequired, whatRequired: true, howRequired: true, strategy: ExecutionStrategy.PrimaryOnly);

        var question = stream.OpenClarifyGate(new GateId(Guid.NewGuid()), new ClarificationRequest("Which importer?", "There are two.", 1), At(1));
        stream.AnswerClarification(question.Id, "The first.", At(2));
        HowTestData.ApproveWhat(stream, At(3));
        var design = stream.OpenHowGate(new GateId(Guid.NewGuid()), HowTestData.OfferOn(stream), At(4));
        stream.ApproveHow(design.Id, At(5));
        stream.RecordImplementationRevision(new ImplementationFingerprint("tree:1"), At(6));
        stream.RecordVerification(
            stream.State.CurrentImplementationRevisionId!.Value,
            [new VerificationCheckResult(new VerificationCheckId("tests"), VerificationOutcome.Passed, "ok", 0)],
            At(7));
        var result = stream.OpenAcceptGate(At(8));
        stream.AcceptGate(result.Id, At(9));

        return stream;
    }

    private async Task<SqliteEventStore> SeedAsync(TaskStream stream)
    {
        var store = await _db.OpenStoreAsync();
        await PersistAsync(store, stream);
        return store;
    }

    private void Damage(string set, string gateType)
        => Assert.Equal(1, _db.Execute($"UPDATE task_events SET {set} WHERE event_kind = 'gate_opened' AND json_extract(payload_json, '$.gate.type') = '{gateType}'", []));

    [Fact]
    public async Task Each_gate_is_written_at_the_version_of_what_it_holds_and_both_versions_replay()
    {
        var stream = EveryGate();
        await SeedAsync(stream);

        var stored = _db.Scalar<string>(
            "SELECT group_concat(json_extract(payload_json, '$.gate.type') || ':' || payload_schema_version, ' ' ORDER BY sequence) FROM task_events WHERE event_kind = 'gate_opened'");
        var replayed = (await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne)).State;

        Assert.Equal("clarify:2 what:2 how:3 accept:2", stored);
        Assert.Equal(stream.State, replayed);
        Assert.Equal(WorkflowState.Completed, replayed.WorkflowState);
    }

    [Theory]
    [InlineData("clarify", 3)]
    [InlineData("what", 3)]
    [InlineData("accept", 3)]
    [InlineData("how", 2)]
    public async Task A_gate_stored_at_the_other_version_is_refused(string gateType, int version)
    {
        var store = await SeedAsync(EveryGate());
        Damage($"payload_schema_version = {version}", gateType);

        var error = await Assert.ThrowsAsync<EventStoreCorruptionException>(() => store.LoadAsync(TaskOne));

        Assert.Contains($"not {version}", error.Message);
    }

    [Theory]
    [InlineData("clarify", 1)]
    [InlineData("how", 4)]
    public async Task A_gate_stored_at_a_version_no_gate_has_is_refused_as_unsupported(string gateType, int version)
    {
        var store = await SeedAsync(EveryGate());
        Damage($"payload_schema_version = {version}", gateType);

        var error = await Assert.ThrowsAsync<EventStoreCorruptionException>(() => store.LoadAsync(TaskOne));

        Assert.Contains($"Unsupported payload schema version {version}", error.Message);
        Assert.Contains("reads version 2 or 3", error.Message);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task The_inline_design_of_the_earlier_format_is_refused_at_either_version(int version)
    {
        const string Inline = """{"strategy":"Wrap it.","components":"Importer.","data_and_control_flow":null,"compatibility":null,"risks_and_tradeoffs":"Latency.","verification_approach":null,"rationale":"A choice.","turn":1}""";

        var store = await SeedAsync(EveryGate());
        Damage($"payload_schema_version = {version}, payload_json = json_set(payload_json, '$.gate.how', json('{Inline}'))", "how");

        var error = await Assert.ThrowsAsync<EventStoreCorruptionException>(() => store.LoadAsync(TaskOne));

        Assert.Contains("strategy", error.Message);
    }
}
