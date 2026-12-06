using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// What is known to make <c>aw approve</c> be refused as the files are now, for the open WHAT or HOW proposal. It asks <see cref="ApprovalFilesPreflight"/>, the very
/// check the approval makes, so <c>aw status</c> and the read model's <see cref="OperationalView.UnavailableActions"/> cannot disagree with it. It decides nothing and
/// records nothing: workflow legality stays <c>allowedActions</c>.
/// </summary>
internal static class ApprovalAvailability
{
    /// <summary>
    /// The block on approving the open, current WHAT or HOW proposal, or null. Files that cannot be read only while an unfinished finalization guards them are not
    /// judged: <c>aw approve</c> completes that first.
    /// </summary>
    public static async Task<ApprovalBlock?> FindBlockAsync(
        ISpecificationDocumentReader reader,
        ISpecificationSnapshotStore snapshots,
        WorkflowTask task,
        string? workspace,
        FinalizationRecoveryView? recovery,
        CancellationToken cancellationToken)
    {
        if (workspace is null || task.PendingGate is not { Type: GateType.What or GateType.How } gate || !task.IsCurrent(gate))
            return null;

        var block = await ApprovalFilesPreflight.FindBlockAsync(reader, snapshots, task, gate, workspace, cancellationToken).ConfigureAwait(false);

        return recovery is not null && block?.Refusal == GateRefusal.WorkspaceUnavailable ? null : block;
    }

    /// <summary>The entry for <c>approve</c> where the open proposal may be approved at the workflow level and something known now would still refuse it, or null.</summary>
    public static async Task<UnavailableActionView?> FindUnavailableAsync(
        ISpecificationDocumentReader reader,
        ISpecificationSnapshotStore snapshots,
        WorkflowTask task,
        string? workspace,
        FinalizationRecoveryView? recovery,
        CancellationToken cancellationToken)
        => await FindBlockAsync(reader, snapshots, task, workspace, recovery, cancellationToken).ConfigureAwait(false) is { } block ? Describe(block) : null;

    public static UnavailableActionView Describe(ApprovalBlock block) => new()
    {
        Action = HumanAction.Approve,
        Reason = ReasonOf(block),
        Explanation = block.Explanation,
    };

    private static UnavailableActionReason ReasonOf(ApprovalBlock block) => block.Source switch
    {
        ApprovalBlockSource.PreservedCopy => UnavailableActionReason.OfferedSpecificationCopyUnavailable,
        ApprovalBlockSource.ApprovedBasis => block.IsUnavailable ? UnavailableActionReason.ApprovedSpecificationsUnavailable : UnavailableActionReason.ApprovedSpecificationsChanged,
        _ => block.IsUnavailable ? UnavailableActionReason.OfferedSpecificationsUnavailable : UnavailableActionReason.OfferedSpecificationsChanged,
    };
}
