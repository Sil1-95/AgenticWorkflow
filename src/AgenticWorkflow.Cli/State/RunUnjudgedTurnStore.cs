using System.Text.Json;
using System.Text.Json.Serialization;
using AgenticWorkflow.Application;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// The unjudged turn as persisted: the workspace before it, path by path, and what of the specification was then approved and so the controller's. Like a
/// continuation baseline it holds file paths, digests and the names of a specification layout only.
/// </summary>
internal sealed record UnjudgedTurnRecord(
    [property: JsonPropertyName("turnVersion")] int TurnVersion,
    [property: JsonPropertyName("runId")] string RunId,
    [property: JsonPropertyName("approved"), JsonConverter(typeof(JsonStringEnumConverter<ApprovedSpecification>))] ApprovedSpecification? Approved,
    [property: JsonPropertyName("baseIdentity")] string BaseIdentity,
    [property: JsonPropertyName("fingerprint")] string Fingerprint,
    [property: JsonPropertyName("pathDigests")] Dictionary<string, string> PathDigests,
    [property: JsonPropertyName("specification")] SpecificationBaselineRecord Specification,
    [property: JsonPropertyName("recordedAt")] DateTimeOffset RecordedAt)
{
    public const int CurrentVersion = 2;
}

/// <summary>
/// <c>runs/&lt;run-id&gt;/unjudged-turn.json</c>: present from before a turn of a task with specification files in force is sent until the controller judged what
/// it changed. It is written atomically beside the run's other files. A file that cannot be trusted is never ignored: it says a turn is unjudged, and not what it
/// may be compared with.
/// </summary>
internal sealed class RunUnjudgedTurnStore(RunStore store, IClock clock) : IUnjudgedTurnStore
{
    public const string FileName = "unjudged-turn.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public string PathOf(TaskId run) => Path.Combine(store.RunDirectory(run), FileName);

    public async Task SaveAsync(TaskId task, UnjudgedTurn turn, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(turn);

        var record = new UnjudgedTurnRecord(
            UnjudgedTurnRecord.CurrentVersion,
            task.ToString(),
            turn.Approved,
            turn.Before.BaseIdentity,
            turn.Before.Fingerprint.Value,
            new Dictionary<string, string>(turn.Before.PathDigests, StringComparer.Ordinal),
            SpecificationBaselineRecord.From(turn.Before.Specification!),
            clock.UtcNow);

        var path = PathOf(task);
        var temporary = path + ".tmp";

        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(record, Json), cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    public async Task<UnjudgedTurn?> FindAsync(TaskId task, CancellationToken cancellationToken = default)
    {
        var path = PathOf(task);

        if (!File.Exists(path))
            return null;

        try
        {
            var record = JsonSerializer.Deserialize<UnjudgedTurnRecord>(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), Json)
                         ?? throw Untrusted("is empty");

            if (record.TurnVersion != UnjudgedTurnRecord.CurrentVersion)
                throw Untrusted("has an unsupported version");

            if (!string.Equals(record.RunId, task.ToString(), StringComparison.OrdinalIgnoreCase))
                throw Untrusted($"belongs to run {record.RunId}, not to run {task}");

            var (before, problem) = ContinuationBaselineStore.Restore(record.BaseIdentity, record.Fingerprint, record.PathDigests, record.Specification);

            if (before is null)
                throw Untrusted(problem!);

            // Never read as "nothing was approved": that would narrow what was the controller's.
            return record.Approved is { } approved && approved.IsKnown()
                ? new UnjudgedTurn(before, approved)
                : throw Untrusted("does not say what was approved");
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
        {
            throw new InvalidDataException($"'{FileName}' is unreadable ({e.GetType().Name})", e);
        }
    }

    public Task ClearAsync(TaskId task, CancellationToken cancellationToken = default)
    {
        File.Delete(PathOf(task));

        return Task.CompletedTask;
    }

    private static InvalidDataException Untrusted(string problem) => new($"'{FileName}' {problem}");
}
