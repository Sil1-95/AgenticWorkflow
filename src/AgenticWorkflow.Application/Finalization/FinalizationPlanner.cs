using System.Text;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Finalization;

/// <summary>
/// Works out what accepting a task does to its specification workspace (<see cref="FinalizationPlan"/>), from the approved WHAT and HOW sets and the files alone. It
/// writes nothing, so the same function gives the preview a person is shown and the plan the controller applies.
/// <para>
/// The model: the approved WHAT set names the change's specification deltas and the current specifications they were written against; its effective WHAT is that
/// current specification with the delta applied (<see cref="RequirementDelta"/>), and that becomes the new current specification of each capability the change
/// names. The approved HOW set names the change's capability designs (each the design of the capability its path
/// names, with or without any WHAT) and the current designs they were made against; each becomes the current design of its own capability and of no other. Current
/// designs the HOW only read are dependencies and are never touched. A HOW is never made from nothing, nor copied into a capability it does not name: a task without
/// one promotes none, and a WHAT-only task leaves every current design as it is. Proposal, work list and metadata are provenance: they are archived
/// with the change, never promoted.
/// </para>
/// <para>
/// Nothing is merged, rebased or reinterpreted. Where the files no longer say what was approved, a destination is not in the state the approval was made against,
/// or a delta does not apply to the current specification, the plan says so as a blocker and promotes nothing.
/// </para>
/// </summary>
public static class FinalizationPlanner
{
    private const string WhatFile = "spec.md";
    private const string HowFile = "design.md";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// The plan for <paramref name="task"/>, or null when it has no approved WHAT or HOW: it has no specification change to finalize, and nothing about specifications
    /// applies to it.
    /// </summary>
    public static async Task<FinalizationPlan?> PlanAsync(
        ISpecificationDocumentReader reader,
        ISpecificationFinalizer finalizer,
        string workspacePath,
        WorkflowTask task,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(finalizer);
        ArgumentNullException.ThrowIfNull(task);

        var change = ChangeOf(task);

        if (change is null)
            return null;

        IReadOnlyList<SpecificationDocument> documents;
        bool archiveExists;

        try
        {
            documents = await reader.ReadDocumentsAsync(workspacePath, SpecificationLayout.For(change), cancellationToken).ConfigureAwait(false);
            archiveExists = await finalizer.ArchiveExistsAsync(workspacePath, change, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new FinalizationPlan(change, task.ApprovedWhat?.Artifacts.Identity.Value, task.ApprovedHow?.Artifacts.Identity.Value, [], [], [$"The specification files could not be read: {e.Message}"]);
        }

        return Plan(task, documents, archiveExists);
    }

    /// <summary>The plan for <paramref name="task"/> over the files <paramref name="documents"/> holds; null when it has no approved WHAT or HOW.</summary>
    /// <param name="archiveExists">Whether the change's archive location is already taken.</param>
    public static FinalizationPlan? Plan(WorkflowTask task, IReadOnlyList<SpecificationDocument> documents, bool archiveExists)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(documents);

        if (ChangeOf(task) is not { } change)
            return null;

        var what = task.ApprovedWhat;
        var how = task.ApprovedHow;
        var blockers = new List<string>();
        var files = new List<FinalizationFile>();

        if (archiveExists)
            blockers.Add($"'{change.ArchiveDirectory}' already exists, so the change cannot be archived there.");

        var whatCurrent = what is null || Differences(blockers, "WHAT", WhatSets.Differences(what.Artifacts, documents));
        var howCurrent = how is null || Differences(blockers, "HOW", HowSets.Differences(how.Artifacts, documents));

        if (what is not null && whatCurrent)
            PromoteWhat(change, what.Artifacts, documents, files, blockers);

        if (how is not null && howCurrent)
            PromoteHow(change, how.Artifacts, documents, files, blockers);

        var promoted = files.Select(f => f.Path).ToHashSet(SpecificationLayout.PathComparer);
        var unaffected = documents
            .Where(d => d.Role is SpecificationArtifactRole.CurrentWhat or SpecificationArtifactRole.CurrentHow && !promoted.Contains(d.Path))
            .Select(d => d.Path);

        return new FinalizationPlan(change, what?.Artifacts.Identity.Value, how?.Artifacts.Identity.Value, files, unaffected, blockers);
    }

