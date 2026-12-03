namespace AgenticWorkflow.Application.Specifications;

/// <summary>
/// Which of a change's own files a person's approvals make the controller's, besides current truth, which always is. The WHAT and the HOW are approved
/// independently, so a value holds either, both or neither.
/// </summary>
[Flags]
public enum ApprovedSpecification
{
    /// <summary>Nothing of the change is approved.</summary>
    Nothing = 0,

    /// <summary>The WHAT: the change's proposal, specifications and metadata.</summary>
    What = 1,

    /// <summary>The HOW: the change's design.</summary>
    How = 2,
}

/// <summary>What an <see cref="ApprovedSpecification"/> value means, in the words agents and people are given.</summary>
public static class ApprovedSpecificationExtensions
{
    private const ApprovedSpecification Both = ApprovedSpecification.What | ApprovedSpecification.How;

    /// <summary>Whether the value names only approvals there are: one read back from a file is trusted for nothing otherwise.</summary>
    public static bool IsKnown(this ApprovedSpecification approved) => (approved & ~Both) == 0;

    /// <summary>The approved stages by name, or null when none is approved.</summary>
    public static string? StageNames(this ApprovedSpecification approved) => approved switch
    {
        ApprovedSpecification.What => "WHAT",
        ApprovedSpecification.How => "HOW",
        Both => "WHAT and HOW",
        _ => null,
    };

    /// <summary>What an agent may not change under these approvals.</summary>
    public static string ControllerOwnedFiles(this ApprovedSpecification approved)
        => approved.StageNames() is { } names ? $"current specifications and the approved {names}" : "current specifications";

    /// <summary>The files of the active change's directory that these approvals leave to be written.</summary>
    public static string WritableChangeFiles(this ApprovedSpecification approved) => approved switch
    {
        ApprovedSpecification.What => "specs/<capability>/design.md and tasks.md",
        ApprovedSpecification.How => "proposal.md, tasks.md, .openspec.yaml and specs/<capability>/spec.md",
        Both => "tasks.md",
        _ => "proposal.md, tasks.md, .openspec.yaml and specs/<capability>/spec.md and design.md",
    };
}
