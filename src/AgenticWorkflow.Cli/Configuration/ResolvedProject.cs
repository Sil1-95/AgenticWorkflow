using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.Configuration;

/// <summary>The catalog entries of the profiles a project selects by default for each role (<see cref="RoleDefaults"/>).</summary>
internal sealed record RoleProfiles(AgentProfileEntry Primary, AgentProfileEntry? Worker = null, AgentProfileEntry? Reviewer = null, AgentProfileEntry? Prover = null)
{
    /// <summary>
    /// The harnesses a task started on these selections under <paramref name="strategy"/> cannot do without: the Primary's, and the Worker's where execution must be
    /// delegated.
    /// </summary>
    public IReadOnlyCollection<string> HarnessesNeededToStart(ExecutionStrategy strategy)
        => strategy.PrimaryMayExecute() || Worker is null || Worker.Harness == Primary.Harness ? [Primary.Harness] : [Primary.Harness, Worker.Harness];

    /// <summary>The selections of <paramref name="config"/>, whose every named profile the parser has already found in its catalog.</summary>
    public static RoleProfiles Of(ProjectConfig config)
    {
        AgentProfileEntry? Find(string? id) => id is null ? null : config.Catalog.Find(id)!;

        return new RoleProfiles(Find(config.Roles.Primary)!, Find(config.Roles.Worker), Find(config.Roles.Reviewer), Find(config.Roles.Prover));
    }
}

/// <summary>
/// A project's configuration as it is now, resolved and validated before any agent exists: the workspace, the strict configuration, and the existing
/// direct-path objects built from it (scope, checks, role selections). It is what a new task is created from; a task already created works from the
/// <see cref="RunSettings"/> recorded with it. The completion boundary is always <see cref="CompletionBoundary.WorkingTree"/>; it is not configurable
/// because nothing else is implemented.
/// </summary>
internal sealed record ResolvedProject(
    string Workspace,
    string ConfigPath,
    string ConfigSha256,
    ProjectConfig Config,
    Toolchain Toolchain,
    RoleProfiles Defaults,
    WorkspaceScope Scope,
    IReadOnlyList<VerificationCheckSpec> Checks)
{
    /// <summary>The profiles available to this project: those its configuration defines.</summary>
    public ProfileCatalog Catalog => Config.Catalog;

    /// <summary>
    /// The effective settings a task created now executes under, to be recorded with it: the toolchain's pre-approved commands plus the project's narrow additions,
    /// and the toolchain's guidance followed by the project's own notes.
    /// </summary>
    public RunSettings Settings => new(
        Workspace,
        ConfigPath,
        Toolchain.Id,
        Config.MaxTurns,
        Checks,
        Scope,
        [.. Toolchain.AllowedTools, .. Config.AllowCommands.Select(command => $"Bash({command}:*)")],
        Toolchain.AdditionalDeniedTools,
        Config.OperatingNotes is { } notes ? $"{Toolchain.OperatingNotes}\n\n{notes.Trim()}" : Toolchain.OperatingNotes);
}
