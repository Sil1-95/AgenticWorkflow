using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.Execution;

/// <summary>
/// What differs between two observations of a workspace, and which of it a <see cref="WriteAuthority"/> does not cover. The comparison is exact, by each path as it
/// is spelled and each file's bytes, never by what a file says: converting line endings or renaming by case alone is a change.
/// </summary>
public static class WorkspaceChanges
{
    /// <summary>What is listed in place of a path when the repository HEAD moved.</summary>
    public const string RepositoryHistory = "(repository history)";

    /// <summary>The digest a capture gives a path that is gone.</summary>
    private const string Deleted = "deleted";

    /// <summary>
    /// Every path whose content or presence differs, in order, after <see cref="RepositoryHistory"/> when the HEAD moved. Where both observations list specification
    /// artifacts those are compared too, so that one the project ignores is not hidden. Empty means unchanged.
    /// </summary>
    public static IReadOnlyList<string> Between(ImplementationState before, ImplementationState after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var differing = new SortedSet<string>(DifferingKeys(before.PathDigests, after.PathDigests), StringComparer.Ordinal);

        if (before.Specification is { } was && after.Specification is { } now)
            differing.UnionWith(DifferingKeys(BytesByPath(was), BytesByPath(now)));

        var changed = differing.ToList();

        if (!string.Equals(before.BaseIdentity, after.BaseIdentity, StringComparison.Ordinal))
            changed.Insert(0, RepositoryHistory);

        return changed;
    }

    /// <summary>
    /// The paths of <see cref="Between"/> that <paramref name="authority"/> does not cover. Under implementation authority the rules of execution judge the
    /// changes, so only controller-owned specification files are listed (none under <see cref="WriteAuthority.Implementation"/>).
    /// <para>
    /// Under specification authoring a change is covered only when the authority permits the path and the two observations show nothing but an artifact there: at
    /// least one of them lists it, and the other lists it or shows no file. A deletion is therefore recognised from the earlier list, never from the deleted name.
    /// Where either observation does not list the artifacts of the same layout, nothing is covered.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> Beyond(WriteAuthority authority, ImplementationState before, ImplementationState after)
    {
        ArgumentNullException.ThrowIfNull(authority);

        if (authority.IsUnrestricted)
            return [];

        var changed = Between(before, after);

        if (authority.IsImplementation)
            return changed.Where(path => path != RepositoryHistory && !authority.Permits(path)).ToList();

        if (authority.Authoring is not { } layout || !Lists(before, layout) || !Lists(after, layout))
            return changed;

        return changed.Where(path => !IsArtifactChange(authority, path, before, after)).ToList();
    }

    /// <summary>Whether anything differs at all, including what only the exact identity of the specification artifacts shows.</summary>
    public static bool Any(ImplementationState before, ImplementationState after)
    {
        ArgumentNullException.ThrowIfNull(before);

        return !IsAt(after, before.Fingerprint, before.SpecificationIdentity);
    }

    /// <summary>
    /// Whether the workspace is exactly the recorded one: that implementation beside those specification files. The two identities answer together only here; on its
    /// own the implementation fingerprint says which implementation it is, not that nothing moved.
    /// </summary>
    public static bool IsAt(ImplementationState state, ImplementationFingerprint implementation, SpecificationStateFingerprint? specification)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(implementation);

        return state.Fingerprint == implementation && state.SpecificationIdentity == specification;
    }

    /// <summary>
    /// Whether the workspace is exactly the one <paramref name="recorded"/> records. A revision recorded before the task had a specification stage lists no specification
    /// files, so it is the implementation alone that says.
    /// </summary>
    public static bool IsAt(ImplementationState state, ImplementationRevision recorded)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(recorded);

        return recorded.Specification is null
            ? state.Fingerprint == recorded.Fingerprint
            : IsAt(state, recorded.Fingerprint, recorded.Specification);
    }

    /// <summary>
    /// Whether <paramref name="state"/> lists the artifacts <paramref name="layout"/> selects: those of that layout, or none where there is no layout. Anything
    /// else cannot be compared with an observation made under it.
    /// </summary>
    public static bool ListsSelection(ImplementationState state, SpecificationLayout? layout)
    {
        ArgumentNullException.ThrowIfNull(state);

        return layout is null ? state.Specification is null : Lists(state, layout);
    }

    private static bool Lists(ImplementationState state, SpecificationLayout layout)
        => state.Specification?.Layout is { } listed
           && SpecificationLayout.PathComparer.Equals(listed.Root, layout.Root)
           && SpecificationLayout.PathComparer.Equals(listed.ActiveChange, layout.ActiveChange);

    private static bool IsArtifactChange(WriteAuthority authority, string path, ImplementationState before, ImplementationState after)
    {
        if (!authority.Permits(path))
            return false;

        // Found as the file system names files, so an artifact renamed by case is still the artifact it was.
        var was = before.Specification!.Find(path);
        var now = after.Specification!.Find(path);

        return (was is not null || now is not null) && IsArtifactOrNothing(was, before, path) && IsArtifactOrNothing(now, after, path);
    }

    private static bool IsArtifactOrNothing(SpecificationArtifact? listed, ImplementationState state, string path)
        => listed is not null || state.PathDigests.GetValueOrDefault(path) is null or Deleted;

    private static Dictionary<string, string> BytesByPath(SpecificationManifest manifest)
        => manifest.Artifacts.ToDictionary(a => a.Path, a => a.Content.BytesDigest, StringComparer.Ordinal);

    private static IEnumerable<string> DifferingKeys(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
        => before.Keys
            .Union(after.Keys, StringComparer.Ordinal)
            .Where(path => !string.Equals(before.GetValueOrDefault(path), after.GetValueOrDefault(path), StringComparison.Ordinal));
}
