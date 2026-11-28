using System.Security.Cryptography;
using System.Text;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// Which project a directory is, however its path is written: the full path with links and junctions followed, without a trailing separator and, where the file
/// system ignores case (Windows), without it. Two directories that only share a name are two projects. It is derived from the workspace each run already records, so
/// runs of every release have one.
/// </summary>
internal static class WorkspaceIdentity
{
    private const int MaxLinkDepth = 16;

    public static string Of(string path)
    {
        var resolved = Resolve(path);

        return OperatingSystem.IsWindows() ? resolved.ToUpperInvariant() : resolved;
    }

    /// <summary>The full path of <paramref name="path"/> with links and junctions followed and no trailing separator, in the case it was written.</summary>
    public static string Resolve(string path) => Path.TrimEndingDirectorySeparator(FollowLinks(Path.GetFullPath(path), MaxLinkDepth));

    /// <summary>A short, file-system-safe name for the project <paramref name="path"/> is.</summary>
    public static string KeyOf(string path) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Of(path))), 0, 16);

    private static string FollowLinks(string fullPath, int depth)
    {
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        var segments = fullPath[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

        return segments.Aggregate(root, (parent, segment) => Follow(Path.Combine(parent, segment), depth));
    }

    private static string Follow(string path, int depth)
    {
        if (depth == 0)
            return path;

        try
        {
            var directory = new DirectoryInfo(path);
            var target = directory.LinkTarget is null ? null : directory.ResolveLinkTarget(returnFinalTarget: true);

            return target is null ? path : FollowLinks(target.FullName, depth - 1);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }
}
