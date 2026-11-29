using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace AgenticWorkflow.Core.Specifications;

/// <summary>
/// The semantic identity of a WHAT set: what a WHAT approval rests on and what currentness is judged by. It is not the identity of any files on disk, and never
/// tells whether something was written: a line-ending conversion leaves it as it is.
/// </summary>
public sealed record WhatSetFingerprint(string Value)
{
    public override string ToString() => Value;
}

/// <summary>
/// The files that together state a task's WHAT: the current truth the change is relative to, and the change's proposal, specification deltas and metadata. The
/// effective WHAT is the former read together with the latter.
/// <para>
/// <see cref="Identity"/> is computed here from the change's location and, per file in path order, its role, path and normalized-text digest; it is never supplied.
/// </para>
/// </summary>
public sealed record WhatArtifactSet
{
    /// <summary>A resource bound on how many files one set may name; it says nothing about how much they may hold.</summary>
    public const int MaxArtifacts = 256;

    private const string Format = "agenticworkflow/what-set/v1";

    public WhatArtifactSet(SpecificationChange change, IEnumerable<WhatArtifact> artifacts)
    {
        Change = Guard.NotNull(change, nameof(change));
        Artifacts = [.. Guard.NotNull(artifacts, nameof(artifacts)).OrderBy(a => SpecificationPaths.Identity(a.Path), StringComparer.Ordinal)];

        if (Artifacts.Length > MaxArtifacts)
            throw new ArgumentException($"A WHAT set names at most {MaxArtifacts} files (was {Artifacts.Length}).", nameof(artifacts));

        if (Artifacts.Select(a => SpecificationPaths.Identity(a.Path)).Distinct(StringComparer.Ordinal).Count() != Artifacts.Length)
            throw new ArgumentException("A WHAT set names each file once.", nameof(artifacts));

        if (Artifacts.FirstOrDefault(a => !IsWhere(a)) is { } misplaced)
            throw new ArgumentException($"'{misplaced.Path}' is not where a file of role {misplaced.Role} of change '{change}' lies.", nameof(artifacts));

        if (Artifacts.Count(a => a.Role == WhatArtifactRole.ChangeProposal) != 1)
            throw new ArgumentException($"A WHAT set holds the change's proposal ('{change.Directory}/proposal.md').", nameof(artifacts));

        if (Artifacts.All(a => a.Role != WhatArtifactRole.ChangeWhat))
            throw new ArgumentException($"A WHAT set holds at least one specification of the change ('{change.Directory}/specs/<capability>/spec.md').", nameof(artifacts));

        Identity = ComputeIdentity();
    }

    public SpecificationChange Change { get; }

    /// <summary>In path order.</summary>
    public ImmutableArray<WhatArtifact> Artifacts { get; }

    public WhatSetFingerprint Identity { get; }

    /// <summary>The current truth the change is relative to; empty for a new capability.</summary>
    public IEnumerable<WhatArtifact> Base => Artifacts.Where(a => a.IsBase);

    /// <summary>What the change itself proposes.</summary>
    public IEnumerable<WhatArtifact> Proposed => Artifacts.Where(a => !a.IsBase);

    /// <summary>The file of this set at <paramref name="path"/>, named as the file system compares names; null when the set does not hold it.</summary>
    public WhatArtifact? Find(string path)
        => Artifacts.FirstOrDefault(a => string.Equals(SpecificationPaths.Identity(a.Path), SpecificationPaths.Identity(path), StringComparison.Ordinal));

    public bool Equals(WhatArtifactSet? other)
        => other is not null && Change == other.Change && Artifacts.SequenceEqual(other.Artifacts);

    public override int GetHashCode() => HashCode.Combine(Change, Identity);

    private bool IsWhere(WhatArtifact artifact)
    {
        var path = SpecificationPaths.Identity(artifact.Path);

        bool Is(string expected) => path == SpecificationPaths.Identity(expected);

        bool SpecificationUnder(string directory)
            => path.StartsWith(SpecificationPaths.Identity($"{directory}/"), StringComparison.Ordinal)
               && path.EndsWith(SpecificationPaths.Identity("/spec.md"), StringComparison.Ordinal)
               && path.Length > directory.Length + "//spec.md".Length;

        return artifact.Role switch
        {
            WhatArtifactRole.CurrentWhat => SpecificationUnder(Change.CurrentDirectory),
            WhatArtifactRole.ChangeProposal => Is($"{Change.Directory}/proposal.md"),
            WhatArtifactRole.ChangeWhat => SpecificationUnder($"{Change.Directory}/specs"),
            WhatArtifactRole.ChangeMetadata => Is($"{Change.Directory}/.openspec.yaml"),
            _ => false,
        };
    }

    private WhatSetFingerprint ComputeIdentity()
    {
        var canonical = new StringBuilder(Format).Append('\n');
        canonical.Append("root\0").Append(SpecificationPaths.Identity(Change.Root)).Append('\n');
        canonical.Append("change\0").Append(SpecificationPaths.Identity(Change.Change)).Append('\n');

        foreach (var artifact in Artifacts)
            canonical.Append(SpecificationPaths.Identity(artifact.Path)).Append('\0').Append(Token(artifact.Role)).Append('\0').Append(artifact.TextDigest).Append('\n');

        return new WhatSetFingerprint("what-sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))));
    }

    /// <summary>The role's name inside the digest, fixed independently of what the code calls it.</summary>
    private static string Token(WhatArtifactRole role) => role switch
    {
        WhatArtifactRole.CurrentWhat => "current_what",
        WhatArtifactRole.ChangeProposal => "change_proposal",
        WhatArtifactRole.ChangeWhat => "change_what",
        WhatArtifactRole.ChangeMetadata => "change_metadata",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown WHAT artifact role."),
    };
}
