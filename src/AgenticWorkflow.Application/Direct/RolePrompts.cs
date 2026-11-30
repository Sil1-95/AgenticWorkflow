using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Reviews;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Direct;

/// <summary>
/// What is said only because a task's execution may move between the Primary and a Worker: the Worker's context packet, and what the Primary is told when the work
/// returns to it. Neither is ever sent the other conversation's transcript.
/// </summary>
internal static class RolePrompts
{
    /// <summary>Appended to what a resumed Primary is told where the task requires delegation: the work it asks for is done by a Worker.</summary>
    private const string DelegatingDirective =
        $"This task requires delegated execution: implement nothing yourself; the only files you may write are specification files you are asked to write. Where this asks you to implement, repair or continue the work, delegate it instead: once everything the task requires is approved, call the {AgentDelegationSignal.ToolName} tool once with a brief, then stop.";

    /// <summary><paramref name="delta"/> as a resumed Primary is sent it, with the rule its task imposes.</summary>
    public static string WithDirective(PromptAudience audience, string delta)
        => audience == PromptAudience.DelegatingPrimary ? $"{delta}{Environment.NewLine}{Environment.NewLine}{DelegatingDirective}" : delta;

    /// <summary>
    /// The Worker's context packet for the active delegation: only authoritative state, never the Primary's conversation. A resumed Worker is told what happened
    /// since its previous delegation; a fresh one is told the task and everything since it began. Both are told the approved stages, the proof obligations, the
    /// state of the work, the open findings and the Primary's brief as they stand now.
    /// </summary>
    /// <param name="changedPaths">The workspace paths that differ from the state this stretch of work began with.</param>
    public static string Worker(WorkflowTask task, DirectTaskDefinition definition, IReadOnlyList<string> changedPaths, bool resumed, bool recovering, bool maySignal)
    {
        var delegation = task.ActiveDelegation ?? throw new InvalidOperationException("No delegation is active.");
        var text = new StringBuilder();

        if (resumed)
        {
            text.AppendLine(recovering
                ? "Continue the work delegated to you. A previous attempt was interrupted by a runtime failure."
                : "Further work of the same task is delegated to you.");
            text.AppendLine($"It is delegated under semantic revision {task.CurrentSemanticRevision.Ordinal}; what follows is current and takes precedence over anything earlier in this conversation.");
        }
        else
        {
            text.AppendLine($"Task: {definition.Objective}");
            text.AppendLine();
            text.AppendLine("You are the Worker for this task. The Primary, which owns the task, delegates the execution described below to you: do that work. What a person approved is settled; do not reopen it.");
            text.AppendLine($"Semantic revision: {task.CurrentSemanticRevision.Ordinal}.");
        }

        AppendApprovedStages(text, task);
        AppendProofObligations(text, task);

        // A resumed Worker already knows what was settled up to its previous delegation.
        var since = resumed && task.Delegations.Length > 1
            ? task.SemanticRevisions.First(r => r.Id == task.Delegations[^2].SemanticRevisionId).Ordinal
            : 0;

        var history = HumanInputHistory.Of(task).Where(e => e.Revision > since).ToList();

        if (history.Count > 0)
        {
            // Whether it fits is decided before a session is started on it; the text itself is never cut.
            HumanInputHistory.TryRender(history, out var historyText, toProposer: false);
            text.AppendLine();
            text.AppendLine(resumed
                ? "Since your previous delegation, oldest first; a later item takes precedence:"
                : "Since the task began, people have added the following, or new evidence was reported; oldest first, a later item takes precedence:");
            text.AppendLine(historyText);
        }

        AppendWorkState(text, task, changedPaths);
        AppendOpenFindings(text, task);

        text.AppendLine();
        text.AppendLine("The Primary's brief:");
        text.AppendLine("<<<");
        text.AppendLine(delegation.Brief.Trim());
        text.AppendLine(">>>");

        if (delegation.Origin == DelegationOrigin.Adaptive)
            text.AppendLine($"Why it was delegated: {delegation.Rationale.Trim()}");

        if (recovering)
        {
            text.AppendLine();
            text.AppendLine(DirectPathPrompts.InterruptedAttempt);
        }

        text.AppendLine();

        return DirectPathPrompts.AppendTaskBody(text, task, definition, maySignal, mayProposeWhat: false, mayProposeHow: false, PromptAudience.Worker);
    }

