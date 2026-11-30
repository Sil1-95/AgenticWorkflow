using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace AgenticWorkflow.Core.Specifications;

/// <summary>
/// The semantic identity of a HOW set: what a HOW approval rests on and what currentness is judged by. It covers the intent the design was made against (any
/// approved WHAT included) and the design files; it is not the identity of any files on disk, and a line-ending conversion leaves it as it is.
/// </summary>
public sealed record HowSetFingerprint(string Value)
{
    public override string ToString() => Value;
}

/// <summary>
/// The files that together state a task's HOW, designed against one authoritative intent: the current design truth relevant to the change, and the change's own
/// design.
/// <para>
/// <see cref="Identity"/> is computed here from the whole basis, the change's location and, per file in path order, its role, path and normalized-text digest;
/// it is never supplied.
/// </para>
/// </summary>
public sealed record HowArtifactSet
{
    /// <summary>A resource bound on how many files one set may name; it says nothing about how much they may hold.</summary>
    public const int MaxArtifacts = 256;

    private const string Format = "agenticworkflow/how-set/v1";
    private const string DesignFile = "/design.md";

    public HowArtifactSet(SpecificationChange change, HowBasis basis, IEnumerable<HowArtifact> artifacts)
    {
        Change = Guard.NotNull(change, nameof(change));
        Basis = Guard.NotNull(basis, nameof(basis));
        Artifacts = [.. Guard.NotNull(artifacts, nameof(artifacts)).OrderBy(a => SpecificationPaths.Identity(a.Path), StringComparer.Ordinal)];

        if (Artifacts.Length > MaxArtifacts)
            throw new ArgumentException($"A HOW set names at most {MaxArtifacts} files (was {Artifacts.Length}).", nameof(artifacts));

        if (Artifacts.Select(a => SpecificationPaths.Identity(a.Path)).Distinct(StringComparer.Ordinal).Count() != Artifacts.Length)
            throw new ArgumentException("A HOW set names each file once.", nameof(artifacts));

        if (Artifacts.FirstOrDefault(a => !IsWhere(a)) is { } misplaced)
            throw new ArgumentException($"'{misplaced.Path}' is not where a file of role {misplaced.Role} of change '{change}' lies.", nameof(artifacts));

        if (Artifacts.Count(a => a.Role == HowArtifactRole.ChangeHow) != 1)
            throw new ArgumentException($"A HOW set holds the change's design ('{change.Directory}{DesignFile}').", nameof(artifacts));

        Identity = ComputeIdentity();
    }

    public SpecificationChange Change { get; }

    /// <summary>The intent the design was made against.</summary>
    public HowBasis Basis { get; }

    /// <summary>In path order.</summary>
    public ImmutableArray<HowArtifact> Artifacts { get; }

    public HowSetFingerprint Identity { get; }

    /// <summary>The current design truth the change is designed against; empty when there is none.</summary>
    public IEnumerable<HowArtifact> Base => Artifacts.Where(a => a.IsBase);

    /// <summary>The design the change proposes.</summary>
    public HowArtifact Design => Artifacts.First(a => !a.IsBase);

    /// <summary>The file of this set at <paramref name="path"/>, named as the file system compares names; null when the set does not hold it.</summary>
    public HowArtifact? Find(string path)
        => Artifacts.FirstOrDefault(a => string.Equals(SpecificationPaths.Identity(a.Path), SpecificationPaths.Identity(path), StringComparison.Ordinal));

    public bool Equals(HowArtifactSet? other)
        => other is not null && Change == other.Change && Basis == other.Basis && Artifacts.SequenceEqual(other.Artifacts);

    public override int GetHashCode() => HashCode.Combine(Change, Identity);

    private bool IsWhere(HowArtifact artifact)
    {
        var path = SpecificationPaths.Identity(artifact.Path);

        bool Is(string expected) => path == SpecificationPaths.Identity(expected);

        bool DesignUnder(string directory)
            => path.StartsWith(SpecificationPaths.Identity($"{directory}/"), StringComparison.Ordinal)
               && path.EndsWith(SpecificationPaths.Identity(DesignFile), StringComparison.Ordinal)
               && path.Length > directory.Length + 1 + DesignFile.Length;

        return artifact.Role switch
        {
            HowArtifactRole.CurrentHow => DesignUnder(Change.CurrentDirectory),
            HowArtifactRole.ChangeHow => Is($"{Change.Directory}{DesignFile}"),
            _ => false,
        };
    }

    private HowSetFingerprint ComputeIdentity()
    {
        var canonical = new StringBuilder(Format).Append('\n');
        canonical.Append("intent\0").Append(Basis.Intent).Append('\n');

        if (Basis.What is { } what)
        {
            canonical.Append("what_gate\0").Append(what.Gate).Append('\n');
            canonical.Append("what_revision\0").Append(what.Revision).Append('\n');
            canonical.Append("what_set\0").Append(what.Set.Value).Append('\n');
        }

        canonical.Append("root\0").Append(SpecificationPaths.Identity(Change.Root)).Append('\n');
        canonical.Append("change\0").Append(SpecificationPaths.Identity(Change.Change)).Append('\n');

        foreach (var artifact in Artifacts)
            canonical.Append(SpecificationPaths.Identity(artifact.Path)).Append('\0').Append(Token(artifact.Role)).Append('\0').Append(artifact.TextDigest).Append('\n');

        return new HowSetFingerprint("how-sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))));
    }

    /// <summary>The role's name inside the digest, fixed independently of what the code calls it.</summary>
    private static string Token(HowArtifactRole role) => role switch
    {
        HowArtifactRole.CurrentHow => "current_how",
        HowArtifactRole.ChangeHow => "change_how",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown HOW artifact role."),
    };
}
