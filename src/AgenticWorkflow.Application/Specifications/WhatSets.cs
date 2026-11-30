using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>A WHAT set composed from what was read, with exactly the documents its identities were taken from.</summary>
public sealed record WhatCandidate(WhatArtifactSet Set, IReadOnlyList<SpecificationDocument> Documents);

/// <summary>
/// Which files make up a task's WHAT, from the documents read under its layout. Everything the active change says about the WHAT takes part (its proposal, every one
/// of its specifications and its metadata), whatever the agent names; of current truth, exactly the specifications the agent declares relevant do. The change's
/// design and work list take no part, nor does any other change.
/// </summary>
public static class WhatSets
{
    /// <summary>
    /// The WHAT set of <paramref name="layout"/>'s active change relative to <paramref name="basePaths"/>. Throws <see cref="ArgumentException"/>, saying what is
    /// wrong in words the author can act on, when the files do not make one.
    /// </summary>
    public static WhatCandidate Compose(SpecificationLayout layout, IReadOnlyList<SpecificationDocument> documents, IEnumerable<string> basePaths)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(basePaths);

        var selected = new List<SpecificationDocument>();

        foreach (var path in basePaths.Select(Normalize).Distinct(SpecificationLayout.PathComparer))
        {
            selected.Add(
                documents.FirstOrDefault(d => d.Role == SpecificationArtifactRole.CurrentWhat && SpecificationLayout.PathComparer.Equals(d.Path, path))
                ?? throw new ArgumentException($"'{path}' is not an existing current specification ('{layout.Change.CurrentDirectory}/<capability>/spec.md')."));
        }

        selected.AddRange(documents.Where(d => IsProposed(d.Role)));

        if (selected.FirstOrDefault(IsBlank) is { } blank)
            throw new ArgumentException($"'{blank.Path}' is empty.");

        var artifacts = selected.Select(d => new WhatArtifact(d.Path, RoleOf(d.Role), d.Content.BytesDigest, d.Content.NormalizedTextDigest));

        return new WhatCandidate(new WhatArtifactSet(layout.Change, artifacts), selected);
    }

    /// <summary>
    /// Each way the files no longer say what <paramref name="recorded"/> identifies, in path order: a file of it that is gone or says something else, and one of
    /// the change that it does not hold. Empty exactly when its identity still holds.
    /// </summary>
    public static IReadOnlyList<string> Differences(WhatArtifactSet recorded, IReadOnlyList<SpecificationDocument> documents)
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

        foreach (var added in documents.Where(d => IsProposed(d.Role) && recorded.Find(d.Path) is null))
            differences[added.Path] = "added";

        return [.. differences.Select(d => $"{d.Key} ({d.Value})")];
    }

    /// <summary>A path as an agent may write it, as it is listed: '/'-separated and without a leading "./".</summary>
    public static string Normalize(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var normalized = path.Trim().Replace('\\', '/');

        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];

        return normalized;
    }

    private static bool IsProposed(SpecificationArtifactRole role)
        => role is SpecificationArtifactRole.ChangeProposal or SpecificationArtifactRole.ChangeWhat or SpecificationArtifactRole.ChangeMetadata;

    internal static bool IsBlank(SpecificationDocument document)
        => document.Bytes.Span.IndexOfAnyExcept(" \t\r\n"u8) < 0;

    private static WhatArtifactRole RoleOf(SpecificationArtifactRole role) => role switch
    {
        SpecificationArtifactRole.CurrentWhat => WhatArtifactRole.CurrentWhat,
        SpecificationArtifactRole.ChangeProposal => WhatArtifactRole.ChangeProposal,
        SpecificationArtifactRole.ChangeWhat => WhatArtifactRole.ChangeWhat,
        SpecificationArtifactRole.ChangeMetadata => WhatArtifactRole.ChangeMetadata,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "This artifact takes no part in a WHAT."),
    };
}
