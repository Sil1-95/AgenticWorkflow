namespace AgenticWorkflow.Core.Specifications;

/// <summary>What a file is in a HOW set. Only designs take part: requirements are bound through the approved WHAT, and work lists never take part.</summary>
public enum HowArtifactRole
{
    /// <summary>Current design truth the change is designed against. It is read, never written, by the work.</summary>
    CurrentHow,

    /// <summary>The design the active change proposes.</summary>
    ChangeHow,
}

/// <summary>
/// One file of a HOW set by identity: where it is, what it is for, and the two digests of what it held. Never the text itself, which is in the project and,
/// byte for byte as offered, in the run's snapshots.
/// </summary>
public sealed record HowArtifact
{
    /// <param name="path">Workspace-relative and '/'-separated.</param>
    /// <param name="role">What the file is for.</param>
    /// <param name="bytesDigest">Of the exact bytes: it names the snapshot that preserves them.</param>
    /// <param name="textDigest">Of the text with line endings normalized: what an approval rests on.</param>
    public HowArtifact(string path, HowArtifactRole role, string bytesDigest, string textDigest)
    {
        if (!Enum.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown HOW artifact role.");

        Path = SpecificationPaths.RequirePlain(path, nameof(path));
        Role = role;
        BytesDigest = ArtifactDigests.Bytes(bytesDigest, nameof(bytesDigest));
        TextDigest = ArtifactDigests.Text(textDigest, nameof(textDigest));
    }

    public string Path { get; }

    public HowArtifactRole Role { get; }

    public string BytesDigest { get; }

    public string TextDigest { get; }

    /// <summary>Whether the file is current truth rather than part of the proposed change.</summary>
    public bool IsBase => Role == HowArtifactRole.CurrentHow;
}
