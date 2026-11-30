using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Direct;

// What a conversation is told, and how it is sent. A message is always projected from the state as it stands (ContextProjection), under the write authority its
// turn is enforced by. Nothing is assumed about what a conversation still holds, whether it is new, resumed, compacted or replaced: every message says where the
// task stands and that its meaning and its work are read from the durable task context, and neither history is ever replayed into it. Their length therefore
// decides nothing here.
public sealed partial class DirectPathRunner
{
    private ContextReader ReaderFor(WorkflowTask task, DirectTaskDefinition definition, Actor actor)
        => new(actor.Purpose, actor.Profile, AuthorityFor(task, definition, actor), CanSignal(actor), actor.MustDelegate);

    /// <summary>A reviewer or prover as a reader: it writes nothing and works for nobody.</summary>
    /// <param name="changedPaths">The paths that differ from the state the current stretch of work began with.</param>
    private static ContextReader JudgeFor(ProfileId profile, AgentSessionPurpose purpose, IReadOnlyList<string> changedPaths)
        => new(purpose, profile, WriteAuthority.None, JudgedPaths: changedPaths);

    /// <summary>The context <paramref name="actor"/> is given to take up the task (<see cref="ContextProjection.Complete"/>), over the workspace as it is now.</summary>
    /// <param name="baseline">The state the current stretch of work began with.</param>
    private async Task<ContextPacket> ContextAsync(RunState run, DirectTaskDefinition definition, Actor actor, ImplementationState baseline, CancellationToken ct)
    {
        var current = await ObserveAsync(run, definition, ct).ConfigureAwait(false);
        var task = run.Snapshot!.Task;

        return ContextProjection.Complete(task, definition, ReaderFor(task, definition, actor), WorkspaceChanges.Between(baseline, current));
    }

    /// <summary><paramref name="message"/>, which says what is new, followed by where the task stands and what <paramref name="actor"/> is there to do.</summary>
    private string FollowUp(RunState run, DirectTaskDefinition definition, Actor actor, string message)
        => FollowUp(run, definition, ReaderFor(run.Snapshot!.Task, definition, actor), message);

    private static string FollowUp(RunState run, DirectTaskDefinition definition, ContextReader reader, string message)
    {
        var context = ContextProjection.Current(run.Snapshot!.Task, definition, reader);

        return $"{message}{Environment.NewLine}{Environment.NewLine}{ContextRenderer.Render(context)}";
    }

    /// <summary>
    /// A conversation is working context and holds nothing the work depends on, which is true only of one that can read the durable task context. So a session
    /// that cannot is neither started, resumed nor sent anything, from its first turn on.
    /// </summary>
    private IAgentTaskContextAccess RequireTaskContext(RunState run, ProfileId profile, AgentSessionPurpose purpose)
    {
        if (_taskContext is { } access && access.CanReadTaskContext(profile, purpose))
            return access;

        throw new RunStop(
            DirectRunStatus.Rejected,
            $"task_context_unavailable: this runtime cannot let profile '{profile}' read the durable task context, which every managed session needs, so nothing was started or sent",
            run.Snapshot);
    }

    /// <summary>The one way a turn is sent: the session is first given the task context as it now is for its role, to read during that turn.</summary>
    private async Task<AgentTurnNumber> SendAsync(RunState run, DirectTaskDefinition definition, AgentSessionId session, ContextReader reader, string message, CancellationToken ct)
    {
        var access = RequireTaskContext(run, reader.Profile, reader.Role);

        run.Phase = Phases.Sending;
        await access.PublishTaskContextAsync(session, TaskContextProjector.ForSession(run.Snapshot!.Task, definition, reader), ct).ConfigureAwait(false);

        return await _runtime.SendTurnAsync(session, message, ct).ConfigureAwait(false);
    }
}
