using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Application.Direct;

/// <summary>Who a task packet is addressed to, which decides what it may do about execution.</summary>
internal enum PromptAudience
{
    /// <summary>The Primary of a task that performs execution itself.</summary>
    Primary,

    /// <summary>The Primary of an Adaptive task: it does the work, and may delegate when a separate session has a concrete job.</summary>
    AdaptivePrimary,

    /// <summary>The Primary of a task whose execution must be delegated: it owns the task and changes nothing.</summary>
    DelegatingPrimary,

    /// <summary>The Worker executing a delegation.</summary>
    Worker,
}

/// <summary>
/// The messages the direct path sends the agents that do the work. Deliberately short: the agent needs the objective,
/// its limits and what will be checked, not the workflow specification, and it is never asked to produce
/// workflow state. Prompts are single-line-safe text (no leading slash, no markup the host would interpret).
/// </summary>
internal static class DirectPathPrompts
{
    private const int MaxOutputCharsPerStream = 1500;

    /// <summary>The first message of a task: its context, then its limits, its checks and the signals offered.</summary>
    /// <param name="context">What the Primary is given to take up the task (<see cref="ContextProjection.Complete"/>).</param>
    /// <param name="mayAskForClarification">True when the runtime gave this session the clarification capability, so the agent is told when it may use it.</param>
    /// <param name="mayProposeWhat">True when the runtime gave this session the WHAT capability, so the agent is told when it may (or, for a task that requires it, must) use it.</param>
    /// <param name="mayProposeHow">The same for the HOW (design) capability.</param>
    public static string Initial(WorkflowTask task, DirectTaskDefinition definition, ContextPacket context, bool mayAskForClarification = false, bool mayProposeWhat = false, bool mayProposeHow = false, PromptAudience audience = PromptAudience.Primary)
        => Briefing(task, definition, context, RoleOf(audience), notice: null, mayAskForClarification, mayProposeWhat, mayProposeHow, audience);

    /// <summary>A briefing sent again after a runtime failure interrupted the first attempt: the agent may or may not have received it, so it is whole, and says so.</summary>
    public static string Interrupted(string initialPrompt)
        => "A previous attempt at this task was interrupted by a runtime failure and may already have changed the working tree. "
           + "Inspect the current workspace first and preserve any correct work already completed. The task follows; the workflow moves only on the workflow tools and the controller's own checks."
           + Environment.NewLine + Environment.NewLine + initialPrompt;

    /// <summary>What a Primary whose execution must be delegated is told it is.</summary>
    private const string DelegatingPrimaryRole =
        "You are the Primary of this task: you own it. You understand it, decide how it proceeds, ask, specify or design when that is needed, and hand its execution to a separate Worker: this task requires delegated execution.";

    /// <summary>
    /// The bias of an Adaptive task, stated to its Primary: the work stays in this session unless another one has a concrete job. A configured Worker profile, the
    /// size of the task or of the diff are named because they are exactly what must not cause a delegation.
    /// </summary>
    private const string AdaptiveComposition =
        "Work in this session by default. Materialize another intelligent session only when it has a concrete job that provides enough benefit to justify the handoff, context and orchestration cost. Do not delegate merely because a Worker profile exists, the task is non-trivial, or the diff is large.";

    private const string NoWorkerSelected = " No Worker profile is selected for this task, so delegating pauses the task until a person selects one.";

    private static string DelegationSignal(WorkflowTask task)
        => $"{Execution.AgentDelegationSignal.ToolName}: only when a separate Worker session has a concrete job here (specialization or a different tool or harness, deliberate context isolation, pressure on your context capacity, a bounded work unit worth splitting out, or replacing you after a genuine stall): call it once with a self-contained brief, the reason category and the reason, then stop. The Worker receives that brief, not this conversation, and what you already changed stays in the workspace."
           + (task.WorkerBinding is null ? NoWorkerSelected : string.Empty);

    /// <summary>A Worker never adds formal proof: what it learned goes back to the Primary, which writes any Proof Contract.</summary>
    private const string ProofNeedIsThePrimarys =
        " Use it too, before building further, when you find a consequential claim that ordinary checks cannot establish and that you think needs formal proof: name the claim. Any Proof Contract is the Primary's to write.";

    private static string HandbackSignal(WorkflowTask task)
        => $"{Execution.AgentHandbackSignal.ToolName}: you cannot complete the delegated work within its bounds, and nothing about the requirement or the approved strategy turned out to be wrong: say why, once, then stop. Use it also when the work needs no project change (it is already satisfied, or rightly changes nothing): give the concrete evidence, and never make an artificial edit. Ordinary difficulty, a failing check or a defect of your own is yours to repair."
           + (task.IsProveRequired ? string.Empty : ProofNeedIsThePrimarys);

    /// <summary>How the Primary is told that an unchanged project is a result only when it says so. A delegating Primary concludes it from its Worker's evidence.</summary>
    private static string NoChangeSignal(bool delegating)
        => $"{Execution.AgentNoChangeSignal.ToolName}: {(delegating ? "only after a Worker handed the work back with evidence that no project change is required, and you agree" : "only when you have established that the requested outcome already holds, or that the task rightly changes nothing in the project")}: report the category, why, and the concrete evidence, then stop. Ending with the project unchanged does not count as done without it, and it is never a way out of work that failed or that you could not do.";