    /// <summary>Where the task's approved specification files are, or null when it has neither an approved WHAT nor an approved HOW.</summary>
    public static SpecificationChange? ChangeOf(WorkflowTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        return task.ApprovedWhat?.Artifacts.Change ?? task.ApprovedHow?.Artifacts.Change;
    }

    /// <summary>Notes the files that no longer say what was approved; true when there are none.</summary>
    private static bool Differences(List<string> blockers, string stage, IReadOnlyList<string> differences)
    {
        if (differences.Count == 0)
            return true;

        blockers.Add($"The approved {stage} no longer matches the project files ({string.Join(", ", differences)}).");

        return false;
    }

    private static void PromoteWhat(
        SpecificationChange change,
        WhatArtifactSet approved,
        IReadOnlyList<SpecificationDocument> documents,
        List<FinalizationFile> files,
        List<string> blockers)
    {
        var specs = $"{change.Directory}/specs/";

        foreach (var delta in approved.Artifacts.Where(a => a.Role == WhatArtifactRole.ChangeWhat))
        {
            var capability = Capability(delta.Path, specs, WhatFile);
            var destination = $"{change.CurrentDirectory}/{capability}/{WhatFile}";
            var current = Find(documents, destination, SpecificationArtifactRole.CurrentWhat);

            if (current is not null && approved.Find(destination) is null)
            {
                blockers.Add($"'{destination}' exists, but the approved WHAT was not written against it (it does not name it as a base specification), so it is not overwritten.");
                continue;
            }

            var source = documents.First(d => SpecificationLayout.PathComparer.Equals(d.Path, delta.Path));
            var merged = RequirementDelta.Merge(capability, current is null ? null : Utf8.GetString(current.Bytes.Span), Utf8.GetString(source.Bytes.Span));

            if (!merged.Succeeded)
            {
                blockers.AddRange(merged.Problems.Select(p => $"The change does not apply to the current specification: {p}."));
                continue;
            }

            var text = current is not null && Utf8.GetString(current.Bytes.Span).Contains("\r\n", StringComparison.Ordinal)
                ? merged.Text!.Replace("\n", "\r\n", StringComparison.Ordinal)
                : merged.Text!;

            files.Add(File(destination, capability, FinalizationFileRole.What, current, Utf8.GetBytes(text)));
        }
    }

    private static void PromoteHow(
        SpecificationChange change,
        HowArtifactSet approved,
        IReadOnlyList<SpecificationDocument> documents,
        List<FinalizationFile> files,
        List<string> blockers)
    {
        if (approved.IsGeneric)
        {
            blockers.Add("The approved HOW is the change's one generic design, recorded before designs were capability-scoped: it names no capability to put it in. Request changes so it is proposed as capability designs.");
            return;
        }

        foreach (var target in approved.Targets)
        {
            var destination = $"{change.CurrentDirectory}/{target.Capability}/{HowFile}";
            var current = Find(documents, destination, SpecificationArtifactRole.CurrentHow);

            if (current is not null && target.Base is null)
            {
                blockers.Add($"'{destination}' exists, but the approved HOW designed '{target.Capability}' as a new design, so it is not overwritten.");
                continue;
            }

            var source = documents.First(d => SpecificationLayout.PathComparer.Equals(d.Path, target.Proposed.Path));

            files.Add(File(destination, target.Capability, FinalizationFileRole.How, current, source.Bytes.ToArray()));
        }
    }

    private static FinalizationFile File(string path, string capability, FinalizationFileRole role, SpecificationDocument? current, byte[] after)
    {
        var afterDigest = SpecificationContent.Of(after).BytesDigest;
        var kind = current is null
            ? FinalizationFileKind.Create
            : current.Content.BytesDigest == afterDigest ? FinalizationFileKind.Unchanged : FinalizationFileKind.Replace;

        return new FinalizationFile(path, capability, role, kind, current?.Content.BytesDigest, afterDigest, after);
    }

    private static SpecificationDocument? Find(IReadOnlyList<SpecificationDocument> documents, string path, SpecificationArtifactRole role)
        => documents.FirstOrDefault(d => d.Role == role && SpecificationLayout.PathComparer.Equals(d.Path, path));

    /// <summary>The capability a file lies in: the directory path between <paramref name="prefix"/> and the file's name.</summary>
    private static string Capability(string path, string prefix, string fileName)
        => path[prefix.Length..^(fileName.Length + 1)];
}
