using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Runtime.Herdr;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// The effective project-derived settings one task executes under, as values: what its project's configuration resolved to when the task was created. They are recorded
/// with the run (<see cref="RunSettingsFile"/>) and are the only source of its execution semantics from then on; the project's configuration is never read for them again.
/// What a task records about itself (its objective, strategy, acceptance and role bindings) is in its event stream and is not repeated here.
/// </summary>
/// <param name="Workspace">The repository the task works in.</param>
/// <param name="ConfigPath">The configuration file the settings were resolved from; where it lies inside the workspace, <paramref name="Scope"/> protects it.</param>
/// <param name="Toolchain">The name of the toolchain whose preset went into the settings. Provenance only: nothing is looked up by it.</param>
/// <param name="AllowedTools">What the agent may run without asking: the toolchain's commands and the project's own.</param>
/// <param name="AdditionalDeniedTools">What the toolchain refuses beyond the product's own denials, which every build applies as they are when it launches an agent.</param>
internal sealed record RunSettings(
    string Workspace,
    string ConfigPath,
    string Toolchain,
    int MaxTurns,
    IReadOnlyList<VerificationCheckSpec> Checks,
    WorkspaceScope Scope,
    IReadOnlyList<string> AllowedTools,
    IReadOnlyList<string> AdditionalDeniedTools,
    string OperatingNotes)
{
    /// <summary>
    /// Where the task's specification files are in the project: named by the controller for this task when it was created, and the same in every later process.
    /// Null only for settings that are not yet a run's own; a recorded run always names one.
    /// </summary>
    public SpecificationLayout? Specification { get; init; }

    /// <summary>The task's pre-approved commands; the product's denials and the toolchain's always win over them.</summary>
    public ClaudeCodeToolPolicy ToolPolicy => new()
    {
        AllowedTools = [.. AllowedTools],
        DeniedTools = [.. ClaudeCodeToolPolicy.BaselineDeniedTools, .. AdditionalDeniedTools],
    };

    /// <summary>The definition of a first stretch under the bindings that were resolved for the run, which the caller is about to record.</summary>
    public DirectTaskDefinition ToDefinition(string objective, IReadOnlyList<ResolvedRoleBinding> bindings)
    {
        ResolvedRoleBinding? Bound(RoleId role) => bindings.FirstOrDefault(b => b.Role.Id == role);

        var primary = Bound(DirectPathRoles.PrimaryRoleId) ?? throw Unbound(DirectPathRoles.PrimaryRoleId);

        ConfiguredRole? Configured(RoleId role) => Bound(role) is { } binding ? new ConfiguredRole(binding.CoreProfile, binding.Execution) : null;

        return Definition(objective, primary.Profile.Id, Bound(DirectPathRoles.WorkerRoleId)?.Profile.Id) with
        {
            Reviewer = Configured(DirectPathRoles.ReviewerRoleId),
            Prover = Configured(DirectPathRoles.ProverRoleId),
        };
    }

    /// <summary>
    /// The definition of any later stretch: the profiles are the ones the run recorded when its roles were bound. A run whose Primary has no binding cannot be continued;
    /// it is refused, and nothing is substituted.
    /// </summary>
    public DirectTaskDefinition ToDefinition(WorkflowTask task)
    {
        var primary = task.PrimaryBinding ?? throw Unbound(DirectPathRoles.PrimaryRoleId);

        ConfiguredRole? Configured(RoleId role) => task.RoleBindings.TryGetValue(role, out var binding) ? new ConfiguredRole(binding.Profile, binding.Execution) : null;

        return Definition(task.Intent, primary.Profile.Id, task.WorkerBinding?.Profile.Id) with
        {
            Reviewer = Configured(DirectPathRoles.ReviewerRoleId),
            Prover = Configured(DirectPathRoles.ProverRoleId),
        };
    }

    private DirectTaskDefinition Definition(string objective, ProfileId primaryProfile, ProfileId? workerProfile)
        => new(objective, Workspace, primaryProfile, Scope, Checks, MaxTurns)
        {
            OperatingNotes = OperatingNotes,
            WorkerProfile = workerProfile,
            Specification = Specification,
        };

    private static ConfigurationException Unbound(RoleId role)
        => new($"The run has no binding for its '{role}' role, so no agent can be started for it; bind it first (aw bind).");
}
