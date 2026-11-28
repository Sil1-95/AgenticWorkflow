using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Configuration;

/// <summary>
/// A role could not be bound as asked, and nothing was recorded or launched. <see cref="Code"/> is one of <see cref="ControllerErrorCodes"/> (<c>missing_binding</c>,
/// <c>unknown_profile</c>, <c>unsupported_harness</c>, <c>unsupported_configuration</c>, <c>already_bound</c>), the same words a controller client sees.
/// </summary>
internal sealed class BindingRefusedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>A role together with the profile it is bound to: both ends of "this role is performed by this profile", with the launch values the profile carries.</summary>
internal sealed record ResolvedRoleBinding(Role Role, AgentProfileEntry Profile)
{
    public Profile CoreProfile => Profile.ToCoreProfile(Role);

    public ExecutionConfiguration Execution => Profile.ToExecution();
}

/// <summary>A role a new task is to be bound for: the profile named for it, and whether the task cannot start without being able to launch it.</summary>
internal sealed record RoleSelection(ResolvedRoleBinding Binding, bool IsRequired);

/// <summary>
/// Turns a choice "role X uses profile Y" into a binding that can be recorded, or refuses it. Nothing here picks a profile: a role is bound to the profile that was named for it (by
/// the request, else by the project's configuration) or it is not bound. A profile that does not exist or whose harness this build cannot run refuses the binding and says which;
/// so does, for a role that is needed, a model or reasoning the harness cannot honour now. No other profile, harness, model or reasoning is substituted and nothing is dropped.
/// </summary>
internal static class RoleBindingResolver
{
    /// <summary>
    /// The bindings a new task starts with, each the selection the task keeps: the Primary always; the Worker, reviewer and prover roles when a profile is named for them
    /// (in the request or the project's configuration), which starts nothing. A role the task cannot do without (<see cref="RoleRequirements.AtStart"/>) with no profile
    /// named anywhere is <c>missing_binding</c>. Whether a harness can launch a selection is not asked here (<see cref="RequireLaunchable"/>).
    /// </summary>
    public static IReadOnlyList<RoleSelection> SelectForStart(
        ResolvedProject project,
        IReadOnlyDictionary<RoleId, ProfileId> requested,
        ExecutionStrategy strategy,
        bool requireReview,
        bool requireProve)
    {
        var unbindable = requested.Keys.FirstOrDefault(role => BindableRoles.Find(role.Value) is null);

        if (unbindable is not null)
            throw new BindingRefusedException(ControllerErrorCodes.InvalidArgument, $"Role '{unbindable}' cannot be bound (known: {string.Join(", ", BindableRoles.All)}).");

        var required = RoleRequirements.AtStart(strategy, requireReview, requireProve);
        var selections = new List<RoleSelection>
        {
            new(Named(project, DirectPathRoles.Primary, Named(requested, DirectPathRoles.PrimaryRoleId) ?? project.Defaults.Primary.Id), IsRequired: true),
        };

        void Select(Role role, AgentProfileEntry? byDefault, string requiredBecause)
        {
            if ((Named(requested, role.Id) ?? byDefault?.Id) is { } selected)
                selections.Add(new RoleSelection(Named(project, role, selected), required.Contains(role.Id)));
            else if (required.Contains(role.Id))
                throw Missing(project, role, requiredBecause);
        }

        Select(DirectPathRoles.Worker, project.Defaults.Worker, $"--execution {ExecutionStrategyWords.DelegateExecution}");
        Select(DirectPathRoles.Reviewer, project.Defaults.Reviewer, "--require review");
        Select(DirectPathRoles.Prover, project.Defaults.Prover, "--require prove");

        return selections;
    }

    /// <summary>One role bound to one named profile of the project's catalog, which its harness can launch as written. Refuses with the reason.</summary>
    public static ResolvedRoleBinding Resolve(ResolvedProject project, Role role, ProfileId profile, IAgentRuntimeFactory factory)
    {
        var binding = Named(project, role, profile);
        RequireLaunchable(binding, factory);

        return binding;
    }

    /// <summary>Refuses a binding whose harness cannot honour its execution configuration now.</summary>
    public static void RequireLaunchable(ResolvedRoleBinding binding, IAgentRuntimeFactory factory)
    {
        var problems = factory.ValidateExecution(binding.Profile.Id, binding.Execution);

        if (problems.Count > 0)
        {
            throw new BindingRefusedException(
                ControllerErrorCodes.UnsupportedConfiguration,
                $"Profile '{binding.Profile.Id}' (for role '{binding.Role.Id}') cannot be launched as configured: {string.Join("; ", problems)}. Nothing was dropped or defaulted.");
        }
    }

    /// <summary>The binding of a role to a profile the project defines and this build has a harness for; whether it can be launched now is not asked.</summary>
    public static ResolvedRoleBinding Named(ResolvedProject project, Role role, ProfileId profile)
    {
        var entry = project.Catalog.Find(profile.Value)
            ?? throw new BindingRefusedException(
                ControllerErrorCodes.UnknownProfile,
                $"Profile '{profile}' does not exist. Role '{role.Id}' was to use it, and the project defines: {project.Catalog.KnownIds}. No other profile was used in its place.");

        if (!Harnesses.IsSupported(entry.Harness))
        {
            throw new BindingRefusedException(
                ControllerErrorCodes.UnsupportedHarness,
                $"Profile '{entry.Id}' (for role '{role.Id}') uses harness '{entry.Harness}', which this build cannot run (it runs: {string.Join(", ", Harnesses.Known.Where(Harnesses.IsSupported).Select(h => $"'{h}'"))}). No other harness was used in its place.");
        }

        return new ResolvedRoleBinding(role, entry);
    }

    private static ProfileId? Named(IReadOnlyDictionary<RoleId, ProfileId> requested, RoleId role) => requested.TryGetValue(role, out var profile) ? profile : null;

    private static BindingRefusedException Missing(ResolvedProject project, Role role, string because)
        => new(
            ControllerErrorCodes.MissingBinding,
            $"{because} needs the '{role.Id}' role bound, and no profile was named for it: the request names none and the project configuration '{project.ConfigPath}' has no 'roles.{role.Id}'. "
            + $"The role is never silently given another role's profile; name one (known: {project.Catalog.KnownIds}) and run again. Nothing was started.");
}
