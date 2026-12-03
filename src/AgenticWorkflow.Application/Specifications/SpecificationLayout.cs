using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>
/// Which workspace files are a task's durable specification artifacts, following the OpenSpec project convention. Under <see cref="Root"/> they are exactly:
/// <list type="bullet">
/// <item><c>specs/&lt;capability&gt;/spec.md</c> and <c>specs/&lt;capability&gt;/design.md</c>: current truth;</item>
/// <item><c>changes/&lt;active change&gt;/proposal.md</c> and <c>tasks.md</c>, and per capability <c>changes/&lt;active change&gt;/specs/&lt;capability&gt;/spec.md</c> (WHAT)
/// and <c>changes/&lt;active change&gt;/specs/&lt;capability&gt;/design.md</c> (HOW): what the active change proposes. A change-level <c>design.md</c> is still classified (a
/// HOW recorded under the earlier layout stays comparable with the files) but a new HOW names its capabilities and does not use it;</item>
/// <item><c>changes/&lt;active change&gt;/.openspec.yaml</c>: the active change's metadata, which is not read here.</item>
/// </list>
/// A capability is one directory or several nested ones. Everything else is implementation, including every other file under the root, every other change and the
/// archive. Classification is by name only and errs towards implementation: a path that is not plainly one of these files is not an artifact. Whether the file a
/// name leads to is really there, inside the workspace, is for whoever observes the file system to establish.
/// </summary>
public sealed class SpecificationLayout
{
    public const string DefaultRoot = "openspec";

    private const string SpecsDirectory = "specs";
    private const string ChangesDirectory = "changes";
    private const string ArchiveDirectory = "archive";
    private const string WhatFile = "spec.md";
    private const string HowFile = "design.md";
    private const string ProposalFile = "proposal.md";
    private const string TasksFile = "tasks.md";
    private const string MetadataFile = ".openspec.yaml";
    private const string GitDirectory = ".git";

    /// <summary>Characters no segment may hold: separators, drive and stream markers, wildcards and what Windows refuses in a name.</summary>
    private const string ForbiddenCharacters = "/\\:*?\"<>|";

    private const string TaskChangePrefix = "aw-";

    private readonly string[] _rootSegments;

    /// <param name="root">The workspace-relative directory the specifications are in. It may never be the workspace itself, leave it, or lie in a reserved directory.</param>
    /// <param name="activeChange">The one change whose artifacts take part, or null when only current truth does.</param>
    public SpecificationLayout(string root = DefaultRoot, string? activeChange = null)
    {
        _rootSegments = RootSegments(root);

        if (activeChange is not null && (!IsPlainSegment(activeChange) || SameName(activeChange, ArchiveDirectory)))
            throw new ArgumentException($"'{activeChange}' is not a change name: it must be the name of one directory under '{ChangesDirectory}', other than '{ArchiveDirectory}'.", nameof(activeChange));

        Root = string.Join('/', _rootSegments);
        ActiveChange = activeChange;
    }

    /// <summary>
    /// The layout the controller reserves for a task: the default root and a change of its own, named by the task's immutable identity, so that it is the same for
    /// the task in every process and no two tasks of a project share one. Nothing is created in the project by naming it, and it takes effect only once the task
    /// has a WHAT or a HOW stage (<see cref="InForceFor"/>).
    /// </summary>
    public static SpecificationLayout ForTask(TaskId taskId) => new(DefaultRoot, $"{TaskChangePrefix}{taskId.Value:N}");

    /// <summary>The layout of a recorded change.</summary>
    public static SpecificationLayout For(SpecificationChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        return new SpecificationLayout(change.Root, change.Change);
    }

    /// <summary>
    /// This layout once <paramref name="task"/> has a WHAT or a HOW stage (required from its start or opened by new evidence, and for the WHAT also proposed
    /// earlier in its history), and null until then. Without one nothing about specifications applies to the task: its files are not listed or judged apart,
    /// nothing is recorded about them and no authority to write them exists. A stage never disappears, so a layout in force stays in force.
    /// </summary>
    public SpecificationLayout? InForceFor(WorkflowTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        return task.HasWhatStage || task.HasHowStage ? this : null;
    }

    /// <summary>How names of files are compared: as the file system does, without regard to case on Windows.</summary>
    public static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Relative to the workspace, '/'-separated, without a trailing separator.</summary>
    public string Root { get; }

    public string? ActiveChange { get; }

    /// <summary>The identity of this layout's active change, as it is recorded. Throws <see cref="InvalidOperationException"/> when the layout has none.</summary>
    public SpecificationChange Change => ActiveChange is { } change
        ? new SpecificationChange(Root, change)
        : throw new InvalidOperationException("The specification layout names no active change.");

    /// <summary>Whether <paramref name="change"/> is this layout's active one.</summary>
    public bool Is(SpecificationChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        return SameName(Root, change.Root) && ActiveChange is not null && SameName(ActiveChange, change.Change);
    }

