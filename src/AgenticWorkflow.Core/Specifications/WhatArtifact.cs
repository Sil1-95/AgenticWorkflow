namespace AgenticWorkflow.Core.Specifications;

/// <summary>What a file is in a WHAT set. Only these take part: strategy and work lists are never part of what a WHAT approval rests on.</summary>
public enum WhatArtifactRole
{
    /// <summary>Current truth the change is relative to. It is read, never written, by the work.</summary>
    CurrentWhat,

    /// <summary>Why the change is proposed and what it covers.</summary>
    ChangeProposal,

    /// <summary>The change's difference to what a capability must do.</summary>
    ChangeWhat,

    /// <summary>The change's metadata, such as the schema it follows.</summary>
    ChangeMetadata,
}

/// <summary>
/// One file of a WHAT set by identity: where it is, what it is for, and the two digests of what it held. Never the text itself, which is in the project and,
/// byte for byte as offered, in the run's snapshots.
/// </summary>
public sealed record WhatArtifact
{
    private const string BytesPrefix = "sha256:";
    private const string TextPrefix = "text-sha256:";
    private const int HexLength = 64;

    /// <param name="path">Workspace-relative and '/'-separated.</param>
    /// <param name="role">What the file is for.</param>
    /// <param name="bytesDigest">Of the exact bytes: it names the snapshot that preserves them.</param>
    /// <param name="textDigest">Of the text with line endings normalized: what an approval rests on.</param>
    public WhatArtifact(string path, WhatArtifactRole role, string bytesDigest, string textDigest)
    {
        if (!Enum.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown WHAT artifact role.");

        Path = SpecificationPaths.RequirePlain(path, nameof(path));
        Role = role;
        BytesDigest = Digest(bytesDigest, BytesPrefix, nameof(bytesDigest));
        TextDigest = Digest(textDigest, TextPrefix, nameof(textDigest));
    }

    public string Path { get; }

    public WhatArtifactRole Role { get; }

    public string BytesDigest { get; }

    public string TextDigest { get; }

    /// <summary>Whether the file is current truth rather than part of the proposed change.</summary>
    public bool IsBase => Role == WhatArtifactRole.CurrentWhat;

    private static string Digest(string value, string prefix, string name)
        => value is not null
           && value.Length == prefix.Length + HexLength
           && value.StartsWith(prefix, StringComparison.Ordinal)
           && value.AsSpan(prefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0
            ? value
            : throw new ArgumentException($"'{value}' is not a '{prefix}' digest.", name);
}
