using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Trust;

/// <summary>
/// The condition on everything one task runs, asked again at the moment of running it: the commands it recorded are still trusted. The preflight refuses a task that is
/// not; this stops one whose trust is withdrawn while it works. The run then ends as it does when the runtime cannot carry on.
/// </summary>
internal sealed class TaskCommandAuthorization(ICommandTrust trust, RunSettings settings)
{
    private readonly CommandPolicy _policy = CommandPolicy.Of(settings);

    public void Require()
    {
        if (!trust.StatusOf(settings.Workspace, _policy).Permits)
            throw new AgentRuntimeException(CommandTrustRequirements.StoppedMessage);
    }
}

/// <summary>No session is started, and no turn is sent, for a task whose commands are not trusted. Waiting for a turn and stopping a session run nothing new.</summary>
internal sealed class TrustedAgentRuntime(IAgentRuntime inner, TaskCommandAuthorization authorization) : IAgentRuntime
{
    public Task<AgentSessionId> StartSessionAsync(AgentSessionRequest request, CancellationToken cancellationToken = default)
    {
        authorization.Require();

        return inner.StartSessionAsync(request, cancellationToken);
    }

    public Task<AgentTurnNumber> SendTurnAsync(AgentSessionId session, string prompt, CancellationToken cancellationToken = default)
    {
        authorization.Require();

        return inner.SendTurnAsync(session, prompt, cancellationToken);
    }

    public Task<AgentTurnOutcome> WaitForTurnAsync(AgentSessionId session, AgentTurnNumber turn, TimeSpan timeout, CancellationToken cancellationToken = default)
        => inner.WaitForTurnAsync(session, turn, timeout, cancellationToken);

    public Task StopSessionAsync(AgentSessionId session, CancellationToken cancellationToken = default)
        => inner.StopSessionAsync(session, cancellationToken);
}

/// <summary>No conversation is resumed for a task whose commands are not trusted.</summary>
internal sealed class TrustedConversationRuntime(IAgentConversationRuntime inner, TaskCommandAuthorization authorization) : IAgentConversationRuntime
{
    public bool CanResume(ProfileId profile) => inner.CanResume(profile);

    public bool CanResume(ProfileId profile, AgentSessionPurpose purpose) => inner.CanResume(profile, purpose);

    public AgentConversationRef? ConversationOf(AgentSessionId session) => inner.ConversationOf(session);

    public Task<AgentSessionId> ResumeSessionAsync(AgentSessionRequest request, AgentConversationRef conversation, CancellationToken cancellationToken = default)
    {
        authorization.Require();

        return inner.ResumeSessionAsync(request, conversation, cancellationToken);
    }
}

/// <summary>No check is run for a task whose commands are not trusted.</summary>
internal sealed class TrustedVerificationRunner(IVerificationRunner inner, TaskCommandAuthorization authorization) : IVerificationRunner
{
    public Task<CheckExecution> RunAsync(string workspacePath, VerificationCheckSpec check, CancellationToken cancellationToken = default)
    {
        authorization.Require();

        return inner.RunAsync(workspacePath, check, cancellationToken);
    }
}
