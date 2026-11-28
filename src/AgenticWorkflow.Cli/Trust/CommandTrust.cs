using AgenticWorkflow.Cli.Configuration;

namespace AgenticWorkflow.Cli.Trust;

/// <summary>Where a project's command policy stands on this machine.</summary>
internal enum CommandTrustState
{
    /// <summary>The policy gives nothing to run or approve.</summary>
    NotRequired,

    /// <summary>A person trusted exactly this policy for this workspace.</summary>
    Trusted,

    /// <summary>Nothing of this workspace is trusted.</summary>
    Untrusted,

    /// <summary>A person trusted this workspace's commands before, and these are others.</summary>
    Changed,
}

/// <param name="Problem">Why nothing can be trusted here (the state root lies in the project, the record cannot be used); null when there is no such reason.</param>
internal sealed record CommandTrustStatus(CommandTrustState State, string? Problem = null)
{
    /// <summary>True when the policy's commands may be run and approved.</summary>
    public bool Permits => State is CommandTrustState.Trusted or CommandTrustState.NotRequired;
}

/// <summary>
/// A person's local decision that a project's commands may run on this machine, kept outside every project. It is not workflow state: no task, event or gate records it, and
/// no agent has an operation that changes it.
/// </summary>
internal interface ICommandTrust
{
    /// <summary>Where <paramref name="policy"/> stands for <paramref name="workspace"/>. Anything that cannot be established is not trusted.</summary>
    CommandTrustStatus StatusOf(string workspace, CommandPolicy policy);

    /// <summary>Records that a person trusts exactly <paramref name="policy"/> for <paramref name="workspace"/>; what was trusted before stays trusted.</summary>
    void Approve(string workspace, CommandPolicy policy);

    /// <summary>Withdraws every approval of <paramref name="workspace"/>; the number withdrawn.</summary>
    int Revoke(string workspace);
}

/// <summary>Work was refused because the commands it would run or approve are not trusted. Nothing was run or recorded.</summary>
internal sealed class CommandsNotTrustedException(string message) : ConfigurationException(message);

internal static class CommandTrustRequirements
{
    /// <summary>What an agent run is told when it is stopped for this reason.</summary>
    public const string StoppedMessage = "The project's configured commands have not been trusted by the user.";

    /// <summary>Refuses a new task whose project defines commands nobody trusted here.</summary>
    public static void RequireForNewTask(this ICommandTrust trust, string workspace, CommandPolicy policy)
    {
        var status = trust.StatusOf(workspace, policy);

        if (status.Permits)
            return;

        var changed = status.State == CommandTrustState.Changed ? "\nThey changed since they were last trusted." : string.Empty;

        throw new CommandsNotTrustedException(
            $"This project defines commands or command permissions that have not been trusted on this machine.{changed}{Reason(status)}\n\n"
            + $"Review and trust them in the project settings or with:\n{TrustCommand(workspace)}");
    }

    /// <summary>Refuses to continue a task whose recorded commands are not trusted (any more), before anything is recorded or started.</summary>
    public static void RequireForTask(this ICommandTrust trust, string workspace, CommandPolicy recorded)
    {
        var status = trust.StatusOf(workspace, recorded);

        if (status.Permits)
            return;

        throw new CommandsNotTrustedException(
            $"This task works with project commands or command permissions that are not trusted on this machine, so nothing was run.{Reason(status)}\n\n"
            + $"Review and trust them in the project settings or with:\n{TrustCommand(workspace)}\n"
            + "That trusts the project's commands as configured now; it covers this task only if they are the ones the task started with.");
    }

    private static string Reason(CommandTrustStatus status) => status.Problem is { } problem ? $"\n{problem}" : string.Empty;

    private static string TrustCommand(string workspace) => $"aw project trust-commands --workspace \"{workspace}\"";
}
