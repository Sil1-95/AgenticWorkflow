namespace AgenticWorkflow.Execution.Local;

/// <summary>
/// How a file system that ignores case actually spells given paths. Reads names only, and only of the directories those paths lie in, each once; nothing else of
/// the tree is walked and no link is entered.
/// </summary>
internal static class PathSpelling
{
    /// <summary>
    /// The given paths, relative to <paramref name="root"/> and '/'-separated, whose file or a directory above it is spelled differently on disk, each with that
    /// spelling. A path with nothing there under any spelling is not one of them.
    /// </summary>
    public static IReadOnlyList<(string Listed, string OnDisk)> FindRespelled(string root, IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        var directories = new Dictionary<string, Names?>(StringComparer.Ordinal);
        var respelled = new List<(string, string)>();

        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (SpellingOf(root, path, directories) is { } onDisk && !string.Equals(onDisk, path, StringComparison.Ordinal))
                respelled.Add((path, onDisk));
        }

        return respelled;
    }

    private static string? SpellingOf(string root, string path, Dictionary<string, Names?> directories)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var directory = string.Empty;

        for (var i = 0; i < segments.Length; i++)
        {
            if (!directories.TryGetValue(directory, out var names))
                directories[directory] = names = Names.Of(Path.Combine(root, directory), isRoot: directory.Length == 0);

            // Behind a link, or a file where a directory was: the rest is left as it was given.
            if (names is null)
                break;

            if (names.Find(segments[i]) is not { } actual)
                return null;

            segments[i] = actual;
            directory = directory.Length == 0 ? actual : directory + "/" + actual;
        }

        return string.Join('/', segments);
    }

    /// <summary>The names in one directory. An exact one wins, for a directory that is told to distinguish case.</summary>
    private sealed class Names
    {
        private readonly HashSet<string> _exact = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _anyCase = new(StringComparer.OrdinalIgnoreCase);

        public static Names? Of(string path, bool isRoot)
        {
            var directory = new DirectoryInfo(path);

            // The workspace itself may be reached through a link; nothing below it is followed through one.
            if (!directory.Exists || (!isRoot && directory.LinkTarget is not null))
                return null;

            var names = new Names();

            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                names._exact.Add(entry.Name);
                names._anyCase.TryAdd(entry.Name, entry.Name);
            }

            return names;
        }

        public string? Find(string name) => _exact.Contains(name) ? name : _anyCase.GetValueOrDefault(name);
    }
}
