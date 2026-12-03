namespace AgenticWorkflow.Core.Specifications;

/// <summary>
/// Where a task's specification work lives in its project: the specification root and the one change the controller gave the task. Current truth is under
/// <see cref="CurrentDirectory"/>, the change's own files under <see cref="Directory"/>. Both are workspace-relative.
/// </summary>
public sealed record SpecificationChange
{
    public SpecificationChange(string root, string change)
    {
        Root = SpecificationPaths.RequirePlain(root, nameof(root));
        Change = SpecificationPaths.RequirePlain(change, nameof(change));

        if (Change.Contains('/'))
            throw new ArgumentException($"'{change}' is not a change name: it is the name of one directory.", nameof(change));
    }

    public string Root { get; }

    public string Change { get; }

    public string CurrentDirectory => $"{Root}/specs";

    public string Directory => $"{Root}/changes/{Change}";

    /// <summary>Where the change is kept once it has been finalized: its provenance, never an active input to any specification.</summary>
    public string ArchiveDirectory => $"{Root}/changes/archive/{Change}";

    public override string ToString() => Directory;
}
