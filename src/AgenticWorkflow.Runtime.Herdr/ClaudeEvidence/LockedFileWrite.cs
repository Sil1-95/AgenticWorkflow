using System.Text.Json;
using AgenticWorkflow.Application.Execution;

namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

/// <summary>
/// Whether a locked session's file tool writes only what the lock's authority permits. Which files those are is the authority's to say; this only establishes which
/// file a call names, and errs towards refusing: the path must plainly name one file of the workspace, in a form no harness rewrites, with no link or junction on
/// the way to it.
/// <para>This is one check before one call, not a sandbox: the controller compares the workspace after the turn either way.</para>
/// </summary>
internal static class LockedFileWrite
{
    /// <summary>The file tools of either harness that write exactly the one file they name, with the argument that names it.</summary>
    private static readonly Dictionary<string, string> PathArguments =
        new(StringComparer.Ordinal)
        {
            // Claude Code
            ["Write"] = "file_path",
            ["Edit"] = "file_path",
            ["MultiEdit"] = "file_path",

            // Pi
            ["write"] = "path",
            ["edit"] = "path",
        };

    public static bool IsAllowed(WriteAuthority authority, string tool, JsonElement input, string? workingDirectory, string workspace)
    {
        if (!PathArguments.TryGetValue(tool, out var argument)
            || input.ValueKind != JsonValueKind.Object
            || !input.TryGetProperty(argument, out var value)
            || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { } path
            || !IsPlainPath(path))
            return false;

        if (!Path.IsPathFullyQualified(path))
        {
            // Rooted without being fully qualified ("/c/x", "C:x") is read differently from one program to the next.
            if (Path.IsPathRooted(path) || workingDirectory is null || !Path.IsPathFullyQualified(workingDirectory))
                return false;

            path = Path.Combine(workingDirectory, path);
        }

        var root = Path.GetFullPath(workspace);
        var relative = Path.GetRelativePath(root, Path.GetFullPath(path));

        if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal))
            return false;

        return authority.Permits(relative.Replace(Path.DirectorySeparatorChar, '/')) && !PassesThroughLink(root, relative);
    }

    /// <summary>
    /// False for what a harness may rewrite before it writes (a leading <c>@</c> or <c>~</c>, a space other than the ordinary one) and for a name that need not mean
    /// the file it spells (a parent reference, or a segment ending in a dot or a space).
    /// </summary>
    private static bool IsPlainPath(string path)
        => path.Length > 0
           && path[0] is not ('@' or '~')
           && !path.Any(c => c != ' ' && char.IsWhiteSpace(c))
           && path.Split('/', '\\').All(segment => segment is "." or "" || segment[^1] is not ('.' or ' '));

    private static bool PassesThroughLink(string root, string relative)
    {
        var current = root;

        foreach (var segment in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);

            FileSystemInfo entry = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);

            if (entry.LinkTarget is not null || (entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                return true;
        }

        return false;
    }
}