    /// <summary>
    /// Whether <paramref name="relativePath"/> is the controller's, so that no agent changes it: anything under current truth, whatever it is called, and those of
    /// the active change's files that <paramref name="approved"/> covers (the proposal, specifications and metadata with the WHAT, the design with the HOW). The
    /// work list never is.
    /// </summary>
    public bool IsControllerOwned(string relativePath, ApprovedSpecification approved)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        return IsCurrentTruth(relativePath)
               || Classify(relativePath) switch
               {
                   SpecificationArtifactRole.ChangeProposal or SpecificationArtifactRole.ChangeWhat or SpecificationArtifactRole.ChangeMetadata => approved.HasFlag(ApprovedSpecification.What),
                   SpecificationArtifactRole.ChangeHow => approved.HasFlag(ApprovedSpecification.How),
                   _ => false,
               };
    }

    /// <summary>What of a change's own files the approvals standing for <paramref name="task"/> cover.</summary>
    public static ApprovedSpecification ApprovedBy(WorkflowTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        var what = task.WhatApproved ? ApprovedSpecification.What : ApprovedSpecification.Nothing;

        return task.HowApproved ? what | ApprovedSpecification.How : what;
    }

    /// <summary>Whether <paramref name="relativePath"/> is under current truth, whatever it is called.</summary>
    public bool IsCurrentTruth(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        var segments = relativePath.Split('/');

        return segments.Length > _rootSegments.Length + 1
               && _rootSegments.Zip(segments).All(pair => SameName(pair.First, pair.Second))
               && SameName(segments[_rootSegments.Length], SpecsDirectory);
    }

    /// <summary>The workspace-relative directories under which every artifact of this layout lies.</summary>
    public IReadOnlyList<string> ArtifactDirectories => ActiveChange is null
        ? [$"{Root}/{SpecsDirectory}"]
        : [$"{Root}/{SpecsDirectory}", $"{Root}/{ChangesDirectory}/{ActiveChange}"];

    /// <summary>What <paramref name="relativePath"/> (workspace-relative, '/'-separated) is as a specification artifact, or null when it is not one.</summary>
    public SpecificationArtifactRole? Classify(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        var segments = relativePath.Split('/');

        if (segments.Length <= _rootSegments.Length || !segments.All(IsPlainSegment) || !_rootSegments.Zip(segments).All(pair => SameName(pair.First, pair.Second)))
            return null;

        ReadOnlySpan<string> inside = segments.AsSpan(_rootSegments.Length);

        if (SameName(inside[0], SpecsDirectory))
            return ClassifyCurrent(inside[1..]);

        if (ActiveChange is not null && inside.Length > 2 && SameName(inside[0], ChangesDirectory) && SameName(inside[1], ActiveChange))
            return ClassifyChange(inside[2..]);

        return null;
    }

    /// <param name="inside">The path under <c>specs</c>: a capability and then a file.</param>
    private static SpecificationArtifactRole? ClassifyCurrent(ReadOnlySpan<string> inside)
    {
        if (inside.Length < 2)
            return null;

        if (SameName(inside[^1], WhatFile))
            return SpecificationArtifactRole.CurrentWhat;

        return SameName(inside[^1], HowFile) ? SpecificationArtifactRole.CurrentHow : null;
    }

    /// <param name="inside">The path under the active change's directory.</param>
    private static SpecificationArtifactRole? ClassifyChange(ReadOnlySpan<string> inside)
    {
        if (inside.Length >= 3)
        {
            if (!SameName(inside[0], SpecsDirectory))
                return null;

            if (SameName(inside[^1], WhatFile))
                return SpecificationArtifactRole.ChangeWhat;

            return SameName(inside[^1], HowFile) ? SpecificationArtifactRole.ChangeHow : null;
        }

        if (inside.Length != 1)
            return null;

        if (SameName(inside[0], ProposalFile))
            return SpecificationArtifactRole.ChangeProposal;

        if (SameName(inside[0], HowFile))
            return SpecificationArtifactRole.ChangeHow;

        if (SameName(inside[0], TasksFile))
            return SpecificationArtifactRole.ChangeTasks;

        return SameName(inside[0], MetadataFile) ? SpecificationArtifactRole.ChangeMetadata : null;
    }

    private static string[] RootSegments(string root)
    {
        ArgumentNullException.ThrowIfNull(root);

        var normalized = root.Replace('\\', '/');

        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];

        // A leading separator or a drive leaves an empty or a forbidden segment, so an absolute path is refused with everything else that is not plain.
        var segments = (normalized.EndsWith('/') ? normalized[..^1] : normalized).Split('/');

        if (!segments.All(IsPlainSegment))
            throw new ArgumentException($"The specification root '{root}' must be a relative path to a directory inside the workspace.", nameof(root));

        // The reserved folder is protected whatever the case it is written in, so it is refused the same way.
        if (string.Equals(segments[0], ProjectControlFiles.ReservedDirectory, StringComparison.OrdinalIgnoreCase)
            || segments.Contains(GitDirectory, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"The specification root '{root}' must not be in '{ProjectControlFiles.ReservedDirectory}' or in '{GitDirectory}'.", nameof(root));

        return segments;
    }

    /// <summary>
    /// One name that means itself: not empty, not a traversal, without forbidden or control characters, and not ending in a dot or a space, which Windows drops,
    /// so that such a name would lead to another file than it says.
    /// </summary>
    private static bool IsPlainSegment(string segment)
        => segment.Length > 0
           && segment[^1] is not ('.' or ' ')
           && !segment.Any(c => char.IsControl(c) || ForbiddenCharacters.Contains(c));

    private static bool SameName(string a, string b) => PathComparer.Equals(a, b);
}
