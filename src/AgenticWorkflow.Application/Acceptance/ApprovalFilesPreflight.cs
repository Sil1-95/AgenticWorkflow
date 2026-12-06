using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Application.Acceptance;

/// <summary>Which of the files an approval rests on stands in its way.</summary>
public enum ApprovalBlockSource
{
    /// <summary>The files the open proposal offered differ from the project's, or cannot be read.</summary>
    OfferedFiles,

    /// <summary>The preserved copy of what the open proposal offered is missing or damaged.</summary>
    PreservedCopy,

    /// <summary>The files of the WHAT a HOW was designed against, which that HOW rests on, differ from the project's or cannot be read.</summary>
    ApprovedBasis,
}

/// <summary>What would make an approval be refused now, with the backend's own refusal.</summary>
/// <param name="Refusal">The refusal the approval would answer with.</param>
/// <param name="Explanation">The refusal's own words.</param>
public sealed record ApprovalBlock(ApprovalBlockSource Source, GateRefusal Refusal, string Explanation)
{
    /// <summary>Whether the files could not be compared at all, as opposed to being found different.</summary>
    public bool IsUnavailable => Refusal is GateRefusal.WorkspaceUnavailable or GateRefusal.SnapshotUnavailable;
}

/// <summary>
/// What an approval of an open WHAT or HOW proposal rests on beyond the gate, in one place: <see cref="WhatService"/> and <see cref="HowService"/> refuse by it, and
/// <see cref="FindBlockAsync"/> asks it without recording anything, so that status and the read model cannot say otherwise than the approval will.
/// </summary>
public static class ApprovalFilesPreflight
{
    /// <summary>Refuses, recording nothing, unless the files <paramref name="gate"/> rests on still say what it offered (and, for a HOW, what its approved WHAT says).</summary>
    internal static async Task RequireAsync(
        ISpecificationDocumentReader reader,
        ISpecificationSnapshotStore snapshots,
        WorkflowTask task,
        Gate gate,
        string workspacePath,
        CancellationToken cancellationToken)
    {
        if (gate.Type == GateType.How)
            await RequireBasisAsync(reader, task, gate, workspacePath, cancellationToken).ConfigureAwait(false);

        await RequireOfferedAsync(reader, snapshots, task, gate, workspacePath, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The block that makes an approval of <paramref name="gate"/> certain to be refused as the files are now, or null. It reads and records nothing, and asks the
    /// same checks the approval makes. It judges the files only: whether the gate is still the open, current one is workflow legality, not asked here.
    /// </summary>
    public static async Task<ApprovalBlock?> FindBlockAsync(
        ISpecificationDocumentReader reader,
        ISpecificationSnapshotStore snapshots,
        WorkflowTask task,
        Gate gate,
        string workspacePath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(gate);

        if (gate.Type is not (GateType.What or GateType.How))
            return null;

        if (gate.Type == GateType.How)
        {
            try
            {
                await RequireBasisAsync(reader, task, gate, workspacePath, cancellationToken).ConfigureAwait(false);
            }
            catch (GateRefusedException e)
            {
                return new ApprovalBlock(ApprovalBlockSource.ApprovedBasis, e.Reason, e.Message);
            }
        }

        try
        {
            await RequireOfferedAsync(reader, snapshots, task, gate, workspacePath, cancellationToken).ConfigureAwait(false);
        }
        catch (GateRefusedException e)
        {
            return new ApprovalBlock(e.Reason == GateRefusal.SnapshotUnavailable ? ApprovalBlockSource.PreservedCopy : ApprovalBlockSource.OfferedFiles, e.Reason, e.Message);
        }

        return null;
    }

    private static Task RequireBasisAsync(ISpecificationDocumentReader reader, WorkflowTask task, Gate gate, string workspacePath, CancellationToken cancellationToken)
        => ApprovedSpecificationRequirement.RequireAsync(
            reader,
            task,
            workspacePath,
            $"HOW proposal {gate.Id} was not approved",
            stage => $"request changes to the proposal, which asks for the {stage} to be approved again",
            cancellationToken);

    private static async Task RequireOfferedAsync(
        ISpecificationDocumentReader reader,
        ISpecificationSnapshotStore snapshots,
        WorkflowTask task,
        Gate gate,
        string workspacePath,
        CancellationToken cancellationToken)
    {
        var how = gate.Type == GateType.How;
        var stage = how ? "HOW" : "WHAT";

        var currency = how
            ? await SpecificationCurrency.ObserveAsync(reader, workspacePath, gate.How!.Artifacts, cancellationToken).ConfigureAwait(false)
            : await SpecificationCurrency.ObserveAsync(reader, workspacePath, gate.What!.Artifacts, cancellationToken).ConfigureAwait(false);

        OfferedFilesRequirement.RequireCurrent(gate, stage, currency, how ? GateRefusal.HowChanged : GateRefusal.WhatChanged);

        var digests = how ? gate.How!.Artifacts.Artifacts.Select(a => a.BytesDigest) : gate.What!.Artifacts.Artifacts.Select(a => a.BytesDigest);

        await OfferedFilesRequirement.RequirePreservedAsync(snapshots, task.Id, gate, stage, digests, cancellationToken).ConfigureAwait(false);
    }
}