    /// <summary>The one reminder sent when a turn ended with nothing changed and no conclusion that nothing should be.</summary>
    public static string NoChangeObserved(string? problem = null)
        => $"No project change was observed.{(problem is null ? string.Empty : $" Your no-change conclusion was not recorded: {problem}.")}"
           + Environment.NewLine + Environment.NewLine
           + $"If the requested outcome is already satisfied or requires no project change, report that explicitly with the `{Execution.AgentNoChangeSignal.ToolName}` workflow signal and supporting evidence. Otherwise continue the task.";

    private static string? RoleOf(PromptAudience audience)
        => audience == PromptAudience.DelegatingPrimary ? DelegatingPrimaryRole : null;

    /// <summary>A whole message to a conversation that is told the task: the context packet, then what holds for every turn of it.</summary>
    private static string Briefing(
        WorkflowTask task,
        DirectTaskDefinition definition,
        ContextPacket context,
        string? introduction,
        string? notice,
        bool mayAskForClarification,
        bool mayProposeWhat,
        bool mayProposeHow,
        PromptAudience audience)
    {
        var text = new StringBuilder();

        text.AppendLine(ContextRenderer.Render(context, introduction));

        if (notice is not null)
        {
            text.AppendLine();
            text.AppendLine(notice);
        }

        text.AppendLine();

        return AppendTaskBody(text, task, definition, mayAskForClarification, mayProposeWhat, mayProposeHow, audience);
    }

    /// <summary>
    /// How the agent is told about the WHAT stage. Once the task has one it is a hard rule: read what you need, write the specification files, propose, stop, change
    /// nothing else before approval. Until then it is the agent's choice and narrow on purpose: only for a task whose externally visible outcome is genuinely open
    /// (several plausible results a person would choose between), never for a task whose outcome is clear, so a simple task pays no planning cost. The agent opens
    /// the stage by reporting it (<see cref="Execution.AgentReclassificationSignal.ToolName"/>), and only then is told where to write. The tool names are part of
    /// the provider-neutral contract. Null when the task has no place to write a WHAT in.
    /// </summary>
    internal static string? WhatGuidance(WorkflowTask task, SpecificationLayout? layout, bool mayAskForClarification = true)
    {
        if (task.WhatApproved || layout is null)
            return null;

        var rule = NotAQuestion("WHAT", mayAskForClarification);

        if (WhatIsAgentChoice(task))
            return WhatSignal(rule);

        var write = $"{WhatText.Authoring(layout)} {WhatText.Submission()} Then stop and wait.";
        var fence = $"Until a person approves the WHAT, create, edit or delete no file outside `{layout.Change.Directory}/`.";

        if (task.LatestWhatGate is { } latestWhat && task.StatusOf(latestWhat) == GateStatus.Invalidated)
            return $"{ReopenedBecause(task)} Revise the WHAT. {write} {fence} {rule}";

        if (task.LatestWhatGate is not null)
            return $"Your WHAT proposal is not approved yet. Revise it. {write} {fence} {rule}";

        return $"This task requires a human-approved WHAT before anything is implemented. First read the repository as much as you need (reading and running diagnostics is fine). {write} {fence} {rule}";
    }

    private static string ReopenedBecause(WorkflowTask task)
        => task.Reclassifications.LastOrDefault(r => r.Stage == ReclassificationStage.What)?.Origin == ReclassificationOrigin.Controller
            ? "The files of the approved WHAT changed, so it is no longer approved."
            : "New evidence invalidated the approved WHAT.";

    /// <summary>
    /// True when the WHAT is the agent's own choice: the task has no WHAT stage. It is then offered as one line of the compact workflow-signals section instead of a
    /// directive paragraph.
    /// </summary>
    internal static bool WhatIsAgentChoice(WorkflowTask task) => !task.HasWhatStage;

    private static string WhatSignal(string rule)
        => $"{Execution.AgentReclassificationSignal.ToolName} with stage \"what\": only if the task's externally visible outcome is genuinely open (several plausible results a person would want to choose between): before changing anything, report what leaves it open, then stop; you are told where to write the WHAT a person approves. "
           + $"{rule} If the outcome is clear, do not use it.";

    /// <summary>The turn sent when a WHAT was proposed for a task that has no WHAT stage.</summary>
    public static string WhatStageNotOpen()
        => $"Your WHAT proposal was not recorded: this task has no WHAT stage. If a person must approve the outcome before anything is implemented, report that with the {Execution.AgentReclassificationSignal.ToolName} tool (stage \"what\") and stop; you are then told where to write the WHAT. Otherwise carry on with the task.";

