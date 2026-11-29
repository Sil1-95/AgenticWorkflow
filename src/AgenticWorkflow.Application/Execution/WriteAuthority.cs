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

    private WriteAuthority(bool isImplementation, SpecificationLayout? authoring, WorkspaceScope excluded)
    {
        IsImplementation = isImplementation;
        Authoring = authoring;
        _excluded = excluded;
    }

    /// <summary>No change at all.</summary>
    public static WriteAuthority None { get; } = new(false, null, new WorkspaceScope());

    /// <summary>Implementation is permitted: what may change is decided by the rules of execution (the task's scope and the harness's tool policy), which this does not narrow.</summary>
    public static WriteAuthority Implementation { get; } = new(true, null, new WorkspaceScope());

    /// <summary>
    /// Only the artifacts of <paramref name="layout"/>'s active change may be created, changed or deleted. Current truth, every other change and everything else
    /// stay as they are.
    /// </summary>
    /// <param name="layout">Names the specification artifacts and the one active change.</param>
    /// <param name="protectedPaths">The task's protected paths (as in <see cref="WorkspaceScope"/>), which stay protected even among those artifacts.</param>
    public static WriteAuthority SpecificationAuthoring(SpecificationLayout layout, IEnumerable<string>? protectedPaths = null)
    {
        ArgumentNullException.ThrowIfNull(layout);

        if (layout.ActiveChange is null)
            throw new ArgumentException("Specification authoring needs an explicit active change.", nameof(layout));

        return new WriteAuthority(false, layout, new WorkspaceScope(protectedPaths: protectedPaths));
    }

    public bool IsImplementation { get; }

    /// <summary>The layout whose active change may be authored, or null unless this is specification-authoring authority.</summary>
    public SpecificationLayout? Authoring { get; }

    /// <summary>What stays protected under specification authoring besides everything that is no artifact of the active change.</summary>
    public IReadOnlyList<string> ProtectedPaths => _excluded.ProtectedPaths;

    /// <summary>
    /// Whether the file at <paramref name="relativePath"/> (workspace-relative, '/'-separated) may be created, changed or deleted. It judges the name only: that the
    /// name leads to that very file is for whoever looks at the file system to establish.
    /// </summary>
    public bool Permits(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        return IsImplementation
               || (Authoring?.Classify(relativePath) is SpecificationArtifactRole.ChangeProposal
                       or SpecificationArtifactRole.ChangeWhat
                       or SpecificationArtifactRole.ChangeHow
                       or SpecificationArtifactRole.ChangeTasks
                       or SpecificationArtifactRole.ChangeMetadata
                   && _excluded.Evaluate([relativePath]).Count == 0);
    }
}
