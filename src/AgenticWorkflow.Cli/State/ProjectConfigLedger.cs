using System.Text.Json;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Execution.Local;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// The record, under the state root (never in the repository), of the configuration changes <c>aw project update</c> made: <c>projects/&lt;key&gt;/config-change.json</c>.
/// It is what lets a task that is under way tell a change a person saved from work an agent did.
/// </summary>
internal sealed class ProjectConfigLedger(Func<string> stateRoot) : IAuthorizedFileChanges
{
    private const int CurrentVersion = 1;
    private const string RecordFileName = "config-change.json";
    private const string LockFileName = "config.lock";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The ledger of the state root the environment names, resolved only when it is first needed.</summary>
    public static ProjectConfigLedger For(Func<string, string?> getEnvironmentVariable, string localApplicationData)
        => new(() => RunStore.ResolveRoot(getEnvironmentVariable, localApplicationData));

    /// <summary>Held by the one writer of a project's configuration.</summary>
    public string LockPath(string workspace) => Path.Combine(ProjectDirectory(workspace), LockFileName);

    public AuthorizedFileChange? Find(string workspacePath)
    {
        try
        {
            var path = RecordPath(workspacePath);

            if (!File.Exists(path))
                return null;

            var record = JsonSerializer.Deserialize<StoredChange>(File.ReadAllText(path), Json);

            return record is { Version: CurrentVersion, Change: { RelativePath: not null, BaseIdentity: not null, AcceptedDigests: not null } change }
                ? change
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ConfigurationException)
        {
            return null;
        }
    }

    public void Record(string workspace, AuthorizedFileChange change)
    {
        var path = RecordPath(workspace);
        var temporary = path + ".tmp";

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(temporary, JsonSerializer.Serialize(new StoredChange(CurrentVersion, Path.GetFullPath(workspace), change), Json));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Puts the record back to <paramref name="previous"/>, after a change that was not made.</summary>
    public void Restore(string workspace, AuthorizedFileChange? previous)
    {
        if (previous is null)
            File.Delete(RecordPath(workspace));
        else
            Record(workspace, previous);
    }

    private string RecordPath(string workspace) => Path.Combine(ProjectDirectory(workspace), RecordFileName);

    private string ProjectDirectory(string workspace) => Path.Combine(stateRoot(), "projects", WorkspaceIdentity.KeyOf(workspace));

    private sealed record StoredChange(int Version, string Workspace, AuthorizedFileChange? Change);
}
