using System.Text.Json.Nodes;
using static AgenticWorkflow.Persistence.Sqlite.Tests.Fixture;

namespace AgenticWorkflow.Persistence.Sqlite.Tests;

/// <summary>
/// A task's first event (<c>task_created</c>) has one payload shape at one version: it always states the acceptance requirement, each stage the human required and
/// the execution strategy, so replay never depends on configuration, metadata or a default. Any other version, and any missing member, is refused.
/// </summary>
public sealed class TaskCreationPersistenceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private async Task SeedAsync(TaskStream stream) => await PersistAsync(await _db.OpenStoreAsync(), stream);

    private string CreatedPayload() => _db.Scalar<string>("SELECT payload_json FROM task_events WHERE sequence = 1");

    private void Damage(string sql, params (string Name, object Value)[] parameters)
        => Assert.True(_db.Execute(sql, parameters) > 0, "The damaging statement must change something, or the test proves nothing.");

    private async Task<EventStoreCorruptionException> LoadFailureAsync()
    {
        var store = await _db.OpenStoreAsync();

        return await Assert.ThrowsAsync<EventStoreCorruptionException>(() => store.LoadAsync(TaskOne));
    }

    /// <summary>Both acceptance requirements, every set of required stages (one bit each: WHAT, HOW, REVIEW, PROVE) and every strategy.</summary>
    public static TheoryData<AcceptanceRequirement, int, ExecutionStrategy> EveryCombination()
    {
        var combinations = new TheoryData<AcceptanceRequirement, int, ExecutionStrategy>();

        foreach (var acceptance in Enum.GetValues<AcceptanceRequirement>())
        {
            foreach (var strategy in Enum.GetValues<ExecutionStrategy>())
            {
                for (var stages = 0; stages < 16; stages++)
                    combinations.Add(acceptance, stages, strategy);
            }
        }

        return combinations;
    }

    [Theory]
    [MemberData(nameof(EveryCombination))]
    public async Task Every_combination_is_written_at_the_one_version_and_round_trips_exactly(AcceptanceRequirement acceptance, int stages, ExecutionStrategy strategy)
    {
        var (what, how, review, prove) = ((stages & 1) != 0, (stages & 2) != 0, (stages & 4) != 0, (stages & 8) != 0);
        var stream = TaskStream.Create(TaskOne, "Add retry", CompletionBoundary.LocalCommit, T0, new GuidIdSource(), acceptance, what, how, review, prove, strategy);
        await SeedAsync(stream);

        Assert.Equal(8, _db.Scalar<long>("SELECT payload_schema_version FROM task_events WHERE sequence = 1"));
        Assert.Equal(
            ["intent", "completion_boundary", "initial_semantic_revision", "acceptance", "what_required", "how_required", "review_required", "prove_required", "execution_strategy"],
            JsonNode.Parse(CreatedPayload())!.AsObject().Select(member => member.Key));

        var replayed = await LoadAndReplayAsync(await _db.OpenStoreAsync(), TaskOne);
        var written = (TaskCreated)stream.Events[0].Payload;
        var read = (TaskCreated)replayed.Events[0].Payload;

        Assert.Equivalent(written, read, strict: true);
        Assert.Equal((acceptance, what, how, review, prove, strategy), (read.Acceptance, read.WhatRequired, read.HowRequired, read.ReviewRequired, read.ProveRequired, read.ExecutionStrategy));
        Assert.Equal(stream.State, replayed.State);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(9)]
    public async Task Any_other_version_is_unsupported_and_is_never_read_with_assumed_semantics(int version)
    {
        await SeedAsync(NewTask());
        Damage("UPDATE task_events SET payload_schema_version = $v WHERE sequence = 1", ("$v", version));

        var error = await LoadFailureAsync();

        Assert.Contains($"version {version} for event kind 'task_created' (this build reads version 8)", error.Message);
        Assert.Equal(1, error.Sequence);
    }

    [Theory]
    [InlineData("intent")]
    [InlineData("completion_boundary")]
    [InlineData("initial_semantic_revision")]
    [InlineData("acceptance")]
    [InlineData("what_required")]
    [InlineData("how_required")]
    [InlineData("review_required")]
    [InlineData("prove_required")]
    [InlineData("execution_strategy")]
    public async Task A_missing_member_is_corruption_not_a_default(string member)
    {
        await SeedAsync(NewTask());
        var payload = JsonNode.Parse(CreatedPayload())!.AsObject();
        Assert.True(payload.Remove(member));
        Damage("UPDATE task_events SET payload_json = $json WHERE sequence = 1", ("$json", payload.ToJsonString()));

        await LoadFailureAsync();
    }
}