    /// <summary>
    /// What a resumed Primary is sent for pending work: the delta it would be sent anyway, attributed truthfully when it was the Worker who asked or reported, with
    /// a handback it has not acted on, and followed by the rule its task imposes.
    /// </summary>
    public static string ForPrimary(WorkflowTask task, PendingHumanInput input, string delta, SpecificationLayout? layout, bool recovering, PromptAudience audience)
    {
        if (input.Reclassification is { Origin: ReclassificationOrigin.Agent } reported && WasWorking(task, reported.PriorSemanticRevisionId))
            return WithDirective(audience, WorkerReclassified(reported, task, layout, recovering));

        var askedByWorker = input.Kind == HumanInputKind.Clarification
            && task.Gates.FirstOrDefault(g => g.Id == input.Decision!.GateId) is { } gate
            && WasWorking(task, gate.SemanticRevisionId);

        var attribution = askedByWorker ? $"The Worker, executing your delegation, asked the question below.{Environment.NewLine}" : string.Empty;

        return WithDirective(audience, $"{attribution}{delta}{HandbackNote(task)}");
    }

    /// <summary>The unanswered handback of the current semantic revision, as a trailing paragraph; empty when there is none.</summary>
    public static string HandbackNote(WorkflowTask task)
        => task.Delegations is [.., { Handback: { } handback } latest] && latest.SemanticRevisionId == task.CurrentSemanticRevisionId
            ? $"{Environment.NewLine}{Environment.NewLine}{WorkerReturned(handback)}"
            : string.Empty;

    /// <summary>Appended to what a Primary is sent after an interrupted attempt, while no delegation is active.</summary>
    public static string NothingDelegated()
        => $"{Environment.NewLine}{Environment.NewLine}No delegation is active and no Worker is doing any work. If you called {AgentDelegationSignal.ToolName} just before the interruption, it was not recorded, whatever was shown when you called it: decide again how the work proceeds.";

    /// <summary>The turn sent to the Primary when its Worker handed the delegation back.</summary>
    public static string WorkerReturned(ExecutionHandback handback)
    {
        var text = new StringBuilder();

        text.AppendLine("The Worker handed the delegated work back to you: it cannot complete it as delegated. Its reason, verbatim:");
        text.AppendLine("<<<");
        text.AppendLine(handback.Reason.Trim());
        text.AppendLine(">>>");
        text.Append($"The workspace is kept as the Worker left it: inspect it first and preserve any correct work. Decide how the task continues; if a requirement or strategy turns out to be wrong, say so with the matching workflow signal. If its evidence shows that no project change is required and you agree, conclude it with {AgentNoChangeSignal.ToolName}, with that evidence. If the work needs formal proof that is not yet required, that is yours to decide: submit the Proof Contract with {AgentProveRequestSignal.ToolName} before the work goes further.");

        return text.ToString();
    }

    /// <summary>The turn sent to the Primary when its Worker reported new evidence: the evidence itself, which the Primary has not seen, and what it invalidated.</summary>
    public static string WorkerReclassified(Reclassification reclassification, WorkflowTask task, SpecificationLayout? layout, bool recovering = false)
    {
        var text = new StringBuilder();

        text.AppendLine($"The Worker, executing your delegation, reported new evidence and it was recorded: the {reclassification.StageName} is invalidated.");

        if (recovering)
            text.AppendLine("A previous attempt to continue was interrupted by a runtime failure.");

        text.AppendLine("Evidence, verbatim:");
        text.AppendLine("<<<");
        text.AppendLine(reclassification.Evidence.Trim());
        text.AppendLine(">>>");
        text.AppendLine($"Its reason: {reclassification.Reason.Trim()}");
        text.AppendLine();
        text.Append(DirectPathPrompts.ReclassificationConsequences(reclassification, task, layout));

        return text.ToString();
    }

    /// <summary>The turn sent when a Primary that must delegate ended a turn that left nothing to approve without delegating.</summary>
    public static string DelegationReminder()
        => $"You finished without delegating execution, so nothing is being done. This task requires delegated execution: implement nothing and change no file yourself. Call the {AgentDelegationSignal.ToolName} tool now, once, with a brief for the Worker (even if you expect little or no change), then stop. If something must still be asked or approved first, use the matching workflow signal instead. Only if a Worker already handed the work back with evidence that no project change is required, and you agree, conclude it with {AgentNoChangeSignal.ToolName}.";

