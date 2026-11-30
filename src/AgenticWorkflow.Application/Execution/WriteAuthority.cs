using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Application.Execution;

/// <summary>A stage whose approval a task still waits for: it comes before anything else that holds the task's project still.</summary>
public enum AwaitedStage
{
    None,
    What,
    How,
}

/// <summary>
/// What a managed agent may change in the workspace. The controller decides it, from the task's authoritative state and what its caller explicitly selected; a
/// harness and the comparison made after a turn (<see cref="WorkspaceChanges"/>) only apply it. A file's name or place never grants anything by itself: it counts
/// only inside an authority that was given.
/// </summary>
public sealed class WriteAuthority
{
    private readonly WorkspaceScope _excluded;

    private WriteAuthority(
        bool isImplementation,
        SpecificationLayout? authoring,
        SpecificationLayout? frozen,
        ApprovedSpecification approved,
        WorkspaceScope excluded,
        bool restrictsCommands,
        AwaitedStage awaited = AwaitedStage.None)
    {
        IsImplementation = isImplementation;
        Authoring = authoring;
        Frozen = frozen;
        Approved = approved;
        RestrictsCommands = restrictsCommands;
        Awaited = awaited;
        _excluded = excluded;
    }

    /// <summary>No change at all.</summary>
    public static WriteAuthority None { get; } = new(false, null, null, ApprovedSpecification.Nothing, new WorkspaceScope(), restrictsCommands: true);

    /// <summary>Implementation is permitted: what may change is decided by the rules of execution (the task's scope and the harness's tool policy), which this does not narrow.</summary>
    public static WriteAuthority Implementation { get; } = new(true, null, null, ApprovedSpecification.Nothing, new WorkspaceScope(), restrictsCommands: false);

    /// <summary>
    /// Implementation is permitted as under <see cref="Implementation"/>, except that current truth and those files of <paramref name="layout"/>'s active change
    /// that <paramref name="approved"/> covers are controller-owned: what a person approved, and what it is relative to, stays as it is.
    /// </summary>
    public static WriteAuthority ImplementationKeepingSpecification(SpecificationLayout layout, ApprovedSpecification approved)
    {
        RequireActiveChange(layout);

        return new WriteAuthority(true, null, layout, approved, new WorkspaceScope(), restrictsCommands: false);
    }

    /// <summary>
    /// Only the artifacts of <paramref name="layout"/>'s active change may be created, changed or deleted. Current truth, every other change and everything else
    /// stay as they are.
    /// </summary>
    /// <param name="layout">Names the specification artifacts and the one active change.</param>
    /// <param name="protectedPaths">The task's protected paths (as in <see cref="WorkspaceScope"/>), which stay protected even among those artifacts.</param>
    /// <param name="approved">What of the change a person has approved, which may then no longer be written: its WHAT, its design, or both.</param>
    public static WriteAuthority SpecificationAuthoring(
        SpecificationLayout layout,
        IEnumerable<string>? protectedPaths = null,
        ApprovedSpecification approved = ApprovedSpecification.Nothing)
    {
        RequireActiveChange(layout);

        var frozen = approved == ApprovedSpecification.Nothing ? null : layout;

        return new WriteAuthority(false, layout, frozen, approved, new WorkspaceScope(protectedPaths: protectedPaths), restrictsCommands: true);
    }

    public bool IsImplementation { get; }

    /// <summary>True when nothing is narrowed here: implementation with no controller-owned specification files.</summary>
    public bool IsUnrestricted => IsImplementation && Frozen is null;

    /// <summary>The layout whose active change may be authored, or null unless this is specification-authoring authority.</summary>
    public SpecificationLayout? Authoring { get; }

    /// <summary>The layout whose approved files and current truth are controller-owned under this authority, or null when none are.</summary>
    public SpecificationLayout? Frozen { get; }

    /// <summary>What of that layout's active change is approved and therefore controller-owned.</summary>
    public ApprovedSpecification Approved { get; }

    /// <summary>
    /// Whether the agent's commands are narrowed to inspection and the configured checks as well as its file writes. True for a lock that holds the project still;
    /// false where only the files that may be written are fenced.
    /// </summary>
    public bool RestrictsCommands { get; }

    /// <summary>What stays protected under specification authoring besides everything that is no artifact of the active change.</summary>
    public IReadOnlyList<string> ProtectedPaths => _excluded.ProtectedPaths;

    /// <summary>The stage that still awaits approval under this authority, so that a refusal can name what comes next. It neither permits nor refuses anything.</summary>
    public AwaitedStage Awaited { get; }

    /// <summary>The same permissions over files, without narrowing the agent's commands: what a turn changed is still judged against them afterwards.</summary>
    public WriteAuthority AllowingCommands()
        => RestrictsCommands ? new WriteAuthority(IsImplementation, Authoring, Frozen, Approved, _excluded, restrictsCommands: false, Awaited) : this;

    /// <summary>The same permissions, for a task that still waits for <paramref name="stage"/> to be approved.</summary>
    public WriteAuthority Awaiting(AwaitedStage stage)
        => stage == Awaited ? this : new WriteAuthority(IsImplementation, Authoring, Frozen, Approved, _excluded, RestrictsCommands, stage);

    /// <summary>
    /// Whether the file at <paramref name="relativePath"/> (workspace-relative, '/'-separated) may be created, changed or deleted. It judges the name only: that the
    /// name leads to that very file is for whoever looks at the file system to establish.
    /// </summary>
    public bool Permits(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        if (Frozen?.IsControllerOwned(relativePath, Approved) == true)
            return false;

        return IsImplementation
               || (Authoring?.Classify(relativePath) is SpecificationArtifactRole.ChangeProposal
                       or SpecificationArtifactRole.ChangeWhat
                       or SpecificationArtifactRole.ChangeHow
                       or SpecificationArtifactRole.ChangeTasks
                       or SpecificationArtifactRole.ChangeMetadata
                   && _excluded.Evaluate([relativePath]).Count == 0);
    }

    private static void RequireActiveChange(SpecificationLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        if (layout.ActiveChange is null)
            throw new ArgumentException("Specification authority needs an explicit active change.", nameof(layout));
    }
}