    /// <summary>
    /// How the agent is told about the HOW stage. Once the task has one it is a hard rule exactly as for the WHAT: once the WHAT is approved, read what you need,
    /// write the change's design, propose, stop, change nothing else before approval. Until then it is the agent's choice and narrow on purpose: only for a design
    /// with materially different alternatives and consequential technical tradeoffs (architecture or API boundaries, persistence or migration, concurrency,
    /// security, compatibility, performance, a substantial cross-component change), never merely because the task is hard, touches many files, needs reading, or has
    /// one obvious maintainable approach, so a simple task pays no planning cost. The agent opens the stage by reporting it
    /// (<see cref="Execution.AgentReclassificationSignal.ToolName"/>), and only then is told where to write. It is not offered over a WHAT that is still to be
    /// approved: a design is made over an intent that is settled. Null when the task has no place to write a design in.
    /// </summary>
    internal static string? HowGuidance(WorkflowTask task, SpecificationLayout? layout, bool mayAskForClarification = true)
    {
        if (task.HowApproved || layout is null)
            return null;

        var rule = NotAQuestion("HOW", mayAskForClarification);

        if (HowIsAgentChoice(task))
            return HowSignal(rule);

        if (!task.HasHowStage)
            return null;

        if (!task.WhatSatisfied)
            return $"This task also requires a human-approved HOW (design). Do not write or propose it yet: it is written once the WHAT is approved, and proposed with the {Execution.AgentHowSignal.ToolName} tool.";

        var write = $"{HowText.Authoring(layout, task.HasWhatStage)} {HowText.Submission(task.HasWhatStage)} Then stop and wait.";
        var fence = $"Until a person approves the HOW, create, edit or delete no file outside `{layout.Change.Directory}/`.";

        if (task.LatestHowGate is { } latestHow && task.StatusOf(latestHow) == GateStatus.Invalidated)
            return $"{HowReopenedBecause(task, latestHow)} Revise the design. {write} {fence} {rule}";

        if (task.LatestHowGate is not null)
            return $"Your HOW proposal is not approved yet. Revise the design. {write} {fence} {rule}";

        return $"This task requires a human-approved HOW (design) before anything is implemented. First read the repository as much as you need (reading and running diagnostics is fine). {write} {fence} {rule}";
    }

    private static string HowReopenedBecause(WorkflowTask task, Gate gate)
    {
        var invalidation = task.InvalidationOf(gate)!;

        if (invalidation.Cause != GateInvalidationCause.Reclassification)
        {
            return gate.How!.Artifacts.Basis.What is null
                ? "The HOW approved before was designed without the WHAT this task now has, so it is no longer approved."
                : "The HOW approved before was designed against a WHAT that has since been replaced, so it is no longer approved.";
        }

        return task.Reclassifications.First(r => r.Id == invalidation.Reclassification).Origin == ReclassificationOrigin.Controller
            ? "The files of the approved HOW changed, so it is no longer approved."
            : "New evidence invalidated the approved HOW.";
    }

    /// <summary>True when the HOW is the agent's own choice (see <see cref="WhatIsAgentChoice"/>): the task has no HOW stage and no WHAT still to be approved.</summary>
    internal static bool HowIsAgentChoice(WorkflowTask task) => !task.HasHowStage && task.WhatSatisfied;

    private static string HowSignal(string rule)
        => $"{Execution.AgentReclassificationSignal.ToolName} with stage \"how\": only if the design is consequential (materially different approaches with real technical tradeoffs, such as architecture or API boundaries, persistence, concurrency, security, compatibility, or a substantial cross-component change expensive to redo): before changing anything, report what makes it so, then stop; you are told where to write the design a person approves. "
           + $"{rule} Do not use it merely because the task is difficult, touches many files, or needs you to read code, nor when one obvious maintainable approach exists.";

    /// <summary>The turn sent when a HOW was proposed for a task that has no HOW stage.</summary>
    public static string HowStageNotOpen()
        => $"Your HOW proposal was not recorded: this task has no HOW stage. If a person must approve the design before anything is implemented, report that with the {Execution.AgentReclassificationSignal.ToolName} tool (stage \"how\") and stop; you are then told where to write it. Otherwise carry on with the task.";

    /// <summary>
    /// The stage semantics, stated once for both proposals: a WHAT or HOW is a contract a person approves, never a place to ask. A decision only a person can make that the task
    /// leaves open is resolved first, with the clarification tool when this runtime offers it; asking it inside a proposal, or leaving it for the person's feedback on the proposal,
    /// is not allowed. No wording of a proposal is ever parsed for this: it is guidance to the agent, and the human keeps every decision.
    /// </summary>
    private static string NotAQuestion(string stage, bool mayAskForClarification)
        => $"A {stage} proposal is a contract a person approves, not a question: it must not leave open a decision that only a person can make."
           + (mayAskForClarification
               ? $" If one is still open, call the {Execution.AgentClarificationSignal.ToolName} tool first, and propose the {stage} once it is answered."
               : string.Empty);

    /// <summary>The turn sent when a task whose HOW is due finished a turn without proposing one and without changing anything.</summary>
    public static string HowReminder(WorkflowTask task, SpecificationLayout layout)
        => $"You finished without proposing the HOW, and this task needs a person to approve the design before anything is implemented. If it is not written yet: {HowText.Authoring(layout, task.HasWhatStage)} "
           + $"{HowText.Submission(task.HasWhatStage)} Change no file outside `{layout.Change.Directory}/`, then stop.";

