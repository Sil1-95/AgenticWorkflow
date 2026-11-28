namespace AgenticWorkflow.Application.Execution;

/// <summary>
/// The files of AgenticWorkflow's own that intentionally live inside a project workspace, as workspace-relative, '/'-separated paths. <see cref="ReservedDirectory"/> is
/// the namespace for them; the project's configuration is the only one. Run state, evidence and controller state are never kept in a workspace.
/// </summary>
public static class ProjectControlFiles
{
    public const string ReservedDirectory = ".aw";

    public const string ConfigFileName = "agenticworkflow.json";

    /// <summary>Where a project's configuration is.</summary>
    public const string ConfigPath = ReservedDirectory + "/" + ConfigFileName;

    /// <summary>
    /// What no task's agent may create or change, whatever the project's scope says, as <see cref="Direct.WorkspaceScope"/> entries: the reserved folder with
    /// everything in it, and anything else put under its name.
    /// </summary>
    public static IReadOnlyList<string> ProtectedPaths { get; } = [ReservedDirectory + "/", ReservedDirectory];
}
