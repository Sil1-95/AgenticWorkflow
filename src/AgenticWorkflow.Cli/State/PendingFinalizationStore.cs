using System.Text.Json;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// The record, under the state root (never in the repository), that a specification finalization of a project began and is not finished:
/// <c>projects/&lt;key&gt;/pending-finalization.json</c>, with <c>finalization.lock</c> held by whoever owns the finalization right now. It is also what makes the project's
/// current specification files not authoritative (<see cref="ISpecificationAuthority"/>) until recovery has finished.
/// </summary>
internal sealed class PendingFinalizationStore(Func<string> stateRoot) : IPendingFinalizationStore, ISpecificationAuthority
{
    private const int CurrentVersion = 1;
    private const string RecordFileName = "pending-finalization.json";
    private const string LockFileName = "finalization.lock";
    private const string ProjectsDirectoryName = "projects";
    private const string TemporarySuffix = ".tmp";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The store of the state root the environment names, resolved only when it is first needed.</summary>
    public static PendingFinalizationStore For(Func<string, string?> getEnvironmentVariable, string localApplicationData)
        => new(() => RunStore.ResolveRoot(getEnvironmentVariable, localApplicationData));

    public PendingFinalization? Find(string workspacePath)
    {
        var path = RecordPath(workspacePath);

        return File.Exists(path) ? Read(path) : null;
    }

    public IReadOnlyList<PendingFinalization> List()
    {
        var projects = Path.Combine(stateRoot(), ProjectsDirectoryName);

        if (!Directory.Exists(projects))
            return [];

        var records = new List<PendingFinalization>();

        foreach (var path in Directory.EnumerateDirectories(projects).Select(project => Path.Combine(project, RecordFileName)).Where(File.Exists))
        {
            try
            {
                records.Add(Read(path));
            }
            catch (FinalizationConflictException)
            {
            }
        }

        return records;
    }

    private static PendingFinalization Read(string path)
    {
        try
        {
            var stored = JsonSerializer.Deserialize<StoredRecord>(File.ReadAllText(path), Json);

            return stored is { Version: CurrentVersion, Record: { } record } && IsUsable(record)
                ? record
                : throw Unusable(path, "is not understood");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw Unusable(path, $"cannot be read ({e.GetType().Name})");
        }
    }

    private static bool IsUsable(PendingFinalization record)
        => Guid.TryParse(record.RunId, out _) && Guid.TryParse(record.GateId, out _)
           && !string.IsNullOrWhiteSpace(record.Workspace) && !string.IsNullOrWhiteSpace(record.Fingerprint) && !string.IsNullOrWhiteSpace(record.JournalDirectory);

    private static FinalizationConflictException Unusable(string path, string problem)
        => new($"The record of an interrupted specification finalization ('{path}') {problem}, so it was left as it is: nothing is discarded or completed from a damaged record. "
               + $"Restore or repair that record. {SpecificationFinalization.UnrestorableGuidance}");

    public IDisposable? TryAcquireOwnership(string workspacePath)
    {
        try
        {
            Directory.CreateDirectory(ProjectDirectory(workspacePath));

            return new FileStream(LockPath(workspacePath), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(PendingFinalization record)
    {
        var path = RecordPath(record.Workspace);
        var temporary = path + TemporarySuffix;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, new StoredRecord(CurrentVersion, record), Json);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }

    public void Clear(string workspacePath)
    {
        var path = RecordPath(workspacePath);

        if (!File.Exists(path))
            return;

        // The leftover of a write a crash interrupted goes first, so the record outlives it.
        File.Delete(path + TemporarySuffix);
        File.Delete(path);
    }

    /// <summary>Throws while the project has a record: the files may be half-promoted. Whatever the record's state, nothing here repairs anything.</summary>
    public void RequireAvailable(string workspacePath)
    {
        PendingFinalization? record;

        try
        {
            record = Find(workspacePath);
        }
        catch (FinalizationConflictException e)
        {
            throw new SpecificationAuthorityUnavailableException("unknown", $"Specification finalization was interrupted. Current specification files are not authoritative yet. {e.Message}");
        }

        if (record is not null)
            throw new SpecificationAuthorityUnavailableException(record.RunId, SpecificationAuthorityUnavailableException.Describe(record.RunId, record.BlockedPath, record.BlockedReason));
    }

    private string LockPath(string workspace) => Path.Combine(ProjectDirectory(workspace), LockFileName);

    private string RecordPath(string workspace) => Path.Combine(ProjectDirectory(workspace), RecordFileName);

    private string ProjectDirectory(string workspace) => Path.Combine(stateRoot(), ProjectsDirectoryName, WorkspaceIdentity.KeyOf(workspace));

    private sealed record StoredRecord(int Version, PendingFinalization? Record);
}
