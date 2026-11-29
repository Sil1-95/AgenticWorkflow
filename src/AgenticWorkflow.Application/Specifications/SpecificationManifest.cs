using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>What a specification artifact is for. The first two are current truth; the others belong to the active change.</summary>
public enum SpecificationArtifactRole
{
    /// <summary>What a capability must do now.</summary>
    CurrentWhat,

    /// <summary>How a capability is designed now.</summary>
    CurrentHow,

    /// <summary>Why the change is proposed and what it covers.</summary>
    ChangeProposal,

    /// <summary>The change's difference to what a capability must do; it is complete only together with the current truth it changes.</summary>
    ChangeWhat,

    /// <summary>How the change is to be designed.</summary>
    ChangeHow,

    /// <summary>The change's work list. Operational: it is kept up to date while the work is done and is never what a person approves.</summary>
    ChangeTasks,

    /// <summary>The change's metadata, such as the schema it follows. It can change how the change is read and archived, so it counts for what is said.</summary>
    ChangeMetadata,
}

/// <summary>One specification artifact by identity: where it is, what it is for, which change it belongs to and what it holds. Never the text itself.</summary>
/// <param name="Path">Relative to the workspace and '/'-separated.</param>
/// <param name="Role">What the artifact is for.</param>
/// <param name="Change">The active change the artifact belongs to, or null for current truth.</param>
/// <param name="Content">The identities of what the file holds.</param>
public sealed record SpecificationArtifact(string Path, SpecificationArtifactRole Role, string? Change, SpecificationContent Content)
{
    public bool IsCurrentTruth => Change is null;

    public bool IsOperational => Role == SpecificationArtifactRole.ChangeTasks;
}

/// <summary>
/// The exact identity of a specification set as it is on disk: it changes with any byte of any artifact and with any artifact appearing, going or being renamed.
/// It is what tells whether something was written. A line-ending conversion changes it, so it is no basis for an approval.
/// </summary>
public sealed record SpecificationWorkspaceFingerprint(string Value)
{
    public override string ToString() => Value;
}

/// <summary>
/// The identity of what a specification set says: its text with line endings normalized, without operational artifacts. It is what an approval can rest on. It stays
/// the same through writes that say nothing new, so it never tells whether something was written.
/// </summary>
public sealed record SpecificationSemanticFingerprint(string Value)
{
    public override string ToString() => Value;
}

/// <summary>
/// A set of specification artifacts and its two identities. Each is a SHA-256 over the layout's root and active change and, per artifact in path order, its path,
/// role and content digest, so that the same content at another path, in another role or under another change is another set. The order artifacts are given in does
/// not matter. Which file a name means is decided as the file system compares names (without regard to case on Windows); only the exact identity also tells apart
/// the case an artifact's path is written in.
/// </summary>
public sealed class SpecificationManifest
{
    private readonly Dictionary<string, SpecificationArtifact> _byPath;

    /// <param name="layout">Decides what each path is; a path that is no artifact of it is refused.</param>
    /// <param name="files">Each artifact's workspace-relative path and content.</param>
    public SpecificationManifest(SpecificationLayout layout, IEnumerable<(string Path, SpecificationContent Content)> files)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(files);

        _byPath = new Dictionary<string, SpecificationArtifact>(SpecificationLayout.PathComparer);

        foreach (var (path, content) in files)
        {
            if (!_byPath.TryAdd(path, Artifact(layout, path, content)))
                throw new ArgumentException($"'{path}' is listed more than once.", nameof(files));
        }

        Layout = layout;
        Artifacts = [.. _byPath.Values.OrderBy(a => SpecificationPaths.Identity(a.Path), StringComparer.Ordinal)];

        WorkspaceFingerprint = new SpecificationWorkspaceFingerprint(
            "specification-workspace-sha256:" + Hash(
                "agenticworkflow/specification-workspace/v1",
                layout,
                Artifacts.Select(a => (a.Path, a.Role, a.Content.BytesDigest))));

        SemanticFingerprint = new SpecificationSemanticFingerprint(
            "specification-semantic-sha256:" + Hash(
                "agenticworkflow/specification-semantic/v1",
                layout,
                Artifacts.Where(a => !a.IsOperational).Select(a => (SpecificationPaths.Identity(a.Path), a.Role, a.Content.NormalizedTextDigest))));
    }

    public SpecificationLayout Layout { get; }

    /// <summary>In path order.</summary>
    public IReadOnlyList<SpecificationArtifact> Artifacts { get; }

    /// <summary>Everything listed, byte for byte: for workspace currentness and detecting writes.</summary>
    public SpecificationWorkspaceFingerprint WorkspaceFingerprint { get; }

    /// <summary>What a person could approve: normalized text, and operational artifacts take no part, so ticking off a task changes nothing here.</summary>
    public SpecificationSemanticFingerprint SemanticFingerprint { get; }

    public SpecificationArtifact? Find(string path) => _byPath.GetValueOrDefault(path);

    private static SpecificationArtifact Artifact(SpecificationLayout layout, string path, SpecificationContent content)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (layout.Classify(path) is not { } role)
            throw new ArgumentException($"'{path}' is not a specification artifact under '{layout.Root}'.", nameof(path));

        var current = role is SpecificationArtifactRole.CurrentWhat or SpecificationArtifactRole.CurrentHow;

        return new SpecificationArtifact(path, role, current ? null : layout.ActiveChange, content);
    }

    private static string Hash(string format, SpecificationLayout layout, IEnumerable<(string Path, SpecificationArtifactRole Role, string Digest)> artifacts)
    {
        var canonical = new StringBuilder(format).Append('\n');
        canonical.Append("root\0").Append(SpecificationPaths.Identity(layout.Root)).Append('\n');
        canonical.Append("change\0").Append(SpecificationPaths.Identity(layout.ActiveChange ?? string.Empty)).Append('\n');

        foreach (var (path, role, digest) in artifacts)
            canonical.Append(path).Append('\0').Append(Token(role)).Append('\0').Append(digest).Append('\n');

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }


    /// <summary>The role's name inside a digest, fixed independently of what the code calls it.</summary>
    private static string Token(SpecificationArtifactRole role) => role switch
    {
        SpecificationArtifactRole.CurrentWhat => "current_what",
        SpecificationArtifactRole.CurrentHow => "current_how",
        SpecificationArtifactRole.ChangeProposal => "change_proposal",
        SpecificationArtifactRole.ChangeWhat => "change_what",
        SpecificationArtifactRole.ChangeHow => "change_how",
        SpecificationArtifactRole.ChangeTasks => "change_tasks",
        SpecificationArtifactRole.ChangeMetadata => "change_metadata",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown specification artifact role."),
    };
}
