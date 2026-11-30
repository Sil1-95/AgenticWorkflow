using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Execution;

/// <summary>
/// The one thing an agent can read of the workflow's own state: the durable context of the task its session works on (<see cref="TaskContextView"/>) and what the
/// session itself is, in pages (<see cref="TaskContextPages"/>). It takes no task or run identifier, so no other task can be named; it reads, and it decides and
/// approves nothing. Every managed session has it.
/// </summary>
public static class AgentTaskContextReader
{
    public const string ToolName = "read_task_context";
}

/// <summary>
/// What a runtime is asked about <see cref="AgentTaskContextReader"/>, without which no session is started or sent anything. The context a session is given is a
/// copy for it to read, replaced before each of its turns and gone with the session: the task's history stays the only record.
/// </summary>
public interface IAgentTaskContextAccess
{
    /// <summary>Whether a session of <paramref name="profile"/> started for <paramref name="purpose"/> can read its task context.</summary>
    bool CanReadTaskContext(ProfileId profile, AgentSessionPurpose purpose);

    /// <summary>Gives <paramref name="session"/> the task context as it now is, for it to read until the next one is given.</summary>
    Task PublishTaskContextAsync(AgentSessionId session, TaskContextView context, CancellationToken cancellationToken);
}
