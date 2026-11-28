using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Execution;

/// <summary>
/// Optional capability of an <see cref="IAgentRuntime"/> (the same pattern as <see cref="IAgentSignalSource"/>): it can stop a session from changing the project
/// BEFORE a modification happens. While a session is locked, its harness refuses every tool that can modify anything, including one a person would otherwise be
/// asked to permit; reading, searching, read-only Git, the project's configured checks and the workflow's own tools stay available.
/// <para>
/// The controller decides when implementation is permitted, from the task's authoritative state; the runtime only enforces what it is told. A runtime without
/// this capability cannot run a task whose implementation must wait for a Proof Contract.
/// </para>
/// </summary>
public interface IImplementationGuard
{
    /// <summary>True when sessions launched for <paramref name="profile"/> and <paramref name="purpose"/> can be locked.</summary>
    bool CanGuard(ProfileId profile, AgentSessionPurpose purpose);

    /// <summary>
    /// Locks or unlocks <paramref name="session"/> for the turns sent after this returns. Throws <see cref="AgentRuntimeException"/> when the session cannot be
    /// locked, so that no turn is ever sent on the assumption of a lock that is not in place.
    /// </summary>
    Task SetImplementationLockedAsync(AgentSessionId session, bool locked, CancellationToken cancellationToken = default);
}
