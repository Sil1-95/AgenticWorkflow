using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Application.Direct;

// What an agent may write, and how the workspace is observed to judge it. Until implementation is permitted nothing is changed, except that the Primary of a task
// with a specification layout writes the files of its active change. Once the WHAT is approved those files that state it, and current truth, are the controller's,
// and once the HOW is approved so is the change's design. Everything else follows the ordinary rules of execution. A harness refuses what it can while a turn runs; what the turn changed is judged again afterwards.
public sealed partial class DirectPathRunner
{
    /// <summary>The workspace as it is now, with the specification artifacts listed beside it when the task has a layout in force.</summary>
    private Task<ImplementationState> ObserveAsync(RunState run, DirectTaskDefinition definition, CancellationToken ct)
        => ObserveAsync(definition.WorkspacePath, definition.SpecificationFor(run.Snapshot!.Task), ct);

    private Task<ImplementationState> ObserveAsync(string workspacePath, SpecificationLayout? layout, CancellationToken ct)
        => layout is not null
            ? ((IWorkspaceStateProvider)_workspace).CaptureWithSpecificationAsync(workspacePath, layout, ct)
            : _workspace.CaptureAsync(workspacePath, ct);

    /// <summary>
    /// What <paramref name="actor"/> may write in the turn about to be sent. While a required Proof Contract is missing the project is held still, commands
    /// included; while a stage is unapproved, or for a Primary that must delegate, only the files that may be written are fenced.
    /// </summary>
    private static WriteAuthority AuthorityFor(WorkflowTask task, DirectTaskDefinition definition, Actor actor)
    {
        if (!actor.IsWorker && task.IsProofContractMissing)
            return AuthorityBeforeImplementation(task, definition, actor).Awaiting(AwaitedStageOf(task));

        if (!actor.IsWorker && (!task.MayImplement || actor.MustDelegate))
            return AuthorityBeforeImplementation(task, definition, actor).AllowingCommands();

        return definition.SpecificationFor(task) is { } layout
            ? WriteAuthority.ImplementationKeepingSpecification(layout, SpecificationLayout.ApprovedBy(task))
            : WriteAuthority.Implementation;
    }

    /// <summary>
    /// What <paramref name="actor"/> may write while implementation is not permitted to it. It is nothing unless the task has a specification layout in force and
    /// the actor is a Primary, and nothing while new evidence holds the workspace as it was reported and no stage is left to be written.
    /// </summary>
    private static WriteAuthority AuthorityBeforeImplementation(WorkflowTask task, DirectTaskDefinition definition, Actor actor)
        => definition.SpecificationFor(task) is { } layout && !actor.IsWorker && !(task.ActiveReclassification is not null && task.MayImplement)
            ? WriteAuthority.SpecificationAuthoring(layout, definition.Scope.ProtectedPaths, SpecificationLayout.ApprovedBy(task))
            : WriteAuthority.None;

    /// <summary>The stage <paramref name="task"/> needs approved next, in the order its stages come, or none.</summary>
    private static AwaitedStage AwaitedStageOf(WorkflowTask task)
        => (task.WhatSatisfied, task.HowSatisfied) switch
        {
            (false, _) => AwaitedStage.What,
            (true, false) => AwaitedStage.How,
            (true, true) => AwaitedStage.None,
        };

    /// <summary>Anything the active change's own files may hold once they are in force: what planning writes, which is never implementation.</summary>
    private static WriteAuthority Planning(WorkflowTask task, DirectTaskDefinition definition)
        => definition.SpecificationFor(task) is { } layout
            ? WriteAuthority.SpecificationAuthoring(layout, definition.Scope.ProtectedPaths)
            : WriteAuthority.None;

    /// <summary>
    /// The paths that changed while a pre-implementation stage is unsatisfied and that may not have. A turn is held to <paramref name="authority"/> from the state
    /// it began with, and the stretch to the change's own files from the state it began with. After a reclassification the workspace may legitimately hold
    /// provisional work from before it: while the specification files are as they were when it was accepted, that exact state is preserved; once they are being
    /// revised, each turn is judged from its own start.
    /// </summary>
    private static IReadOnlyList<string> StageViolationPaths(WorkflowTask task, DirectTaskDefinition definition, WriteAuthority authority, ImplementationState untouched, ImplementationState turnStart, ImplementationState current)
    {
        var active = task.ActiveReclassification;
        var specified = definition.SpecificationFor(task) is not null;

        if (active is not null && (!specified || current.SpecificationIdentity == active.Specification))
            return WorkspaceChanges.IsAt(current, active.Workspace, active.Specification) ? [] : ["(the workspace changed after the reclassification was accepted)"];

        if (!specified)
            return WorkspaceChanges.Beyond(authority, untouched, current);

        var changed = new SortedSet<string>(WorkspaceChanges.Beyond(authority, turnStart, current), StringComparer.Ordinal);

        if (active is null)
            changed.UnionWith(WorkspaceChanges.Beyond(Planning(task, definition), untouched, current));

        return [.. changed];
    }