    /// <summary>The turn sent when a task that needs a WHAT finished a turn without proposing one and without changing anything.</summary>
    public static string WhatReminder(SpecificationLayout layout)
        => $"You finished without proposing the WHAT, and this task needs a person to approve it before anything is implemented. If its files are not written yet: {WhatText.Authoring(layout)} "
           + $"{WhatText.Submission()} Change no file outside `{layout.Change.Directory}/`, then stop.";

    /// <summary>The turn sent when a WHAT or HOW proposal could not be recorded for a reason its author can repair.</summary>
    /// <param name="stage">The stage as it is called.</param>
    /// <param name="tool">The tool that proposes it.</param>
    public static string ProposalNotRecorded(string stage, string tool, SpecificationLayout layout, string problem)
        => $"Your {stage} proposal was not recorded: {problem} Nothing is awaiting approval. Repair the files under `{layout.Change.Directory}/` or the call, then call the {tool} tool again, once, and stop.";

    /// <summary>
    /// How the agent is told it may ask for a human-owned answer. Narrow on purpose: it is for a missing or ambiguous requirement that the repository cannot settle and
    /// that materially changes the work, never for permissions, never for details the agent can reasonably decide, and it is used once and followed by stopping.
    /// The tool name is part of the provider-neutral contract (<see cref="Execution.AgentClarificationSignal.ToolName"/>); how it is delivered is the runtime's business.
    /// </summary>
    private static readonly string ClarificationSignal =
        $"{Execution.AgentClarificationSignal.ToolName}: a requirement this task depends on is missing or ambiguous, the repository cannot settle it, and the answer would materially change the work: ask once with the question and why it matters, then stop and wait for the answer. "
        + "A decision only a person can make (a product or requirement choice) that the task leaves open is asked with this tool BEFORE you propose any WHAT or HOW and before you implement; "
        + "a person's feedback on a proposal that already exists is not a substitute for asking it. "
        + "Not for permissions, for details you can reasonably decide yourself, or for what the repository already answers.";

    /// <summary>
    /// How the agent is told it may report new evidence. Narrow on purpose: only for something it learned while working (by reading, running or observing) that makes
    /// an assumption a settled or never-opened stage rests on no longer hold, never for an ordinary failure it can repair inside the strategy it already has, and used once
    /// and followed by stopping. It can only ask for more consideration, never less. The tool name is part of the provider-neutral contract
    /// (<see cref="Execution.AgentReclassificationSignal.ToolName"/>). It names no particular kind of evidence and no hidden fact.
    /// </summary>
    private static string ReclassificationSignal(WorkflowTask task)
        => $"{Execution.AgentReclassificationSignal.ToolName}: new evidence that an assumption behind {ContextRenderer.Assumptions(task.WhatApproved, task.HowApproved)} is no longer true, so that following it would be wrong or expensive to redo: report it once with the earliest stage to reconsider (\"how\" if only the design is affected, \"what\" if the intent is), then stop and wait. Not for a failure you can repair within your approach.";

    /// <summary>
    /// The opening of the compact workflow-signals section. The signals are optional capabilities: work that is clear and fully specified uses none and simply proceeds to
    /// implementation and verification, which is stated first so that offering the signals never reads as a step the agent must take. The details of each signal's fields
    /// are in the tool's own description and are not repeated here.
    /// </summary>
    private const string SignalsIntro = "Workflow signals are optional. If the task is clear and fully specified, use none: just do the work, run the checks and finish. Use one only in these cases (once; the details of each are in its tool description):";

    private const string DelegatingSignalsIntro = "Workflow signals besides delegating are optional. If the task is clear and fully specified, use none: delegate it. Use one only in these cases (once; the details of each are in its tool description):";

    /// <summary>
    /// Said once after the signals. The controller, not the agent's text, owns what happens after a signal that stops the agent: the wait, the person's decision and the
    /// resume. A decision reaches the agent only when the controller resumes the conversation, so nothing the agent writes approves or answers anything.
    /// </summary>
    private const string SignalsController = "After a signal that stops you the controller owns the wait and the resume: a person's decision reaches you only when the conversation is resumed, and nothing you write approves or answers anything.";

    /// <summary>
    /// What is new right after the controller recorded a reclassification: what it invalidated or made required, and exactly what to do next. Whether the
    /// workspace holds provisional work is part of the context sent with it. No transcript is replayed.
    /// </summary>
    /// <param name="task">The task as it stands with the reclassification recorded, which decides what is proposed next.</param>
    public static string ReclassificationRecorded(Reclassification reclassification, WorkflowTask task, SpecificationLayout? layout, bool recovering = false)
    {
        var text = new StringBuilder();
        var effect = ReclassificationText.Effect(task, reclassification);
        var recorded = reclassification.Origin == ReclassificationOrigin.Controller
            ? $"The controller observed that the approved {reclassification.StageName} no longer matches the project files, and recorded it: {effect}."
            : $"Your report of new evidence was recorded: {effect}.";

        text.AppendLine(recovering ? $"{recorded} A previous attempt to continue was interrupted by a runtime failure." : recorded);

        if (reclassification.Origin == ReclassificationOrigin.Controller)
            text.AppendLine($"What was observed: {reclassification.Evidence.Trim()}");

        text.Append(ReclassificationConsequences(reclassification, task, layout));

        return text.ToString();
    }