    /// <summary>The one reminder sent to a Worker whose turn ended with nothing changed: the task-level conclusion is not its to draw.</summary>
    public static string WorkerLeftUnchanged()
        => $"No project change was observed.{Environment.NewLine}{Environment.NewLine}If the delegated work is already satisfied or requires no project change, call `{AgentHandbackSignal.ToolName}` with the concrete evidence, so that the Primary can conclude it; do not make an artificial edit. Otherwise continue the delegated work.";

    /// <summary>The turn sent when the Primary delegated a task that requires formal proof before writing its Proof Contract.</summary>
    public static string ContractBeforeDelegation(WorkflowTask task, DirectTaskDefinition definition, string? problem)
        => $"Your delegation was not recorded. {ProofPrompts.ContractMissing(task, definition, problem)} Then call the {AgentDelegationSignal.ToolName} tool again.";

    /// <summary>True when a Worker held the work of <paramref name="revision"/> when that revision ended: its latest delegation was never handed back.</summary>
    private static bool WasWorking(WorkflowTask task, SemanticRevisionId revision)
        => task.Delegations.LastOrDefault(d => d.SemanticRevisionId == revision) is { Handback: null };

    private static void AppendApprovedStages(StringBuilder text, WorkflowTask task)
    {
        if (task.ApprovedWhat is { } what)
            AppendBlock(text, "Approved WHAT:", WhatText.Anchor(what, forWork: true));

        if (task.ApprovedHow is { } how)
            AppendBlock(text, "Approved HOW:", HowText.Anchor(task, how, forWork: true));
    }

    private static void AppendProofObligations(StringBuilder text, WorkflowTask task)
    {
        if (task.CurrentProofContract is not { } contract)
            return;

        text.AppendLine();
        text.AppendLine("An independent prover will judge these claims of the Proof Contract; your work must make them true:");

        foreach (var claim in contract.Claims)
            text.AppendLine($"- {claim.Id}: {claim.Statement} (accepted when: {claim.AcceptanceCriterion})");
    }

    private static void AppendWorkState(StringBuilder text, WorkflowTask task, IReadOnlyList<string> changedPaths)
    {
        if (changedPaths.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("The working tree already holds changes; inspect them and preserve what is correct:");

            foreach (var path in changedPaths.Take(MaxListedPaths))
                text.AppendLine($"- {path}");

            if (changedPaths.Count > MaxListedPaths)
                text.AppendLine($"- and {changedPaths.Count - MaxListedPaths} more (see 'git status')");
        }

        if (task.IsImplementationCurrent && task.CurrentVerification is { } verification)
        {
            text.AppendLine();
            text.AppendLine("The controller's latest verification of the work:");

            foreach (var check in verification.Checks)
                text.AppendLine($"- {check.CheckId}: {check.Outcome} ({check.Summary})");
        }
    }

    private static void AppendOpenFindings(StringBuilder text, WorkflowTask task)
    {
        if (task.LatestReview is { Verdict: ReviewVerdict.ChangesRequired } review && review.SemanticRevisionId == task.CurrentSemanticRevisionId)
            AppendBlock(text, "Open findings of the independent review:", ReviewPrompts.Findings(review, recovering: false));

        if (task.LatestProof is { Verdict: not ProofVerdict.Pass } proof && proof.SemanticRevisionId == task.CurrentSemanticRevisionId)
            AppendBlock(text, "Open findings of the formal proof:", ProofPrompts.Findings(proof, recovering: false));

        // A redelegation of the same revision: the Worker is told why the work was returned before.
        if (task.Delegations is [.., { Handback: { } handback } previous, _] && previous.SemanticRevisionId == task.CurrentSemanticRevisionId)
            AppendBlock(text, "An earlier delegation of this work was handed back:", handback.Reason.Trim());
    }

    private static void AppendBlock(StringBuilder text, string heading, string body)
    {
        text.AppendLine();
        text.AppendLine(heading);
        text.AppendLine("<<<");
        text.AppendLine(body);
        text.AppendLine(">>>");
    }

    private const int MaxListedPaths = 40;
}
