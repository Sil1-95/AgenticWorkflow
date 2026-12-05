using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// What is known to make <c>aw answer</c> be refused as things are now. <c>aw status</c> and the read model's <see cref="OperationalView.UnavailableActions"/> both ask
/// here, so they cannot disagree. It decides nothing and records nothing: <c>aw answer</c> makes its own checks.
/// </summary>
internal static class AnswerAvailability
{
    public const string StaleRemedy = "Restore the approved files and then answer, or abort and start the task again from the specifications as they are now.";

    private const string RecoveryBlocked = "The project's specification recovery is blocked, so an answer would be refused and nothing recorded. Repair what the recovery names first.";

    /// <summary>
    /// The approval that makes <c>aw answer</c> certain to be refused as the files are now, found by the comparison it makes itself, or null. Files that cannot be
    /// read only while an unfinished finalization guards them are not judged: <c>aw answer</c> recovers that before it looks.
    /// </summary>
    public static async Task<StaleApproval?> FindStaleApprovalAsync(
        ISpecificationDocumentReader reader,
        WorkflowTask task,
        string? workspace,
        FinalizationRecoveryView? recovery,
        CancellationToken cancellationToken)
    {
        if (workspace is null)
            return null;

        var stale = await StaleApproval.FindAsync(reader, workspace, task, cancellationToken).ConfigureAwait(false);

        return recovery is not null && stale?.Currency.Status == SpecificationCurrencyStatus.Unavailable ? null : stale;
    }

    /// <summary>Why <paramref name="stale"/> refuses an answer, worded to follow "the".</summary>
    public static string DescribeStale(StaleApproval stale)
    {
        var why = stale.Currency.Status == SpecificationCurrencyStatus.Unavailable ? "cannot be checked against" : "no longer matches";

        return $"approved {stale.StageName} {why} the project files, so an answer would be refused and nothing recorded.";
    }

    /// <summary>
    /// The entry for <c>answer</c> where the open question may be answered at the workflow level and something known now would still refuse it, or null. A blocked
    /// recovery of the project refuses it whatever the files say.
    /// </summary>
    public static async Task<UnavailableActionView?> FindUnavailableAsync(
        ISpecificationDocumentReader reader,
        WorkflowTask task,
        string? workspace,
        FinalizationRecoveryView? recovery,
        CancellationToken cancellationToken)
    {
        if (task.PendingGate is not { Type: GateType.Clarify } question || !task.IsCurrent(question))
            return null;

        if (recovery is { NeedsPerson: true, Completed: false })
            return Unavailable(UnavailableActionReason.SpecificationRecoveryBlocked, RecoveryBlocked);

        if (await FindStaleApprovalAsync(reader, task, workspace, recovery, cancellationToken).ConfigureAwait(false) is not { } stale)
            return null;

        var reason = stale.Currency.Status == SpecificationCurrencyStatus.Unavailable
            ? UnavailableActionReason.ApprovedSpecificationsUnavailable
            : UnavailableActionReason.ApprovedSpecificationsChanged;

        return Unavailable(reason, $"The {DescribeStale(stale)} {StaleRemedy}");
    }

    private static UnavailableActionView Unavailable(UnavailableActionReason reason, string explanation)
        => new() { Action = HumanAction.Answer, Reason = reason, Explanation = explanation };
}