    /// <summary>What a recorded reclassification leaves no longer current, and the proposal to make next.</summary>
    internal static string ReclassificationConsequences(Reclassification reclassification, WorkflowTask task, SpecificationLayout? layout)
    {
        var files = layout ?? throw new InvalidOperationException("A reclassification is only accepted where the task's specification files have a place.");
        var text = new StringBuilder();
        var what = reclassification.Stage == ReclassificationStage.What;
        var invalidated = reclassification.InvalidatedGates.Length;

        // A stage whose approval the evidence invalidated is revised; one nothing had approved is written for the first time.
        var revises = task.Reopens(reclassification);

        text.AppendLine((what, revises) switch
        {
            (true, true) => invalidated > 1
                ? "The approved WHAT, and the HOW that was derived from it, are no longer current, and neither are the implementation and verification that rested on them."
                : "The approved WHAT is no longer current, and neither are the implementation and verification that rested on it.",
            (true, false) => invalidated == 0
                ? "A person must now approve a WHAT before anything is implemented."
                : "A person must now approve a WHAT before anything is implemented. The approved HOW is no longer current, and neither are the implementation and verification that rested on it.",
            (false, false) => "A person must now approve a HOW before anything is implemented.",
            (false, true) => task.HasWhatStage
                ? "The approved HOW is no longer current, and neither are the implementation and verification that rested on it. The WHAT still stands."
                : "The approved HOW is no longer current, and neither are the implementation and verification that rested on it.",
        });

        text.AppendLine();

        var outside = $"Change no file outside `{files.Change.Directory}/`, then stop and wait for a person to approve it";

        if (what)
        {
            var write = revises ? "Revise the WHAT so that it takes the new evidence into account." : "Write the WHAT, taking that evidence into account.";

            text.Append($"{write} {WhatText.Authoring(files)} {WhatText.Submission()} {outside} (the HOW is requested afterwards).");
        }
        else
        {
            var write = revises ? "Revise the design so that it takes the new evidence into account." : "Write the design, taking that evidence into account.";

            text.Append($"{write} {HowText.Authoring(files, task.HasWhatStage)} {HowText.Submission(task.HasWhatStage)} {outside}.");
        }

        return text.ToString();
    }

    private const string UnderWay =
        "This task is already under way. You are a new session and remember nothing of it, and nothing needs you to: what the task asks and what was decided about it are in its authoritative state, and any work already done is in the working tree. Continue from them.";

    /// <summary>The first message of a new conversation that takes up a task already under way. No earlier transcript is replayed.</summary>
    /// <param name="context">What the Primary is given to take up the task (<see cref="ContextProjection.Complete"/>).</param>
    public static string FreshContinuation(WorkflowTask task, DirectTaskDefinition definition, ContextPacket context, bool recovering, bool mayAskForClarification, bool mayProposeWhat = false, bool mayProposeHow = false, PromptAudience audience = PromptAudience.Primary)
    {
        var introduction = RoleOf(audience) is { } role ? $"{role}{Environment.NewLine}{Environment.NewLine}{UnderWay}" : UnderWay;

        return Briefing(task, definition, context, introduction, recovering ? InterruptedAttempt : null, mayAskForClarification, mayProposeWhat, mayProposeHow, audience);
    }

    /// <summary>The change a new conversation is there to act on, in the words recorded: the task context holds it as it holds every earlier one.</summary>
    public static string JustRecorded(TaskContextEntry entry)
        => $"What was recorded last, and what the work now answers:{Environment.NewLine}{TaskContextText.Entry(entry)}";

    /// <summary>
    /// What a resumed conversation is sent after an interrupted attempt: what is new, and then a whole briefing, because the controller cannot know that this
    /// conversation ever received what it was sent before.
    /// </summary>
    public static string Recovered(string message, WorkflowTask task, DirectTaskDefinition definition, ContextPacket context, bool mayAskForClarification, bool mayProposeWhat, bool mayProposeHow, PromptAudience audience)
        => message
           + Environment.NewLine + Environment.NewLine
           + "The task follows as the controller holds it now; it takes precedence over anything earlier in this conversation."
           + Environment.NewLine + Environment.NewLine
           + Briefing(task, definition, context, RoleOf(audience), notice: null, mayAskForClarification, mayProposeWhat, mayProposeHow, audience);

    /// <summary>
    /// What is new when the human approved the WHAT, in a conversation that knows the task and its own proposal. The anchor of the approved files is part of the
    /// context sent with it.
    /// </summary>
    /// <param name="designUnder">
    /// Where the design is written, when the HOW stage is still unsatisfied: the agent is then told, in so many words, that the WHAT is approved but implementation
    /// is not yet permitted, so it cannot implement between the required stages. Null when no HOW is due.
    /// </param>
    public static string ResumedWhatApproved(bool recovering = false, SpecificationLayout? designUnder = null, bool mayAskForClarification = false)
    {
        var text = new StringBuilder();

        text.AppendLine(recovering
            ? "The WHAT proposal was approved. A previous attempt to continue was interrupted by a runtime failure."
            : "The WHAT proposal was approved.");

        if (designUnder is not null)
        {
            text.Append($"The WHAT is approved. HOW approval is still required: do not implement yet. {HowText.Authoring(designUnder, againstWhat: true)} {HowText.Submission(againstWhat: true)} Change no file outside `{designUnder.Change.Directory}/`, then stop. {NotAQuestion("HOW", mayAskForClarification)}");

            return text.ToString();
        }

        text.Append(recovering
            ? "Inspect the current workspace first and preserve any correct work already completed before the interruption. Continue from the current workspace."
            : "Continue from the current workspace.");

        return text.ToString();
    }

