using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Application.Direct;

// What an agent may write, and how the workspace is observed to judge it. Until implementation is permitted nothing is changed, except that a caller who selected
// a specification layout lets the Primary author the artifacts of its active change. Once it is permitted, the ordinary rules of execution apply.
public sealed partial class DirectPathRunner
{
    /// <summary>The workspace as it is now, with the specification artifacts listed beside it when the task has a layout.</summary>
    private Task<ImplementationState> ObserveAsync(DirectTaskDefinition definition, CancellationToken ct)
        => definition.Specification is { } layout
            ? ((IWorkspaceStateProvider)_workspace).CaptureWithSpecificationAsync(definition.WorkspacePath, layout, ct)
            : _workspace.CaptureAsync(definition.WorkspacePath, ct);

    /// <summary>
    /// What <paramref name="actor"/> may write while implementation is not permitted. It is nothing unless the caller selected a specification layout and the actor is
    /// a Primary that does its own work: never a Worker, never a Primary that must delegate, and nothing while new evidence holds the workspace as it was reported.
    /// </summary>
    private static WriteAuthority AuthorityBeforeImplementation(WorkflowTask task, DirectTaskDefinition definition, Actor actor)
        => definition.Specification is { } layout && !actor.IsWorker && !actor.MustDelegate && task.ActiveReclassification is null
            ? WriteAuthority.SpecificationAuthoring(layout, definition.Scope.ProtectedPaths)
            : WriteAuthority.None;

    /// <summary>
    /// The paths that changed while a pre-implementation stage is unsatisfied and that <paramref name="authority"/> does not cover, judged from the state the stretch
    /// began with. After a reclassification the workspace may legitimately hold provisional work from before it, so the reference is the state recorded when the
    /// reclassification was accepted: that state is preserved exactly, and any further change before the rerouted stage is approved is a violation.
    /// </summary>
    private static IReadOnlyList<string> StageViolationPaths(WorkflowTask task, WriteAuthority authority, ImplementationState baseline, ImplementationState current)
    {
        if (task.ActiveReclassification is { } active)
            return WorkspaceChanges.IsAt(current, active.Workspace, active.Specification) ? [] : ["(the workspace changed after the reclassification was accepted)"];

        return WorkspaceChanges.Beyond(authority, baseline, current);
    }

    /// <summary>
    /// Whether nothing was implemented under the current semantics: the workspace is exactly what an earlier revision of them recorded, or, when none ever recorded an
    /// implementation, exactly what this stretch of work began with. For a task with a specification layout and a stage before implementation (WHAT, HOW or the
    /// Proof Contract), what authoring may write is planning and does not count either, as long as no implementation was ever recorded.
    /// </summary>
    private static bool IsUnimplemented(WorkflowTask task, DirectTaskDefinition definition, ImplementationState baseline, ImplementationState current)
    {
        if (task.LatestImplementationOfEarlierSemantics is { } earlier)
            return WorkspaceChanges.IsAt(current, earlier);

        if (!WorkspaceChanges.Any(baseline, current))
            return true;

        var plannedFirst = task.IsProveRequired || task.LatestWhatGate is not null || task.LatestHowGate is not null;

        return plannedFirst
               && definition.Specification is { } layout
               && WorkspaceChanges.Beyond(WriteAuthority.SpecificationAuthoring(layout, definition.Scope.ProtectedPaths), baseline, current).Count == 0;
    }
}
