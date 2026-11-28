namespace AgenticWorkflow.Core.Roles;

/// <summary>
/// The role names Core itself must be able to refer to, because replay rules depend on them: a review came from the explicitly bound reviewer, and execution is
/// delegated from the Primary to the bound Worker. Which capabilities a role requires and which profile fills it are decisions made outside Core. A bound role
/// is a selection ("if this role materializes, this is its profile"); only the Primary always materializes.
/// </summary>
public static class WellKnownRoles
{
    /// <summary>The Primary: the continuous session that receives the task and owns it. It may perform execution itself.</summary>
    public static RoleId Primary { get; } = new("primary");

    /// <summary>The Worker: a separate execution session, materialized only when execution is delegated.</summary>
    public static RoleId Worker { get; } = new("worker");

    /// <summary>The independent reviewer of a verified implementation. Never implicitly the Primary or the Worker: it is bound explicitly or it is unbound.</summary>
    public static RoleId Reviewer { get; } = new("reviewer");

    /// <summary>The independent prover of a Proof Contract. Never implicitly the Primary, the Worker or the reviewer: it is bound explicitly or it is unbound.</summary>
    public static RoleId Prover { get; } = new("prover");
}
