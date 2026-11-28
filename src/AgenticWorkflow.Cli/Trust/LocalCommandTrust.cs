using System.Text.Json;
using System.Text.Json.Serialization;
using AgenticWorkflow.Application;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.State;

namespace AgenticWorkflow.Cli.Trust;

/// <summary>
/// The approvals of this machine and user, under the state root: <c>projects/&lt;key&gt;/command-trust.json</c>, one file per workspace (<see cref="WorkspaceIdentity"/>)
/// listing the fingerprints a person approved. It is read strictly, and a file that cannot be used trusts nothing. A state root inside the workspace trusts nothing
/// either: what a project can carry is never an approval. It does not protect against other programs running as the same user, which can write these files.
/// </summary>
internal sealed class LocalCommandTrust(Func<string> stateRoot, IClock clock) : ICommandTrust
{
    private const int CurrentVersion = 1;
    internal const string RecordFileName = "command-trust.json";
    private const string LockFileName = "command-trust.lock";

    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LockRetry = TimeSpan.FromMilliseconds(50);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public CommandTrustStatus StatusOf(string workspace, CommandPolicy policy)
    {
        if (policy.IsEmpty)
            return new CommandTrustStatus(CommandTrustState.NotRequired);

        try
        {
            var approved = Read(RecordPath(workspace), workspace);

            if (approved.Any(a => string.Equals(a.Fingerprint, policy.Fingerprint, StringComparison.Ordinal)))
                return new CommandTrustStatus(CommandTrustState.Trusted);

            return new CommandTrustStatus(approved.Count == 0 ? CommandTrustState.Untrusted : CommandTrustState.Changed);
        }
        catch (Exception e) when (e is ConfigurationException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new CommandTrustStatus(CommandTrustState.Untrusted, e.Message);
        }
    }

    public void Approve(string workspace, CommandPolicy policy)
        => Change(workspace, approved => approved.Any(a => a.Fingerprint == policy.Fingerprint)
            ? approved
            : [.. approved, new Approval(policy.Fingerprint, clock.UtcNow)]);

    public int Revoke(string workspace)
    {
        var revoked = 0;

        Change(workspace, approved =>
        {
            revoked = approved.Count;

            return [];
        });

        return revoked;
    }

    /// <summary>Rewrites the workspace's approvals, one writer at a time and in one step. A record that cannot be used holds no approval and is replaced.</summary>
    private void Change(string workspace, Func<IReadOnlyList<Approval>, IReadOnlyList<Approval>> change)
    {
        try
        {
            var path = RecordPath(workspace);
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);

            using var writer = Acquire(Path.Combine(directory, LockFileName));

            IReadOnlyList<Approval> approved;

            try
            {
                approved = Read(path, workspace);
            }
            catch (InvalidDataException)
            {
                approved = [];
            }

            var changed = change(approved);

            if (changed.Count == 0)
            {
                File.Delete(path);

                return;
            }

            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Record(CurrentVersion, WorkspaceIdentity.Of(workspace), changed), Json));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ConfigurationException($"The command trust record could not be written ({e.Message}); nothing was changed.");
        }
    }

    private static IReadOnlyList<Approval> Read(string path, string workspace)
    {
        if (!File.Exists(path))
            return [];

        Record? record;

        try
        {
            record = JsonSerializer.Deserialize<Record>(File.ReadAllBytes(path), Json);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"The command trust record '{path}' is damaged, so nothing in it is trusted.", e);
        }

        if (record is not { Version: CurrentVersion } || record.Workspace != WorkspaceIdentity.Of(workspace) || record.Approved.Any(a => a is null))
            throw new InvalidDataException($"The command trust record '{path}' is not one this build reads for this project, so nothing in it is trusted.");

        return record.Approved;
    }

    /// <summary>Where the workspace's record is. Refuses a state root inside the workspace, however either path is written.</summary>
    private string RecordPath(string workspace)
    {
        var root = stateRoot();

        if (RunStore.IsInside(WorkspaceIdentity.Resolve(root), WorkspaceIdentity.Resolve(workspace)))
            throw new ConfigurationException($"The state root '{root}' is inside the project, where nothing can be trusted; set {CliEnvironment.HomeVariable} to a folder outside it.");

        return Path.Combine(root, "projects", WorkspaceIdentity.KeyOf(workspace), RecordFileName);
    }

    private static FileStream Acquire(string path)
    {
        var deadline = DateTime.UtcNow + LockWait;

        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(LockRetry);
            }
        }
    }

    private sealed record Record(int Version, string Workspace, IReadOnlyList<Approval> Approved);

    private sealed record Approval(string Fingerprint, DateTimeOffset ApprovedAt);
}
