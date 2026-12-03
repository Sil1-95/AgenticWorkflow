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
/// The files that together state a task's HOW, designed against one authoritative intent: the change's own capability-scoped designs
/// (<c>changes/&lt;change&gt;/specs/&lt;capability&gt;/design.md</c>, each naming the capability it is the design of: its <see cref="Targets"/>), the current design of
/// each target where there is one (the base it was made against) and any further current design the HOW only reads (<see cref="Dependencies"/>).
/// <para>
/// A HOW needs no WHAT: the capability it designs is named by the path of its design alone. A set recorded before designs were capability-scoped holds the change's
/// one generic <c>design.md</c> (<see cref="IsGeneric"/>); it stays readable but names no target, so nothing can be promoted from it.
/// </para>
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

        var designs = Artifacts.Where(a => a.Role == HowArtifactRole.ChangeHow).ToList();

        if (designs.Count == 0)
            throw new ArgumentException($"A HOW set holds at least one capability design ('{change.Directory}/specs/<capability>{DesignFile}').", nameof(artifacts));

        if (designs.Count > 1 && designs.Any(d => CapabilityOf(change, d.Path) is null))
            throw new ArgumentException($"A HOW set holds either the change's generic design or capability designs, not both.", nameof(artifacts));

        Identity = ComputeIdentity();
    }

    public SpecificationChange Change { get; }

    /// <summary>The intent the design was made against.</summary>
    public HowBasis Basis { get; }

    /// <summary>In path order.</summary>
    public ImmutableArray<HowArtifact> Artifacts { get; }

    public HowSetFingerprint Identity { get; }

    /// <summary>The current designs the HOW is made with: the bases of its targets and its dependencies; empty when there are none.</summary>
    public IEnumerable<HowArtifact> Base => Artifacts.Where(a => a.IsBase);

    /// <summary>The designs the change proposes, in path order.</summary>
    public IEnumerable<HowArtifact> Designs => Artifacts.Where(a => !a.IsBase);

    /// <summary>True for a set recorded with the change's one generic design, which names no capability and so has no target.</summary>
    public bool IsGeneric => Designs.Any(d => CapabilityOf(Change, d.Path) is null);

    /// <summary>Each capability the HOW changes the design of, in capability order, with the design proposed for it and the current design it was made against, if any.</summary>
    public IEnumerable<HowTarget> Targets => Designs
        .Select(d => (Design: d, Capability: CapabilityOf(Change, d.Path)))
        .Where(t => t.Capability is not null)
        .Select(t => new HowTarget(t.Capability!, t.Design, Find($"{Change.CurrentDirectory}/{t.Capability}{DesignFile}")))
        .OrderBy(t => t.Capability, StringComparer.Ordinal);

    /// <summary>The current designs the HOW reads but does not change: bound and checked for currentness, never promoted.</summary>
    public IEnumerable<HowArtifact> Dependencies => Base.Where(b => !Targets.Any(t => t.Base == b));

    /// <summary>The capability a design of <paramref name="change"/> at <paramref name="path"/> is the design of, or null when it is not a capability design.</summary>
    public static string? CapabilityOf(SpecificationChange change, string path)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(path);

        var prefix = $"{change.Directory}/specs/";

        if (!path.StartsWith(prefix, StringComparison.Ordinal) || !path.EndsWith(DesignFile, StringComparison.Ordinal) || path.Length <= prefix.Length + DesignFile.Length)
            return null;

        return path[prefix.Length..^DesignFile.Length];
    }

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
            HowArtifactRole.ChangeHow => Is($"{Change.Directory}{DesignFile}") || DesignUnder($"{Change.Directory}/specs"),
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

/// <summary>One capability a HOW changes the design of.</summary>
/// <param name="Capability">The capability's name: the directory path under <c>specs</c>.</param>
/// <param name="Proposed">The design the change proposes for it.</param>
/// <param name="Base">The current design it was made against; null when the capability has none yet and the design is a new one.</param>
public sealed record HowTarget(string Capability, HowArtifact Proposed, HowArtifact? Base);