    /// <summary>
    /// What is new when the human approved the HOW: the fact and the instruction to implement the design, whose anchor is part of the context sent with it.
    /// </summary>
    public static string ResumedHowApproved(bool recovering = false)
        => recovering
            ? "The HOW proposal was approved. A previous attempt to continue was interrupted by a runtime failure." + Environment.NewLine
              + "Inspect the current workspace first and preserve any correct work already completed before the interruption. Continue from the current workspace, implementing that design."
            : "The HOW proposal was approved." + Environment.NewLine + "Continue from the current workspace, implementing that design.";

    /// <summary>
    /// The turn sent into the RESUMED conversation after the human sent the HOW back: only the feedback, and the instruction to revise the design and not
    /// implement yet.
    /// </summary>
    public static string ResumedHowChanges(WorkflowTask task, string feedback, SpecificationLayout layout, bool recovering = false)
    {
        var text = new StringBuilder();

        text.AppendLine(recovering
            ? "The human requested changes to the HOW proposal. A previous attempt to continue was interrupted by a runtime failure."
            : "The human requested changes to the HOW proposal:");
        text.AppendLine("<<<");
        text.AppendLine(feedback.Trim());
        text.AppendLine(">>>");
        text.AppendLine();
        text.Append($"Revise the capability designs under `{layout.Change.Directory}/specs/<capability>/design.md`. {HowText.Submission(task.HasWhatStage)} Then stop. Do not implement yet.");

        return text.ToString();
    }

    /// <summary>
    /// The turn sent into the RESUMED conversation after the human sent the WHAT back: only the feedback, and the instruction not to implement yet.
    /// </summary>
    public static string ResumedWhatChanges(string feedback, SpecificationLayout layout, bool recovering = false)
    {
        var text = new StringBuilder();

        text.AppendLine(recovering
            ? "The human requested changes to the WHAT proposal. A previous attempt to continue was interrupted by a runtime failure."
            : "The human requested changes to the WHAT proposal:");
        text.AppendLine("<<<");
        text.AppendLine(feedback.Trim());
        text.AppendLine(">>>");
        text.AppendLine();
        text.Append($"Revise the WHAT files under `{layout.Change.Directory}/`. {WhatText.Submission()} Then stop. Do not implement yet.");

        return text.ToString();
    }

    /// <summary>
    /// The turn sent into the RESUMED conversation after the human answered the agent's question. The agent already knows the task, its limits and its own work (and
    /// asked the question), so this carries only the new fact: the answer, with the question it answers so it cannot be applied to the wrong one.
    /// </summary>
    public static string ResumedClarification(ClarificationRequest question, string answer, bool recovering = false)
    {
        var text = new StringBuilder();

        text.AppendLine(recovering
            ? "Continue the task using the person's answer to your question. A previous attempt to continue was interrupted by a runtime failure."
            : "The person answered your question.");
        text.AppendLine($"Question: {question.Question}");
        text.AppendLine("Answer, verbatim:");
        text.AppendLine("<<<");
        text.AppendLine(answer.Trim());
        text.AppendLine(">>>");
        text.AppendLine();
        text.Append(recovering
            ? "Inspect the current workspace first and preserve any correct work already completed before the interruption. Continue the task with this answer."
            : "Continue the task from the current workspace, using this answer.");

        return text.ToString();
    }

    /// <summary>
    /// The turn sent into the RESUMED conversation after the human requested changes. The agent already knows the task, its limits and its own earlier work,
    /// so this carries only what is new: the feedback and where the work now stands. The original task is not sent again and no transcript is replayed.
    /// </summary>
    public static string ResumedRequestedChanges(string feedback, bool recovering = false)
    {
        var text = new StringBuilder();

        if (recovering)
        {
            // A retry after a runtime failure. This conversation may already hold the original instruction (the runtime cannot say), so the requirement is
            // restated in full, as the single authoritative statement of this semantic revision, together with how to treat what is already in the workspace.
            text.AppendLine("Continue addressing the current human-requested changes. A previous attempt was interrupted by a runtime failure.");
            text.AppendLine("The authoritative feedback for this semantic revision is:");
            text.AppendLine("<<<");
            text.AppendLine(feedback.Trim());
            text.AppendLine(">>>");
            text.AppendLine();
            text.Append("Inspect the current workspace first and preserve any correct work already completed before the runtime interruption.");

            return text.ToString();
        }

        text.AppendLine("The human requested changes to the previous result:");
        text.AppendLine("<<<");
        text.AppendLine(feedback.Trim());
        text.AppendLine(">>>");
        text.AppendLine();
        text.Append("Continue working from the current workspace.");

        return text.ToString();
    }

