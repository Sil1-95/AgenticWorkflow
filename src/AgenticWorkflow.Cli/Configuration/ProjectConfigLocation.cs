using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.State;

namespace AgenticWorkflow.Cli.Configuration;

/// <summary>
/// Where a project's configuration is: <see cref="ProjectControlFiles.ConfigPath"/> in its workspace. There is no other place and no command takes a configuration
/// file, so a project that has no file there is not set up.
/// </summary>
internal static class ProjectConfigLocation
{
    public static string Of(string workspace) => Path.Combine(workspace, ProjectControlFiles.ConfigPath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// The workspace-relative, '/'-separated names under which a change to <paramref name="configPath"/> would be observed in the workspace: the path as written and,
    /// where links lead to another file inside the workspace, that one.
    /// </summary>
    public static IReadOnlyList<string> WorkspacePathsOf(string workspace, string configPath)
    {
        string?[] names =
        [
            RelativeTo(Path.GetFullPath(workspace), Path.GetFullPath(configPath)),
            RelativeTo(WorkspaceIdentity.Resolve(workspace), WorkspaceIdentity.Resolve(configPath)),
        ];

        return [.. names.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary><paramref name="path"/> relative to <paramref name="root"/> and '/'-separated, or null when it is not inside it.</summary>
    public static string? RelativeTo(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);

        if (Path.IsPathRooted(relative) || relative == "." || relative.Split(Path.DirectorySeparatorChar)[0] == "..")
            return null;

        return relative.Replace(Path.DirectorySeparatorChar, '/');
    }
}
