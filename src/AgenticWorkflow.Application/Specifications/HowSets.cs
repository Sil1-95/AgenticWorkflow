using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>A HOW set composed from what was read, with exactly the documents its identities were taken from.</summary>
public sealed record HowCandidate(HowArtifactSet Set, IReadOnlyList<SpecificationDocument> Documents);

/// <summary>
/// Which files make up a task's HOW, from the documents read under its layout: the active change's design, the further current designs the agent declares
/// relevant and, where the design was made against an approved WHAT, the current design beside every current specification that WHAT rests on, where there is
/// one. No other current design takes part, nor does the change's work list, any file of a WHAT (the HOW names its WHAT by identity) or any other change. What a
/// design or a task says is never analysed to find more.
/// </summary>
public static class HowSets
{
    private const string DesignFileName = "design.md";

    /// <summary>
    /// The HOW set of <paramref name="layout"/>'s active change, designed against <paramref name="basis"/>, relative to <paramref name="basePaths"/> and to what
    /// <paramref name="what"/> rests on. Throws <see cref="ArgumentException"/>, saying what is wrong in words the author can act on, when the files do not make
    /// one.
    /// </summary>
    /// <param name="what">The files of the WHAT the basis names, or null when it names none.</param>
    public static HowCandidate Compose(
        SpecificationLayout layout,
        HowBasis basis,
        WhatArtifactSet? what,
        IReadOnlyList<SpecificationDocument> documents,
        IEnumerable<string> basePaths)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(basePaths);

        var selected = new List<SpecificationDocument>(DesignsBeside(what, documents));

        foreach (var path in basePaths.Select(WhatSets.Normalize).Distinct(SpecificationLayout.PathComparer))
        {
            var declared = documents.FirstOrDefault(d => d.Role == SpecificationArtifactRole.CurrentHow && SpecificationLayout.PathComparer.Equals(d.Path, path))
                ?? throw new ArgumentException($"'{path}' is not an existing current design ('{layout.Change.CurrentDirectory}/<capability>/{DesignFileName}').");

            if (!selected.Contains(declared))
                selected.Add(declared);
        }

        selected.Add(
            documents.FirstOrDefault(d => d.Role == SpecificationArtifactRole.ChangeHow)
            ?? throw new ArgumentException($"The change's design is missing: write it as '{layout.Change.Directory}/{DesignFileName}'."));

        if (selected.FirstOrDefault(WhatSets.IsBlank) is { } blank)
            throw new ArgumentException($"'{blank.Path}' is empty.");

        var artifacts = selected.Select(d => new HowArtifact(d.Path, RoleOf(d.Role), d.Content.BytesDigest, d.Content.NormalizedTextDigest));

        return new HowCandidate(new HowArtifactSet(layout.Change, basis, artifacts), selected);
    }

    /// <summary>
    /// Each way the files no longer say what <paramref name="recorded"/> identifies, in path order: a file of it that is gone or says something else, and a design
    /// that now stands beside a current specification of <paramref name="what"/> and that it does not hold. Empty exactly when its identity still holds.
    /// </summary>
    /// <param name="what">The files of the WHAT the recorded set was designed against, or null when it was designed without one.</param>
    public static IReadOnlyList<string> Differences(HowArtifactSet recorded, WhatArtifactSet? what, IReadOnlyList<SpecificationDocument> documents)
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

        foreach (var added in DesignsBeside(what, documents).Where(d => recorded.Find(d.Path) is null))
            differences[added.Path] = "added";

        return [.. differences.Select(d => $"{d.Key} ({d.Value})")];
    }

    /// <summary>The current designs that stand beside a current specification <paramref name="what"/> rests on, which take part whether anyone names them or not.</summary>
    private static IEnumerable<SpecificationDocument> DesignsBeside(WhatArtifactSet? what, IReadOnlyList<SpecificationDocument> documents)
    {
        if (what is null)
            return [];

        var expected = what.Artifacts
            .Where(a => a.IsBase)
            .Select(a => $"{a.Path[..(a.Path.LastIndexOf('/') + 1)]}{DesignFileName}")
            .ToHashSet(SpecificationLayout.PathComparer);

        return documents.Where(d => d.Role == SpecificationArtifactRole.CurrentHow && expected.Contains(d.Path));
    }

    private static HowArtifactRole RoleOf(SpecificationArtifactRole role) => role switch
    {
        SpecificationArtifactRole.CurrentHow => HowArtifactRole.CurrentHow,
        SpecificationArtifactRole.ChangeHow => HowArtifactRole.ChangeHow,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "This artifact takes no part in a HOW."),
    };
}