    /// <summary>
    /// Judges what a turn changed against what it was allowed to, whether or not it also signalled anything: controller-owned specification files while
    /// implementing, the stage's rule while a stage is unapproved, a Primary that must delegate, and the project held still for a Proof Contract. Nothing is
    /// reverted or recorded as implemented. Null when the turn stayed within it.
    /// </summary>
    private async Task<DirectRunResult?> TryRefuseUnauthorizedChangesAsync(
        RunState run,
        DirectTaskDefinition definition,
        Actor actor,
        WriteAuthority authority,
        ImplementationState untouched,
        ImplementationState turnStart,
        AgentSessionId session,
        int turn,
        CancellationToken ct)
    {
        var task = run.Snapshot!.Task;
        var current = await ObserveAsync(run, definition, ct).ConfigureAwait(false);
        DirectRunStatus status;
        string reason;

        if (authority.IsImplementation)
        {
            var changed = WorkspaceChanges.Beyond(authority, turnStart, current);

            if (changed.Count == 0)
                return null;

            status = DirectRunStatus.SpecificationViolation;
            reason = $"specification_violation: {authority.Approved.ControllerOwnedFiles()} are controller-owned, and the agent changed them ({ListPaths(changed)}). Nothing was recorded as implemented and nothing was reverted";
        }
        else if (!task.MayImplement)
        {
            var changed = StageViolationPaths(task, definition, authority, untouched, turnStart, current);

            if (changed.Count == 0)
                return null;

            var stage = task.WhatSatisfied ? ProposalStage.How : ProposalStage.What;
            status = stage.Violation;
            reason = WorkBeforeApprovalReason(stage, changed);
        }
        else if (actor.MustDelegate)
        {
            // What the Primary planned in its change's own files is not its work; anything else since it began is.
            var changed = new SortedSet<string>(WorkspaceChanges.Beyond(authority, turnStart, current), StringComparer.Ordinal);
            changed.UnionWith(WorkspaceChanges.Beyond(Planning(task, definition), untouched, current));

            if (changed.Count == 0)
                return null;

            status = DirectRunStatus.ExecutionStrategyViolation;
            reason = $"primary_changed_workspace: the task's execution strategy is 'delegate execution', so only a Worker implements, and the Primary changed the workspace ({ListPaths([.. changed])})";
        }
        else
        {
            var changed = WorkspaceChanges.Beyond(authority, turnStart, current);

            if (changed.Count == 0)
                return null;

            status = DirectRunStatus.ProofContractMissing;
            reason = $"work_before_proof_contract: formal PROVE is required and the project was changed before its Proof Contract was bound ({ListPaths(changed)}). Nothing was recorded as implemented and nothing was reverted";
        }

        run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));

        return Build(run, status, reason, run.Snapshot);
    }

    /// <summary>
    /// Whether nothing was implemented under the current semantics: the workspace is exactly what an earlier revision of them recorded, or, when none ever recorded an
    /// implementation, exactly what this stretch of work began with. For a task with a specification layout and a stage before implementation (WHAT, HOW or the
    /// Proof Contract), what planning may write does not count either, as long as no implementation was ever recorded.
    /// </summary>
    private static bool IsUnimplemented(WorkflowTask task, DirectTaskDefinition definition, ImplementationState baseline, ImplementationState current)
    {
        if (task.LatestImplementationOfEarlierSemantics is { } earlier)
            return WorkspaceChanges.IsAt(current, earlier);

        if (!WorkspaceChanges.Any(baseline, current))
            return true;

        var plannedFirst = task.IsProveRequired || task.LatestWhatGate is not null || task.LatestHowGate is not null;

        return plannedFirst
               && definition.SpecificationFor(task) is not null
               && WorkspaceChanges.Beyond(Planning(task, definition), baseline, current).Count == 0;
    }
}