    /// <summary>What a person said while the stage it was said under has since been reopened: passed on, without asking for the work it was said about.</summary>
    /// <param name="stage">The reopened stage, as it is called.</param>
    public static string AlsoSaid(string text, string stage)
        => $"A person also added the following before the {stage} was reopened, verbatim. Take it into account in the revised {stage}:{Environment.NewLine}<<<{Environment.NewLine}{text.Trim()}{Environment.NewLine}>>>";

    internal const string InterruptedAttempt =
        "A previous attempt at these changes was interrupted by a runtime failure and may already have changed the working tree. "
        + "Inspect the current workspace first and preserve any correct work already completed before the interruption.";

    /// <summary>What no agent of a task may do, whatever its role.</summary>
    internal const string Prohibitions = "Do not commit, push, create or switch branches, stash, reset, publish, release or deploy. Do not use the network.";

    /// <summary>Which audience the Primary or the Worker of a task is.</summary>
    internal static PromptAudience AudienceOf(AgentSessionPurpose role, DelegationOrigin? delegation)
        => (role, delegation) switch
        {
            (AgentSessionPurpose.Worker, _) => PromptAudience.Worker,
            (_, DelegationOrigin.Adaptive) => PromptAudience.AdaptivePrimary,
            (_, DelegationOrigin.UserForced) => PromptAudience.DelegatingPrimary,
            _ => PromptAudience.Primary,
        };

    /// <summary>What a Primary is and how it carries out its work, as a message that takes up the task says it.</summary>
    internal static string PrimaryGuidance(WorkflowTask task, DirectTaskDefinition definition, bool maySignal, PromptAudience audience)
    {
        var text = new StringBuilder();

        if (RoleOf(audience) is { } role)
        {
            text.AppendLine(role);
            text.AppendLine();
        }

        AppendGuidance(text, task, definition, maySignal, maySignal, maySignal, audience);

        return text.ToString();
    }

    /// <summary>How a Worker works, and the workflow signals the runtime offers it as the task stands.</summary>
    internal static void AppendWorkerGuidance(StringBuilder text, WorkflowTask task, DirectTaskDefinition definition, bool maySignal)
        => AppendGuidance(text, task, definition, maySignal, mayProposeWhat: false, mayProposeHow: false, PromptAudience.Worker);

    internal static string AppendTaskBody(StringBuilder text, WorkflowTask task, DirectTaskDefinition definition, bool mayAskForClarification, bool mayProposeWhat, bool mayProposeHow, PromptAudience audience = PromptAudience.Primary)
    {
        AppendRules(text, task, definition, audience == PromptAudience.DelegatingPrimary);
        AppendGuidance(text, task, definition, mayAskForClarification, mayProposeWhat, mayProposeHow, audience);

        return text.ToString();
    }

    /// <summary>Where the work happens, what it is held to and what the controller checks.</summary>
    private static void AppendRules(StringBuilder text, WorkflowTask task, DirectTaskDefinition definition, bool delegating)
    {
        text.AppendLine(delegating
            ? $"Workspace: {definition.WorkspacePath} (a Git repository). Read it as much as you need; you implement nothing in it: a Worker does the work."
            : $"Workspace: {definition.WorkspacePath} (a Git repository). Work only inside it.");

        if (definition.Scope.AllowedPaths.Count > 0)
            text.AppendLine($"{(delegating ? "The work may" : "You may")} change only: {string.Join(", ", definition.Scope.AllowedPaths)}.");

        if (definition.Scope.ProtectedPaths.Count > 0)
            text.AppendLine($"{(delegating ? "The work must" : "You must")} not change: {string.Join(", ", definition.Scope.ProtectedPaths)}.");

        text.AppendLine(Prohibitions);

        if (task.Authority.ReservedForHuman.Count > 0)
            text.AppendLine($"Reserved for a human, never do these: {string.Join(", ", task.Authority.ReservedForHuman)}.");

        text.AppendLine();

        if (definition.Checks.Count == 0)
        {
            text.AppendLine($"This project defines no verification check, so the controller cannot verify {(delegating ? "the" : "your")} work by running commands. A person will judge the result.");
        }
        else
        {
            text.AppendLine($"After {(delegating ? "the Worker finishes" : "you finish")}, the controller independently runs these checks and decides whether the task is complete:");
            foreach (var check in definition.Checks)
                text.AppendLine($"- {check.Id}: {check.Description}");
        }

        if (!string.IsNullOrWhiteSpace(definition.OperatingNotes))
        {
            text.AppendLine();
            text.AppendLine(definition.OperatingNotes.Trim());
            text.AppendLine();
        }
    }

