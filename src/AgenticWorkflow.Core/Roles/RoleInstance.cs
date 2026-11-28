namespace AgenticWorkflow.Core.Roles;

/// <summary>
/// A native agent conversation that successfully became the instance of one of the task's roles, under the profile the role was bound to. From the first one
/// on, the role is materialized and its binding is fixed. A profile that was only selected, or whose launch was attempted and failed, has none.
/// </summary>
public sealed record RoleInstance
{
    public const int MaxSessionLength = 200;

    public RoleInstance(RoleId role, ProfileId profile, string session)
    {
        Role = Guard.NotNull(role, nameof(role));
        Profile = Guard.NotNull(profile, nameof(profile));
        Session = ExecutionDelegation.Bounded(session, MaxSessionLength, nameof(session));
    }

    public RoleId Role { get; }

    public ProfileId Profile { get; }

    /// <summary>What identifies the conversation: its native reference, or the runtime's session id where the harness has no reference. Opaque.</summary>
    public string Session { get; }
}

/// <summary>Who replaced an existing role binding. Only a person does: no agent signal and no automatic rule replaces one.</summary>
public enum BindingChangeOrigin
{
    Human,
}
