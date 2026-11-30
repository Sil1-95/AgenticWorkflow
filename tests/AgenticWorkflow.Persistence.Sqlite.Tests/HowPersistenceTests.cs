using AgenticWorkflow.Core.Specifications;
using AgenticWorkflow.Core.Tests;
using static AgenticWorkflow.Persistence.Sqlite.Tests.Fixture;

namespace AgenticWorkflow.Persistence.Sqlite.Tests;

/// <summary>
/// The HOW gate's events are stored as versioned payloads with stable names, hold design files by identity and never their text, replay to exactly the state that
/// produced them in a fresh store instance (the durability that lets another process approve later), and a damaged, forged or earlier-format history fails loudly.
/// </summary>
public sealed class HowPersistenceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private static HowProposal Proposal(TaskStream stream, string choice = HowTestData.DefaultChoice, int turn = 2) => HowTestData.OfferOn(stream, choice, turn);

    /// <summary>A task that requires both stages and whose WHAT is approved: events 1 TaskCreated, 2 GateOpened (what), 3 GateDecided, 4 SemanticRevisionCreated.</summary>
    private static TaskStream Designing()
    {
        var stream = TaskStream.Create(TaskOne, "Add retry to the importer", CompletionBoundary.LocalCommit, T0, new GuidIdSource(), AcceptanceRequirement.NotRequired, whatRequired: true, howRequired: true, strategy: ExecutionStrategy.PrimaryOnly);
        HowTestData.ApproveWhat(stream, At(1));
        return stream;
    }

    private static TaskStream HowOnly()
        => TaskStream.Create(TaskOne, "Add retry to the importer", CompletionBoundary.LocalCommit, T0, new GuidIdSource(), AcceptanceRequirement.NotRequired, howRequired: true, strategy: ExecutionStrategy.PrimaryOnly);

    /// <summary><see cref="Designing"/> followed by event 5, the GateOpened (how).</summary>
    private static TaskStream Proposing()
    {
        var stream = Designing();
        stream.OpenHowGate(new GateId(Guid.NewGuid()), Proposal(stream), At(1));
        return stream;
    }

    private async Task<SqliteEventStore> SeedAsync(TaskStream stream)
    {
        var store = await _db.OpenStoreAsync();
        await PersistAsync(store, stream);
        return store;
    }

    private void Damage(string sql)
        => Assert.True(_db.Execute(sql, []) > 0, "The damaging statement must change something, or the test proves nothing.");

    private static Task AppendForgedAsync(SqliteEventStore store, TaskStream stream, DomainEvent forged, int minutes)
        => store.AppendAsync(TaskOne, stream.Events.Count, [new EventEnvelope(new EventId(Guid.NewGuid()), TaskOne, stream.Events.Count + 1, At(minutes), forged)]);

    [Fact]
    public async Task The_proposal_is_stored_with_stable_kinds_versions_and_names_and_without_any_design_text()
    {
        var stream = Proposing();
        var proposal = stream.State.PendingGate!.How!;
        stream.ApproveHow(stream.State.PendingGate!.Id, At(2));
        await SeedAsync(stream);

        var created = _db.Scalar<string>("SELECT payload_json FROM task_events WHERE sequence = 1");
        Assert.Contains("\"how_required\":true", created);
        Assert.Contains("\"what_required\":true", created);
        Assert.Equal(8, _db.Scalar<long>("SELECT payload_schema_version FROM task_events WHERE sequence = 1"));

        var opened = _db.Scalar<string>("SELECT payload_json FROM task_events WHERE sequence = 5");
        Assert.Equal("gate_opened", _db.Scalar<string>("SELECT event_kind FROM task_events WHERE sequence = 5"));
        Assert.Equal(3, _db.Scalar<long>("SELECT payload_schema_version FROM task_events WHERE sequence = 5"));
        Assert.Contains("\"type\":\"how\"", opened);
        Assert.Contains($"\"identity\":\"{proposal.Artifacts.Identity}\"", opened);
        var what = proposal.Artifacts.Basis.What!;
        Assert.Contains($"\"intent_revision_id\":\"{proposal.Artifacts.Basis.Intent}\"", opened);
        Assert.Contains($"\"what_basis\":{{\"gate_id\":\"{what.Gate}\",\"semantic_revision_id\":\"{what.Revision}\",\"set_identity\":\"{what.Set}\"}}", opened);
        Assert.Contains("\"role\":\"change_how\"", opened);
        Assert.Contains($"\"path\":\"{HowTestData.DesignPath}\"", opened);
        Assert.Contains($"\"choice\":\"{HowTestData.DefaultChoice}\"", opened);
        Assert.Contains("\"turn\":2", opened);
        Assert.Contains("\"implementation_revision_id\":null", opened);
        Assert.Contains("\"verification_run_id\":null", opened);
        Assert.DoesNotContain("\"strategy\"", opened);

        Assert.Contains("\"action\":\"approve\"", _db.Scalar<string>("SELECT payload_json FROM task_events WHERE sequence = 6"));
        Assert.Contains("human_how_approval", _db.Scalar<string>("SELECT payload_json FROM task_events WHERE sequence = 7"));
    }

    [Fact]
    public async Task A_design_made_without_a_WHAT_is_stored_with_its_intent_and_a_null_basis_and_replays_exactly()
    {
        var stream = HowOnly();
        var gate = stream.OpenHowGate(new GateId(Guid.NewGuid()), Proposal(stream), At(1));
        stream.ApproveHow(gate.Id, At(2));
        await SeedAsync(stream);

        var opened = _db.Scalar<string>("SELECT payload_json FROM task_events WHERE sequence = 2");
        Assert.Contains($"\"intent_revision_id\":\"{gate.How!.Artifacts.Basis.Intent}\"", opened);
        Assert.Contains("\"what_basis\":null", opened);

        var replayed = (await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne)).State;

        Assert.Equal(stream.State, replayed);
        Assert.False(replayed.HasWhatStage);
        Assert.Null(replayed.ApprovedHow!.Artifacts.Basis.What);
        Assert.True(replayed.MayImplement);
    }

    [Theory]
    [InlineData(false)]   // a design that names a WHAT on a task that has none
    [InlineData(true)]    // a design that names no WHAT on a task whose WHAT is approved
    public async Task A_forged_design_whose_basis_is_not_the_one_in_force_fails_replay(bool whatApproved)
    {
        var stream = whatApproved ? Designing() : HowOnly();
        var store = await SeedAsync(stream);
        var current = stream.State.CurrentSemanticRevisionId;
        var basis = new HowBasis(current, whatApproved ? null : HowTestData.Unapproved().What);
        var forged = new Gate(new GateId(Guid.NewGuid()), TaskOne, GateType.How, current, null, null, At(1), how: HowTestData.Offer(basis));

        await AppendForgedAsync(store, stream, new GateOpened(forged), 1);

        await Assert.ThrowsAnyAsync<DomainException>(() => LoadAndReplayAsync(store, TaskOne));
    }

    [Theory]
    [InlineData(1, 7)]   // an earlier task_created
    [InlineData(1, 9)]   // a later one
    [InlineData(5, 2)]   // the version of every other gate
    [InlineData(5, 4)]   // a later one
    public async Task A_payload_version_this_build_does_not_write_is_refused(int sequence, int version)
    {
        var store = await SeedAsync(Proposing());
        Damage($"UPDATE task_events SET payload_schema_version = {version} WHERE sequence = {sequence}");

        await Assert.ThrowsAnyAsync<EventStoreException>(() => store.LoadAsync(TaskOne));
    }

    [Theory]
    [InlineData("json_set(payload_json, '$.gate.how.identity', 'how-sha256:0000000000000000000000000000000000000000000000000000000000000000')")]
    [InlineData("json_set(payload_json, '$.gate.how.what_basis.set_identity', 'what-sha256:0000000000000000000000000000000000000000000000000000000000000000')")]
    [InlineData("json_set(payload_json, '$.gate.how.what_basis', json('null'))")]
    [InlineData("json_remove(payload_json, '$.gate.how.what_basis')")]
    [InlineData("json_set(payload_json, '$.gate.how.intent_revision_id', '11111111-1111-1111-1111-111111111111')")]
    [InlineData("json_remove(payload_json, '$.gate.how.intent_revision_id')")]
    [InlineData("json_set(payload_json, '$.gate.how.strategy', 'an inline design')")]
    [InlineData("json_set(payload_json, '$.gate.how.artifacts[0].role', 'current_what')")]
    public async Task A_how_payload_that_does_not_hold_together_is_corruption(string damaged)
    {
        var store = await SeedAsync(Proposing());
        Damage($"UPDATE task_events SET payload_json = {damaged} WHERE sequence = 5");

        await Assert.ThrowsAsync<EventStoreCorruptionException>(() => store.LoadAsync(TaskOne));
    }

    [Fact]
    public async Task Both_requirements_round_trip_independently()
    {
        foreach (var (what, how) in new[] { (false, true), (true, false), (true, true) })
        {
            using var db = new TempDatabase();
            var store = await db.OpenStoreAsync();
            await PersistAsync(store, TaskStream.Create(TaskOne, "t", CompletionBoundary.LocalCommit, T0, new GuidIdSource(), AcceptanceRequirement.NotRequired, what, how, strategy: ExecutionStrategy.PrimaryOnly));

            var state = (await LoadAndReplayAsync(await db.OpenStoreAsync(), TaskOne)).State;

            Assert.Equal(what, state.WhatRequired);
            Assert.Equal(how, state.HowRequired);
        }
    }

    [Fact]
    public async Task An_open_proposal_replays_in_a_fresh_store_exactly_so_another_process_can_approve_it()
    {
        var original = Proposing();
        await SeedAsync(original);

        var replayed = (await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne)).State;

        Assert.Equal(original.State, replayed);
        Assert.Equal(WorkflowState.AwaitingHuman, replayed.WorkflowState);
        Assert.True(replayed.HowRequired);
        Assert.Equal(GateType.How, replayed.PendingGate!.Type);
        Assert.Equal(original.State.PendingGate!.How!.ContentHash, replayed.PendingGate.How!.ContentHash);
        Assert.False(replayed.MayImplement);
    }

    [Fact]
    public async Task An_approved_and_a_changed_proposal_round_trip_with_their_feedback_in_order()
    {
        var stream = Proposing();
        stream.RequestChanges(stream.State.PendingGate!.Id, "Prefer inline.", At(2));
        var second = stream.OpenHowGate(new GateId(Guid.NewGuid()), Proposal(stream, "Inline?", turn: 3), At(3));
        stream.ApproveHow(second.Id, At(4));
        await SeedAsync(stream);

        var replayed = (await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne)).State;

        Assert.Equal(stream.State, replayed);
        Assert.Equal(
            [SemanticChangeKind.Initial, SemanticChangeKind.HumanWhatApproval, SemanticChangeKind.HumanHowChanges, SemanticChangeKind.HumanHowApproval],
            replayed.SemanticRevisions.Select(r => r.Kind).ToArray());
        Assert.Equal("Prefer inline.", replayed.DecisionFor(replayed.Gates[1].Id)!.Feedback);
        Assert.True(replayed.HowApproved);
        Assert.True(replayed.MayImplement);
    }

    [Fact]
    public async Task A_combined_WHAT_then_HOW_history_round_trips_in_order()
    {
        var stream = TaskStream.Create(TaskOne, "t", CompletionBoundary.LocalCommit, T0, new GuidIdSource(), AcceptanceRequirement.NotRequired, whatRequired: true, howRequired: true, strategy: ExecutionStrategy.PrimaryOnly);
        var what = stream.OpenWhatGate(new GateId(Guid.NewGuid()), WhatTestData.Offer(), At(1));
        stream.ApproveWhat(what.Id, At(2));
        var how = stream.OpenHowGate(new GateId(Guid.NewGuid()), Proposal(stream), At(3));
        stream.ApproveHow(how.Id, At(4));
        await SeedAsync(stream);

        var replayed = (await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne)).State;

        Assert.Equal(stream.State, replayed);
        Assert.Equal([GateType.What, GateType.How], replayed.Gates.Select(g => g.Type).ToArray());
        Assert.True(replayed.MayImplement);
    }

    [Fact]
    public async Task A_how_gate_row_without_its_proposal_is_corruption()
    {
        var store = await SeedAsync(Proposing());
        Damage("UPDATE task_events SET payload_json = json_remove(payload_json, '$.gate.how') WHERE sequence = 5");

        await Assert.ThrowsAsync<EventStoreCorruptionException>(() => store.LoadAsync(TaskOne));
    }

    [Fact]
    public async Task A_forged_approval_of_a_proposal_that_was_never_made_fails_replay_and_never_becomes_state()
    {
        var stream = Proposing();
        var store = await SeedAsync(stream);

        await AppendForgedAsync(store, stream, new GateDecided(new GateDecision(new GateId(Guid.NewGuid()), GateAction.Approve, null, At(2))), 2);

        await Assert.ThrowsAnyAsync<DomainException>(() => LoadAndReplayAsync(store, TaskOne));
    }

    [Fact]
    public async Task A_second_approval_of_the_same_proposal_fails_replay()
    {
        var stream = Proposing();
        stream.ApproveHow(stream.State.PendingGate!.Id, At(2));
        var store = await SeedAsync(stream);

        await AppendForgedAsync(store, stream, new GateDecided(new GateDecision(stream.State.Gates[^1].Id, GateAction.Approve, null, At(3))), 3);

        await Assert.ThrowsAnyAsync<DomainException>(() => LoadAndReplayAsync(store, TaskOne));
    }

    [Fact]
    public async Task A_HOW_gate_opened_while_a_required_WHAT_is_unapproved_fails_replay()
    {
        var stream = TaskStream.Create(TaskOne, "t", CompletionBoundary.LocalCommit, T0, new GuidIdSource(), AcceptanceRequirement.NotRequired, whatRequired: true, howRequired: true, strategy: ExecutionStrategy.PrimaryOnly);
        var store = await SeedAsync(stream);
        var forged = new Gate(new GateId(Guid.NewGuid()), TaskOne, GateType.How, stream.State.CurrentSemanticRevisionId, null, null, At(1), how: Proposal(stream));

        await AppendForgedAsync(store, stream, new GateOpened(forged), 1);

        await Assert.ThrowsAnyAsync<DomainException>(() => LoadAndReplayAsync(store, TaskOne));
    }
}
