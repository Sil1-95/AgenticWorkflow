using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>A HOW set composed from what was read, with exactly the documents its identities were taken from.</summary>
public sealed record HowCandidate(HowArtifactSet Set, IReadOnlyList<SpecificationDocument> Documents);

/// <summary>
/// Which files make up a task's HOW, from the documents read under its layout: the active change's capability designs
/// (<c>changes/&lt;change&gt;/specs/&lt;capability&gt;/design.md</c>, each the design of the capability its path names, which is how a HOW says where it belongs, with
/// or without any WHAT), the current design of each of those capabilities where one exists (the base each was made against), and the further current designs the
/// agent declares the HOW depends on. A dependency is bound and checked for currentness but is never promoted. No other current design takes part, whether or not it
/// stands beside a specification the task's WHAT names, nor does the change's work list, any file of a WHAT (the HOW names its WHAT by identity) or any other change.
/// What a design or a task says is never analysed to find more.
/// </summary>
public static class HowSets
{
    private const string DesignFileName = "design.md";

    /// <summary>
    /// The HOW set of <paramref name="layout"/>'s active change, designed against <paramref name="basis"/>, with <paramref name="dependencyPaths"/> as the further
    /// current designs it reads. Throws <see cref="ArgumentException"/>, saying what is wrong in words the author can act on, when the files do not make one: a HOW
    /// that names no capability is incomplete and never reaches a gate.
    /// </summary>
    public static HowCandidate Compose(
        SpecificationLayout layout,
        HowBasis basis,
        IReadOnlyList<SpecificationDocument> documents,
        IEnumerable<string> dependencyPaths)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(dependencyPaths);

        var change = layout.Change;
        var designs = documents.Where(d => d.Role == SpecificationArtifactRole.ChangeHow).ToList();

        if (designs.FirstOrDefault(d => HowArtifactSet.CapabilityOf(change, d.Path) is null) is { } generic)
        {
            throw new ArgumentException(
                $"'{generic.Path}' does not say which capability it is the design of. A design is capability-scoped: write it as '{change.Directory}/specs/<capability>/{DesignFileName}' for each capability whose design the change modifies, and remove '{generic.Path}'.");
        }

        if (designs.Count == 0)
        {
            throw new ArgumentException(
                $"The HOW names no capability: write the design of each capability the change modifies as '{change.Directory}/specs/<capability>/{DesignFileName}' (a capability needs no specification of its own to have a design).");
        }

        var selected = new List<SpecificationDocument>();

        foreach (var design in designs)
        {
            var capability = HowArtifactSet.CapabilityOf(change, design.Path)!;
            var currentPath = $"{change.CurrentDirectory}/{capability}/{DesignFileName}";

            if (documents.FirstOrDefault(d => d.Role == SpecificationArtifactRole.CurrentHow && SpecificationLayout.PathComparer.Equals(d.Path, currentPath)) is { } current)
                selected.Add(current);
        }

        foreach (var path in dependencyPaths.Select(WhatSets.Normalize).Distinct(SpecificationLayout.PathComparer))
        {
            var declared = documents.FirstOrDefault(d => d.Role == SpecificationArtifactRole.CurrentHow && SpecificationLayout.PathComparer.Equals(d.Path, path))
                ?? throw new ArgumentException($"'{path}' is not an existing current design ('{change.CurrentDirectory}/<capability>/{DesignFileName}').");

            if (!selected.Contains(declared))
                selected.Add(declared);
        }

        selected.AddRange(designs);

        if (selected.FirstOrDefault(WhatSets.IsBlank) is { } blank)
            throw new ArgumentException($"'{blank.Path}' is empty.");

        var artifacts = selected.Select(d => new HowArtifact(d.Path, RoleOf(d.Role), d.Content.BytesDigest, d.Content.NormalizedTextDigest));

        return new HowCandidate(new HowArtifactSet(change, basis, artifacts), selected);
    }

    /// <summary>
    /// Each way the files no longer say what <paramref name="recorded"/> identifies, in path order: a file of it that is gone or says something else, a capability
    /// design of the change that it does not hold and a current design that now exists for a capability it designed as a new one. Empty exactly when its identity
    /// still holds.
    /// </summary>
    public static IReadOnlyList<string> Differences(HowArtifactSet recorded, IReadOnlyList<SpecificationDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(documents);

        var differences = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var artifact in recorded.Artifacts)
        {
            var now = documents.FirstOrDefault(d => SpecificationLayout.PathComparer.Equals(d.Path, artifact.Path));

            if (now is null)
                differences[artifact.Path] = "removed";
            else if (now.Content.NormalizedTextDigest != artifact.TextDigest)
                differences[artifact.Path] = "changed";
        }

        foreach (var added in documents.Where(d => d.Role == SpecificationArtifactRole.ChangeHow && recorded.Find(d.Path) is null))
            differences[added.Path] = "added";

        foreach (var target in recorded.Targets.Where(t => t.Base is null))
        {
            var path = $"{recorded.Change.CurrentDirectory}/{target.Capability}/{DesignFileName}";

            if (documents.Any(d => d.Role == SpecificationArtifactRole.CurrentHow && SpecificationLayout.PathComparer.Equals(d.Path, path)))
                differences[path] = "added";
        }

        return [.. differences.Select(d => $"{d.Key} ({d.Value})")];
    }

    private static HowArtifactRole RoleOf(SpecificationArtifactRole role) => role switch
    {
        SpecificationArtifactRole.CurrentHow => HowArtifactRole.CurrentHow,
        SpecificationArtifactRole.ChangeHow => HowArtifactRole.ChangeHow,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "This artifact takes no part in a HOW."),
    };
}
