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
/// <para>
/// Artifacts are held in memory whole, so an observation is bounded (<see cref="SpecificationReadLimits"/>): a file, or the files together, beyond the bound
/// refuse it before they are read.
/// </para>
/// </summary>
internal static class SpecificationTreeReader
{
    private const int CopyBufferSize = 81920;

    public static async Task<SpecificationManifest> ReadAsync(string workspaceRoot, SpecificationLayout layout, CancellationToken cancellationToken)
    {
        var documents = await ReadDocumentsAsync(workspaceRoot, layout, cancellationToken).ConfigureAwait(false);

        return new SpecificationManifest(layout, documents.Select(d => (d.Path, d.Content)));
    }

    /// <summary>Every artifact with its exact bytes, each file read once so that bytes and identities always describe the same content.</summary>
    public static async Task<IReadOnlyList<SpecificationDocument>> ReadDocumentsAsync(string workspaceRoot, SpecificationLayout layout, CancellationToken cancellationToken)
    {
        var documents = new List<SpecificationDocument>();
        long remaining = SpecificationReadLimits.MaxObservationBytes;

        foreach (var area in layout.ArtifactDirectories)
        {
            if (Find(new DirectoryInfo(workspaceRoot), area) is not var (directory, path))
                continue;

            foreach (var (filePath, file) in FilesUnder(directory, path))
            {
                if (layout.Classify(filePath) is not { } role)
                    continue;

                var document = await ReadDocumentAsync(file, filePath, role, remaining, cancellationToken).ConfigureAwait(false);
                remaining -= document.Bytes.Length;
                documents.Add(document);
            }
        }

        return documents;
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

    /// <param name="remaining">How much of the observation's bound the files read so far left.</param>
    private static async Task<SpecificationDocument> ReadDocumentAsync(FileInfo file, string path, SpecificationArtifactRole role, long remaining, CancellationToken cancellationToken)
    {
        var bytes = await ReadBytesAsync(file, path, remaining, cancellationToken).ConfigureAwait(false);

        try
        {
            return new SpecificationDocument(path, role, bytes, SpecificationContent.Of(bytes));
        }
        catch (InvalidDataException e)
        {
            throw new InvalidOperationException($"The specification artifact '{path}' is not valid UTF-8 text.", e);
        }
    }

    /// <summary>The file's bytes, refused by its length before anything is allocated for it, and again should it grow while it is read.</summary>
    private static async Task<byte[]> ReadBytesAsync(FileInfo file, string path, long remaining, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);

        RequireWithinLimits(path, stream.Length, remaining);

        using var content = new MemoryStream((int)stream.Length);
        var buffer = new byte[CopyBufferSize];
        int read;

        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            RequireWithinLimits(path, content.Length + read, remaining);
            content.Write(buffer, 0, read);
        }

        return content.ToArray();
    }

    private static void RequireWithinLimits(string path, long length, long remaining)
    {
        if (length > SpecificationReadLimits.MaxFileBytes)
        {
            throw new InvalidOperationException(
                $"The specification artifact '{path}' is larger than the {SpecificationReadLimits.MaxFileBytes} bytes one such file may hold, so the specification artifacts cannot be observed.");
        }

        if (length > remaining)
        {
            throw new InvalidOperationException(
                $"The specification artifacts together are larger than the {SpecificationReadLimits.MaxObservationBytes} bytes one observation reads (reached at '{path}'), so they cannot be observed.");
        }
    }
}
