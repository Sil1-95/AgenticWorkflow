using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Reviews;

namespace AgenticWorkflow.Application.Direct;

/// <summary>
/// What the independent reviewer is told, and what the working agent is told when the review requires changes. The reviewer's message is its context packet,
/// which is read from the authoritative task state alone, and how to review and answer; what changed the task since it was given it reads from the durable task
/// context. It never contains a transcript, the working agent's reasoning or an earlier reviewer's conversation; on a re-review the packet carries the earlier
/// review's structured findings, which are part of the task state.
/// </summary>
internal static class ReviewPrompts
{
    /// <summary>The first and only message of a fresh reviewer session.</summary>
    /// <param name="context">What the reviewer is given to take up the task (<see cref="ContextProjection.Complete"/>).</param>
    public static string Reviewer(WorkflowTask task, DirectTaskDefinition definition, ContextPacket context)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(context);

        var text = new StringBuilder();

        text.AppendLine(Introduction(task, "below"));
        text.AppendLine();
        text.AppendLine(ContextRenderer.Render(context));
        text.AppendLine();
        text.Append(Instructions(definition));

        return text.ToString();
    }

    /// <summary>What the reviewer is, how it reviews and how it answers, as the durable work context holds it.</summary>
    public static string Guidance(WorkflowTask task, DirectTaskDefinition definition)
        => $"{Introduction(task, "in this work context")}{Environment.NewLine}{Environment.NewLine}{Instructions(definition)}";

    private static string Introduction(WorkflowTask task, string where)
        => $"You are the independent REVIEWER of a finished piece of work (review round {task.Reviews.Length + 1}). You did not write it and you have no memory of how it was written. Judge it from the authoritative task state ({where}, and in the task context) and from the repository itself.";

    private static string Instructions(DirectTaskDefinition definition)
    {
        var text = new StringBuilder();

        text.AppendLine("== How to review ==");
        text.AppendLine($"Workspace: {definition.WorkspacePath} (a Git repository). It holds the candidate you judge: you may read it and run commands in it, and you must not change it.");
        text.AppendLine("This is a judgment of the work, not another verification. Decide whether the implementation correctly and completely does what the task as it now stands (as first given, with every later change recorded in the task context) and any approved WHAT or HOW require, and whether it introduces a real defect.");
        text.AppendLine("Block only on a concrete, evidenced problem: wrong or missing behaviour against the requirement, a real bug, a regression, an unsafe or incorrect edge case that matters here, or a gap the controller's verification does not cover and that you can show.");
        text.AppendLine("Do NOT block on style, naming, formatting, harmless refactors, speculation, or because you would have designed it differently. Do not reopen the approved WHAT or HOW: judge the work against them. If the evidence shows an approved stage is itself wrong, or something only the human can decide is unsettled, say so as a finding and the working agent will route it; do not decide it yourself.");
        text.AppendLine("Inspect the code and the changes. Where a concrete question needs it, run a targeted command (a check, a build, a test, the program itself); there is no need to repeat the whole verification.");
        text.AppendLine(ContextRenderer.CandidateRule("review"));
        text.AppendLine();
        text.AppendLine("== How to answer ==");
        text.AppendLine($"When you have decided, call the `{AgentReviewSubmissionTool}` tool exactly once. That is the only way your review is recorded; text you write in the conversation is not read.");
        text.AppendLine("- verdict: PASS (the work is acceptable; findings must be empty) or CHANGES_REQUIRED (at least one finding).");
        text.AppendLine($"- summary: your overall judgment in a few sentences (at most {ReviewReport.MaxSummaryLength} characters).");
        text.AppendLine($"- findings: up to {ReviewReport.MaxFindings}, each with title, evidence (what you saw, where), impact (why it matters), recommendation (what to change) and an optional location (file:line). Keep them specific and few; do not pad.");
        text.AppendLine($"- notes: optional non-blocking remarks (at most {ReviewReport.MaxNotesLength} characters). They never prevent completion.");
        text.Append("Submit once. Do nothing after submitting.");

        return text.ToString();
    }

    /// <summary>Sent to the same reviewer session when its turn ended without a submitted report.</summary>
    public static string NotSubmitted()
        => $"Your turn ended without a review being recorded. Reach your verdict and call the `{AgentReviewSubmissionTool}` tool exactly once with verdict, summary and findings. Nothing else records a review.";

    /// <summary>The delta sent to the ORIGINAL working conversation when the review required changes: only the authoritative findings, never the reviewer's conversation.</summary>
    public static string Findings(Review review, bool recovering = false)
    {
        ArgumentNullException.ThrowIfNull(review);

        var text = new StringBuilder();

        if (recovering)
        {
            text.AppendLine("A previous attempt at addressing these review findings was interrupted by a runtime failure and may already have changed the working tree. Inspect the current workspace first and preserve any correct work already completed.");
            text.AppendLine();
        }

        text.AppendLine("Independent REVIEW found:");
        text.AppendLine(ContextRenderer.Findings(review));
        text.AppendLine();
        text.Append("Address these findings against the current authoritative semantics and repository. If a finding reveals that an approved WHAT/HOW is no longer valid, use the existing reclassification mechanism rather than silently changing semantics.");
        text.AppendLine();
        text.AppendLine();
        text.Append("If, after inspecting the repository, you conclude a finding is mistaken, leave the workspace unchanged for it and finish; a fresh independent review will decide. You cannot mark a finding resolved.");

        return text.ToString();
    }

    /// <summary>How the agent is told it may ask for an independent review. Narrow on purpose: it only ever adds rigor.</summary>
    public static string RequestSignal { get; }
        = $"{AgentReviewRequestSignal.ToolName}: only for a risk that makes an independent review of your work worthwhile (a subtle change to shared behaviour, a security-relevant edit, a change whose correctness your own checks cannot show). It does not stop your turn and cannot be withdrawn. Not for routine work.";

    /// <summary>How a Worker is told it may recommend an independent review. The same signal as the Primary's: the controller decides, and the Worker approves nothing.</summary>
    public static string RecommendationSignal { get; }
        = $"{AgentReviewRequestSignal.ToolName}: recommend an independent review when you found a concrete reason a second judgment would add value (a hidden assumption, a requirement you are unsure of, an architecture or security concern, behaviour your checks cannot show, a need for specialist judgment). The controller decides and starts any reviewer: you approve nothing. It does not stop your turn and cannot be withdrawn. Not for routine work.";

    private const string AgentReviewSubmissionTool = AgentReviewSubmission.ToolName;
}
