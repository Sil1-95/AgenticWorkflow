using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Execution.Local;

/// <summary>
/// Lists the specification artifacts a workspace holds by walking the file system itself, so ignore rules hide nothing. Every directory is found by the name it
/// actually has (an alias such as a short name finds nothing), and a link or junction on the way to an area or anywhere inside one refuses the whole observation:
/// through it an artifact's name could lead outside the workspace or to an implementation file. Nothing is created or written.
/// <para>
/// This is observation, not a sandbox. A hard link cannot be told from the file itself, reparse points that are not links (cloud placeholders and the like) are
/// read as ordinary files, and what changes while the walk runs is seen by the next one.
/// </para>
/// </summary>
internal static class SpecificationTreeReader
{
    public static async Task<SpecificationManifest> ReadAsync(string workspaceRoot, SpecificationLayout layout, CancellationToken cancellationToken)
    {
        var artifacts = new List<(string Path, SpecificationContent Content)>();

        foreach (var area in layout.ArtifactDirectories)
        {
            if (Find(new DirectoryInfo(workspaceRoot), area) is not var (directory, path))
                continue;

            foreach (var (filePath, file) in FilesUnder(directory, path))
            {
                if (layout.Classify(filePath) is not null)
                    artifacts.Add((filePath, await ReadContentAsync(file, filePath, cancellationToken).ConfigureAwait(false)));
            }
        }

        return new SpecificationManifest(layout, artifacts);
    }

    /// <summary>The directory <paramref name="relativePath"/> leads to and that path as the file system spells it, or null when there is no such directory.</summary>
    private static (DirectoryInfo Directory, string Path)? Find(DirectoryInfo workspace, string relativePath)
    {
        var directory = workspace;
        var names = new List<string>();

        foreach (var segment in relativePath.Split('/'))
        {
            var entry = directory.EnumerateFileSystemInfos().FirstOrDefault(e => SpecificationLayout.PathComparer.Equals(e.Name, segment));

            if (entry is null)
                return null;

            names.Add(entry.Name);
            RefuseLink(entry, string.Join('/', names));

            if (entry is not DirectoryInfo child)
                return null;

            directory = child;
        }

        return (directory, string.Join('/', names));
    }

    private static IEnumerable<(string Path, FileInfo File)> FilesUnder(DirectoryInfo directory, string path)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            var entryPath = $"{path}/{entry.Name}";
            RefuseLink(entry, entryPath);

            if (entry is FileInfo file)
            {
                yield return (entryPath, file);
                continue;
            }

            foreach (var nested in FilesUnder((DirectoryInfo)entry, entryPath))
                yield return nested;
        }
    }

    private static void RefuseLink(FileSystemInfo entry, string path)
    {
        if (entry.LinkTarget is { } target)
            throw new InvalidOperationException($"The specification artifacts cannot be observed: '{path}' is a link to '{target}'. They must be ordinary files and directories of the workspace.");
    }

    private static async Task<SpecificationContent> ReadContentAsync(FileInfo file, string path, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();

        await using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true))
            await stream.CopyToAsync(content, cancellationToken).ConfigureAwait(false);

        try
        {
            return SpecificationContent.Of(content.GetBuffer().AsSpan(0, (int)content.Length));
        }
        catch (InvalidDataException e)
        {
            throw new InvalidOperationException($"The specification artifact '{path}' is not valid UTF-8 text.", e);
        }
    }
}
