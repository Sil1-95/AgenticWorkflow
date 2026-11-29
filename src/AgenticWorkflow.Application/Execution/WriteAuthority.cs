using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Application.Execution;

/// <summary>
/// What a managed agent may change in the workspace. The controller decides it, from the task's authoritative state and what its caller explicitly selected; a
/// harness and the comparison made after a turn (<see cref="WorkspaceChanges"/>) only apply it. A file's name or place never grants anything by itself: it counts
/// only inside an authority that was given.
/// </summary>
public sealed class WriteAuthority
{
    private readonly WorkspaceScope _excluded;

    private WriteAuthority(bool isImplementation, SpecificationLayout? authoring, SpecificationLayout? frozen, WorkspaceScope excluded, bool restrictsCommands)
    {
        IsImplementation = isImplementation;
        Authoring = authoring;
        Frozen = frozen;
        RestrictsCommands = restrictsCommands;
        _excluded = excluded;
    }

    /// <summary>No change at all.</summary>
    public static WriteAuthority None { get; } = new(false, null, null, new WorkspaceScope(), restrictsCommands: true);

    /// <summary>Implementation is permitted: what may change is decided by the rules of execution (the task's scope and the harness's tool policy), which this does not narrow.</summary>
    public static WriteAuthority Implementation { get; } = new(true, null, null, new WorkspaceScope(), restrictsCommands: false);

    /// <summary>
    /// Implementation is permitted as under <see cref="Implementation"/>, except that current truth and the proposal, specifications and metadata of
    /// <paramref name="layout"/>'s active change are controller-owned: what a person approved, and what it is relative to, stays as it is.
    /// </summary>
    public static WriteAuthority ImplementationKeepingSpecification(SpecificationLayout layout)
    {
        RequireActiveChange(layout);

        return new WriteAuthority(true, null, layout, new WorkspaceScope(), restrictsCommands: false);
    }

    /// <summary>
    /// Only the artifacts of <paramref name="layout"/>'s active change may be created, changed or deleted. Current truth, every other change and everything else
    /// stay as they are.
    /// </summary>
    /// <param name="layout">Names the specification artifacts and the one active change.</param>
    /// <param name="protectedPaths">The task's protected paths (as in <see cref="WorkspaceScope"/>), which stay protected even among those artifacts.</param>
    /// <param name="keepApprovedWhat">True once the change's WHAT is approved: only its design and work list may then be written.</param>
    public static WriteAuthority SpecificationAuthoring(SpecificationLayout layout, IEnumerable<string>? protectedPaths = null, bool keepApprovedWhat = false)
    {
        RequireActiveChange(layout);

        return new WriteAuthority(false, layout, keepApprovedWhat ? layout : null, new WorkspaceScope(protectedPaths: protectedPaths), restrictsCommands: true);
    }

    public bool IsImplementation { get; }

    /// <summary>True when nothing is narrowed here: implementation with no controller-owned specification files.</summary>
    public bool IsUnrestricted => IsImplementation && Frozen is null;

    /// <summary>The layout whose active change may be authored, or null unless this is specification-authoring authority.</summary>
    public SpecificationLayout? Authoring { get; }

    /// <summary>The layout whose approved WHAT and current truth are controller-owned under this authority, or null when none are.</summary>
    public SpecificationLayout? Frozen { get; }

    /// <summary>
    /// Whether the agent's commands are narrowed to inspection and the configured checks as well as its file writes. True for a lock that holds the project still;
    /// false where only the files that may be written are fenced.
    /// </summary>
    public bool RestrictsCommands { get; }

    /// <summary>What stays protected under specification authoring besides everything that is no artifact of the active change.</summary>
    public IReadOnlyList<string> ProtectedPaths => _excluded.ProtectedPaths;

    /// <summary>The same permissions over files, without narrowing the agent's commands: what a turn changed is still judged against them afterwards.</summary>
    public WriteAuthority AllowingCommands()
        => RestrictsCommands ? new WriteAuthority(IsImplementation, Authoring, Frozen, _excluded, restrictsCommands: false) : this;

    /// <summary>
    /// Whether the file at <paramref name="relativePath"/> (workspace-relative, '/'-separated) may be created, changed or deleted. It judges the name only: that the
    /// name leads to that very file is for whoever looks at the file system to establish.
    /// </summary>
    public bool Permits(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        if (Frozen?.IsApprovedWhatOrCurrentTruth(relativePath) == true)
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
