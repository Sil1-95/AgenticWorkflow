using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Application.Execution;

/// <summary>
/// A turn of a task with specification files in force that was sent and has not been judged: the workspace as it was before it, and whether the approved WHAT was
/// then the controller's. A turn can be interrupted before it is judged, so this is kept until it has been, whichever process that is.
/// </summary>
public sealed record UnjudgedTurn
{
    /// <param name="before">The workspace before the turn, with the specification files listed.</param>
    /// <param name="keepsApprovedWhat">True when a WHAT was approved, so that its files were the controller's like current truth.</param>
    public UnjudgedTurn(ImplementationState before, bool keepsApprovedWhat)
    {
        ArgumentNullException.ThrowIfNull(before);

        if (before.Specification?.Layout.ActiveChange is null)
            throw new ArgumentException("A turn is only kept where the specification files of a change were listed before it.", nameof(before));

        Before = before;
        KeepsApprovedWhat = keepsApprovedWhat;
    }

    public ImplementationState Before { get; }

    public bool KeepsApprovedWhat { get; }

    /// <summary>The layout <see cref="Before"/> was listed under, which is what <see cref="ControllerOwnedChanges"/> is asked about.</summary>
    public SpecificationLayout Layout => Before.Specification!.Layout;

    /// <summary>
    /// Why this cannot be the turn a task left unjudged, or null when it can be: it must have been listed under the layout in force for the task, and it must say
    /// the approved WHAT was the controller's exactly when the task has one approved. Neither changes while a turn is unjudged, so a kept turn that disagrees is
    /// trusted for neither what to compare nor what was the controller's.
    /// </summary>
    /// <param name="inForce">The task's specification layout.</param>
    /// <param name="whatApproved">Whether the task has an approved WHAT.</param>
    public string? DisagreementWith(SpecificationLayout inForce, bool whatApproved)
    {
        ArgumentNullException.ThrowIfNull(inForce);

        if (!WorkspaceChanges.ListsSelection(Before, inForce))
            return $"it lists the change '{Layout.ActiveChange}' under '{Layout.Root}', and the task's is '{inForce.ActiveChange}' under '{inForce.Root}'";

        if (KeepsApprovedWhat == whatApproved)
            return null;

        return whatApproved
            ? "it says no approved WHAT was controller-owned, and the task has an approved WHAT"
            : "it says an approved WHAT was controller-owned, and the task has none";
    }

    /// <summary>The controller-owned files that differ in <paramref name="current"/>: current truth, and the approved WHAT where it was the controller's.</summary>
    public IReadOnlyList<string> ControllerOwnedChanges(ImplementationState current)
        => WorkspaceChanges.Between(Before, current)
            .Where(path => KeepsApprovedWhat ? Layout.IsApprovedWhatOrCurrentTruth(path) : Layout.IsCurrentTruth(path))
            .ToList();
}

/// <summary>Where the controller keeps a task's unjudged turn across processes. There is at most one: no further turn is sent while one cannot be settled.</summary>
public interface IUnjudgedTurnStore
{
    /// <summary>Durably keeps <paramref name="turn"/> for <paramref name="task"/>, replacing any other. Throws when it could not be kept.</summary>
    Task SaveAsync(TaskId task, UnjudgedTurn turn, CancellationToken cancellationToken = default);

    /// <summary>The kept turn of <paramref name="task"/>, or null when none is. Throws when one is kept and cannot be trusted.</summary>
    Task<UnjudgedTurn?> FindAsync(TaskId task, CancellationToken cancellationToken = default);

    /// <summary>Forgets the kept turn of <paramref name="task"/>, which has been judged. Throws when it could not be forgotten.</summary>
    Task ClearAsync(TaskId task, CancellationToken cancellationToken = default);
}