    /// <summary>How the role works, and the workflow signals the runtime offers it as the task stands.</summary>
    private static void AppendGuidance(StringBuilder text, WorkflowTask task, DirectTaskDefinition definition, bool mayAskForClarification, bool mayProposeWhat, bool mayProposeHow, PromptAudience audience)
    {
        var delegating = audience == PromptAudience.DelegatingPrimary;

        if (delegating)
        {
            text.AppendLine();
            text.Append($"When nothing remains to be asked, proposed or approved, call the {Execution.AgentDelegationSignal.ToolName} tool once with the smallest self-contained brief that lets a Worker do exactly what is asked (what to do and where, what must stay true, how to confirm it), then stop. Delegate even when the task is trivial or changes nothing, and do not add stages, reviews or proof it does not need. Nothing is done until you delegate.");
        }
        else
        {
            text.AppendLine(definition.Checks.Count == 0
                ? "Gather whatever evidence is possible here that the work does what was asked. Before you finish, say what you did to confirm it, what you could not confirm, and how a person can check it."
                : "Run what you can yourself first. Your own report does not count; the controller's result does.");
            text.AppendLine();
            text.Append("Work autonomously until the task is done or you are genuinely blocked. ");
            text.Append("If finishing would require anything outside this scope, stop and say so instead of doing it.");
        }

        if (audience == PromptAudience.AdaptivePrimary && mayAskForClarification)
        {
            text.AppendLine();
            text.AppendLine();
            text.Append(AdaptiveComposition);
        }

        // The optional workflow signals are one compact section (a line per signal the runtime offered and the task state allows); a directive that is specific to the task's
        // state (a stage the human required, a proposal being revised, a contract the task forces) keeps its own paragraph after it.
        var signals = new List<string>();
        var directives = new List<string>();

        if (mayAskForClarification)
        {
            signals.Add(ClarificationSignal);
            signals.Add(ReclassificationSignal(task));
        }

        if (mayAskForClarification && audience == PromptAudience.AdaptivePrimary)
            signals.Add(DelegationSignal(task));

        if (mayAskForClarification && audience == PromptAudience.Worker)
            signals.Add(HandbackSignal(task));

        if (mayAskForClarification && audience != PromptAudience.Worker)
            signals.Add(NoChangeSignal(delegating));

        // asking for an independent review is only worth offering when the task does not already require one (a requested one cannot be withdrawn, and a required one is not the agent's to ask for).
        if (mayAskForClarification && !task.IsReviewRequired)
            signals.Add(audience == PromptAudience.Worker ? ReviewPrompts.RecommendationSignal : ReviewPrompts.RequestSignal);

        // Writing the Proof Contract, which is also how formal proof is added, is deciding the workflow path: the Primary's, never the Worker's.
        if (mayAskForClarification && audience != PromptAudience.Worker)
        {
            // a task that forces PROVE tells the agent to write the Proof Contract; otherwise formal proof is offered only while it is not yet required (a requested one cannot be withdrawn).
            if (task.IsProveRequired && task.IsProofContractMissing)
                directives.Add(ProofPrompts.RequiredGuidance(task, definition, delegating));
            else if (!task.IsProveRequired)
                signals.Add(ProofPrompts.RequestSignal(task, definition));
        }

        if (mayProposeWhat && WhatGuidance(task, definition.Specification, mayAskForClarification) is { } whatGuidance)
            (WhatIsAgentChoice(task) ? signals : directives).Add(whatGuidance);

        if (mayProposeHow && HowGuidance(task, definition.Specification, mayAskForClarification) is { } howGuidance)
            (HowIsAgentChoice(task) ? signals : directives).Add(howGuidance);

        if (signals.Count > 0)
        {
            text.AppendLine();
            text.AppendLine();
            text.AppendLine(delegating ? DelegatingSignalsIntro : SignalsIntro);

            foreach (var signal in signals)
                text.AppendLine($"- {signal}");

            text.AppendLine();
            text.Append(SignalsController);
        }

        foreach (var directive in directives)
        {
            text.AppendLine();
            text.AppendLine();
            text.Append(directive);
        }
    }

    public static string Repair(
        IReadOnlyList<ScopeViolation> scopeViolations,
        IReadOnlyList<CheckDiagnostic> diagnostics)
    {
        var text = new StringBuilder();

        text.AppendLine("Controller verification failed. Repair the implementation within the existing task scope. Do not broaden scope.");

        if (scopeViolations.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Out-of-scope changes (revert them, or stop if they are truly required):");
            foreach (var violation in scopeViolations)
                text.AppendLine($"- {violation.Path}: {violation.Reason}");
        }

        foreach (var diagnostic in diagnostics.Where(d => d.Outcome == VerificationOutcome.Failed))
        {
            text.AppendLine();
            text.AppendLine($"check: {diagnostic.CheckId}");
            text.AppendLine($"result: {diagnostic.Summary}");

            if (!string.IsNullOrWhiteSpace(diagnostic.OutputTail))
            {
                text.AppendLine("output:");
                text.AppendLine(diagnostic.OutputTail.TrimEnd());
            }
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>The last <see cref="MaxOutputCharsPerStream"/> characters of stdout and, if present, of stderr.</summary>
    public static string OutputTail(string stdOutTail, string stdErrTail)
    {
        var text = new StringBuilder();

        AppendTail(text, stdOutTail);
        if (!string.IsNullOrWhiteSpace(stdErrTail))
        {
            if (text.Length > 0)
                text.AppendLine();

            text.AppendLine("stderr:");
            AppendTail(text, stdErrTail);
        }

        return text.ToString().TrimEnd();
    }

    private static void AppendTail(StringBuilder text, string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
            return;

        text.Append(trimmed.Length <= MaxOutputCharsPerStream ? trimmed : "..." + trimmed[^MaxOutputCharsPerStream..]);
    }
}
