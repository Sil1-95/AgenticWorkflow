using System.Text;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Reviews;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Reporting;

/// <summary>
/// How the independent REVIEW reads in <c>aw status</c> and in the run report, from the authoritative history alone. It shows the requirement, the reviewer's explicit
/// profile, the current state against the semantics, implementation and verification, every round in order and what happens next. It never shows a transcript: a review
/// holds none, only the structured report and its provenance.
/// </summary>
internal static class ReviewText
{
    private const int ShortSessionLength = 8;
    private const int SummaryLimit = 400;
    private const int FindingLimit = 300;

    /// <summary>True when there is anything to say about reviews for this task.</summary>
    public static bool Applies(WorkflowTask task) => task.IsReviewRequired || !task.Reviews.IsEmpty;

    /// <summary>The one-line state: <c>PASS (current)</c>, <c>PASS (STALE)</c>, <c>CHANGES REQUIRED</c>, <c>none yet</c>.</summary>
    public static string State(WorkflowTask task) => RecoverableContinuation.IsAbortOnly(task) ? FinalState(task) : task.ReviewStatus switch
    {
        ReviewStatus.PassedCurrent => "PASS (current)",
        ReviewStatus.PassedStale => "PASS (STALE: the task changed since; historical, it cannot complete the run)",
        ReviewStatus.ChangesRequired => "CHANGES REQUIRED (the working agent has not answered the findings yet)",
        ReviewStatus.ChangesRequiredStale => "CHANGES REQUIRED (STALE: the task changed since; a fresh review is due after verification)",
        _ => task.IsReviewDue ? "none yet (due now)" : "none yet (due after verification)",
    };

    /// <summary>The state of a run that can only be aborted: what is on record, with nothing said to be still to come.</summary>
    private static string FinalState(WorkflowTask task) => task.ReviewStatus switch
    {
        ReviewStatus.PassedCurrent => "PASS (current)",
        ReviewStatus.PassedStale => "PASS (STALE: the task changed since; historical)",
        ReviewStatus.ChangesRequired => "CHANGES REQUIRED (the findings stand)",
        ReviewStatus.ChangesRequiredStale => "CHANGES REQUIRED (STALE: the task changed since; historical)",
        _ => "none recorded",
    };

    /// <summary>The header lines of <c>aw status</c> that describe the requirement and the reviewer.</summary>
    public static void AppendRequirement(StringBuilder text, WorkflowTask task)
    {
        if (task.ReviewRequired)
            text.AppendLine("Required: independent REVIEW (--require review; fixed when the run was created)");
        else if (task.ReviewEscalated)
            text.AppendLine($"Required: independent REVIEW (requested by the agent: {Format.Bounded(task.ReviewRequests[0].Reason, 200)}; additive, it cannot be lowered)");
    }

    /// <summary>The full review section: reviewer, state, rounds in order, next step.</summary>
    public static void Append(StringBuilder text, WorkflowTask task)
    {
        if (!Applies(task))
            return;

        text.AppendLine(task.RoleBindings.TryGetValue(WellKnownRoles.Reviewer, out var binding)
            ? $"Reviewer: profile '{binding.Profile.Id}' (explicitly bound; a fresh conversation for every review)"
            : "Reviewer: NOT BOUND (no reviewer profile selected; no other role's profile is ever used instead)");

        text.AppendLine($"Review: {State(task)}");

        foreach (var review in task.Reviews)
            AppendRound(text, task, review);

        var next = NextStep(task);

        if (next is not null)
            text.AppendLine($"Review next step: {next}");
    }

    /// <summary>The rounds in the order they were recorded; the final run report keeps them all.</summary>
    public static void AppendRound(StringBuilder text, WorkflowTask task, Review review)
    {
        var currency = task.IsReviewCurrent(review) ? "current" : "historical";
        var verdict = review.Verdict == ReviewVerdict.Pass ? "PASS" : "CHANGES_REQUIRED";
        var cost = $"{Format.Duration(TimeSpan.FromMilliseconds(review.ReviewerMilliseconds))}, {review.ReviewerCommandCount} reviewer command(s){(review.ConfiguredCheckRerun ? ", a configured check was re-run" : ", no configured check re-run")}";

        text.AppendLine($"  Review round {review.Round}: {verdict} ({currency})");
        text.AppendLine($"    reviewer conversation {Short(review.ReviewerSession)}, independent of the working conversation {Short(review.WorkingAgentSession)}; report {Short(review.ReportHash, 12)}; {cost}");
        text.AppendLine($"    summary: {Format.Bounded(review.Report.Summary, SummaryLimit)}");

        var number = 1;
        foreach (var finding in review.Report.Findings)
        {
            var where = finding.Location is null ? string.Empty : $" ({Format.Bounded(finding.Location, 120)})";
            text.AppendLine($"    finding {number++}: {Format.Bounded(finding.Title, FindingLimit)}{where}");
            text.AppendLine($"      evidence: {Format.Bounded(finding.Evidence, FindingLimit)}");
            text.AppendLine($"      recommendation: {Format.Bounded(finding.Recommendation, FindingLimit)}");
        }

        if (review.Report.Notes is { } notes)
            text.AppendLine($"    notes (non-blocking): {Format.Bounded(notes, FindingLimit)}");
    }

    /// <summary>What the workflow does next about the review, or null when nothing about the review is pending.</summary>
    public static string? NextStep(WorkflowTask task)
    {
        if (!task.IsReviewRequired || task.WorkflowState is WorkflowState.Completed or WorkflowState.Cancelled)
            return null;

        if (RecoverableContinuation.IsAbortOnly(task))
            return $"none: the run is BLOCKED and cannot be continued, so no repair or further review happens in it; 'aw abort {task.Id}' is what it can still be told";

        return task.ReviewStatus switch
        {
            ReviewStatus.PassedCurrent => task.EffectiveAcceptance == AcceptanceRequirement.HumanRequired
                ? "the review passed; the ACCEPT gate is next (REVIEW is never ACCEPT: you still decide)"
                : "the review passed; the controller completes the run",
            ReviewStatus.ChangesRequired => "the ORIGINAL working conversation repairs the findings (resumed with the findings only), verification runs on the repair, then a NEW fresh reviewer reviews",
            ReviewStatus.PassedStale or ReviewStatus.ChangesRequiredStale => "verification runs on the current implementation again, then a NEW fresh reviewer reviews it",
            _ => task.IsReviewDue
                ? "a fresh independent reviewer reviews the current implementation"
                : "implementation and verification come first, then a fresh independent reviewer reviews",
        };
    }

    private static string Short(string value, int length = ShortSessionLength)
        => value.Length <= length ? value : value[..length];
}
