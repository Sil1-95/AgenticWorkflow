using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.State;

/// <summary>Reads the review of a WHAT or HOW proposal from the run's preserved copies. A review is a courtesy to the reader: when it cannot be made, nothing else fails.</summary>
internal static class RunProposalReviewReader
{
    public static async Task<ProposalReview?> TryReadAsync(RunStore store, WorkflowTask task, Gate gate, CancellationToken cancellationToken)
    {
        if (gate.What is null && gate.How is null)
            return null;

        try
        {
            return await ProposalReviewer.BuildAsync(task, gate, new RunSpecificationSnapshotStore(store), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or SpecificationSnapshotUnavailableException)
        {
            return null;
        }
    }
}
