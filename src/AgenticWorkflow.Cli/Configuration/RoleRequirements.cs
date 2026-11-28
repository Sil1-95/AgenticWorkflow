using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Configuration;

/// <summary>
/// The roles a task cannot go on without. Only these are held to being launchable before work starts or resumes; every other selected profile is a capability that is
/// checked when a session of it is first wanted. A binding existing, a role being required and a session existing are three different things.
/// </summary>
internal static class RoleRequirements
{
    /// <summary>
    /// What starting a task needs: the Primary, which always starts; the Worker where the strategy requires delegated execution; the reviewer or prover the person
    /// required.
    /// </summary>
    public static IReadOnlySet<RoleId> AtStart(ExecutionStrategy strategy, bool requireReview = false, bool requireProve = false)
    {
        var required = new HashSet<RoleId> { DirectPathRoles.PrimaryRoleId };

        if (!strategy.PrimaryMayExecute())
            required.Add(DirectPathRoles.WorkerRoleId);

        if (requireReview)
            required.Add(DirectPathRoles.ReviewerRoleId);

        if (requireProve)
            required.Add(DirectPathRoles.ProverRoleId);

        return required;
    }

    /// <summary>What continuing <paramref name="task"/> needs: what starting it did, the Worker whose delegation is active, and a judge that is due now.</summary>
    public static IReadOnlySet<RoleId> ToContinue(WorkflowTask task)
    {
        var required = new HashSet<RoleId>(AtStart(task.ExecutionStrategy, task.ReviewRequired, task.ProveRequired));

        if (task.ActiveDelegation is not null)
            required.Add(DirectPathRoles.WorkerRoleId);

        if (task.IsReviewDue)
            required.Add(DirectPathRoles.ReviewerRoleId);

        if (task.IsProveDue)
            required.Add(DirectPathRoles.ProverRoleId);

        return required;
    }
}
