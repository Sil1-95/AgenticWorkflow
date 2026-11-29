using System.Text.Json;
using AgenticWorkflow.Application.Execution;

namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

/// <summary>
/// Judges a file tool's call against the authority a session's lock records. Which files may be written is the authority's to say; this only establishes which file
/// a call names. Where a call must be shown to be permitted it errs towards refusing: the path must plainly name one file of the workspace, in a form no harness
/// rewrites, with no link or junction on the way to it.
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
            [NotebookTool] = "notebook_path",

            // Pi
            ["write"] = "path",
            ["edit"] = "path",
        };

    /// <summary>A tool that writes notebooks, which no specification file is: it authors nothing, and is only kept away from controller-owned files.</summary>
    private const string NotebookTool = "NotebookEdit";

    /// <summary>True only when the call plainly names a file of the workspace that the authority permits.</summary>
    public static bool IsAllowed(WriteAuthority authority, string tool, JsonElement input, string? workingDirectory, string workspace)
        => tool != NotebookTool
           && NamedFile(tool, input, workingDirectory, workspace) is { } relative
           && authority.Permits(relative)
           && !PassesThroughLink(Path.GetFullPath(workspace), relative);

    /// <summary>True when the call plainly names a file of the workspace that the authority does not permit: what an implementing agent is refused.</summary>
    public static bool WritesControllerOwned(WriteAuthority authority, string tool, JsonElement input, string? workingDirectory, string workspace)
        => NamedFile(tool, input, workingDirectory, workspace) is { } relative && !authority.Permits(relative);

    /// <summary>The workspace-relative, '/'-separated name of the file a call plainly names, or null.</summary>
    private static string? NamedFile(string tool, JsonElement input, string? workingDirectory, string workspace)
    {
        if (!PathArguments.TryGetValue(tool, out var argument)
            || input.ValueKind != JsonValueKind.Object
            || !input.TryGetProperty(argument, out var value)
            || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { } path
            || !IsPlainPath(path))
            return null;

        if (!Path.IsPathFullyQualified(path))
        {
            // Rooted without being fully qualified ("/c/x", "C:x") is read differently from one program to the next.
            if (Path.IsPathRooted(path) || workingDirectory is null || !Path.IsPathFullyQualified(workingDirectory))
                return null;

            path = Path.Combine(workingDirectory, path);
        }

        var relative = Path.GetRelativePath(Path.GetFullPath(workspace), Path.GetFullPath(path));

        return Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal)
            ? null
            : relative.Replace(Path.DirectorySeparatorChar, '/');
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

        foreach (var segment in relative.Split('/'))
        {
            current = Path.Combine(current, segment);

            FileSystemInfo entry = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);

            if (entry.LinkTarget is not null || (entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                return true;
        }

        return false;
    }
}
