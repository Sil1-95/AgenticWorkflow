using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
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

    private const string WorkerRole =
        "You are the Worker for this task. The Primary, which owns the task, delegates the execution described in its brief to you: do that work. What a person approved is settled; do not reopen it.";

    /// <summary>The Worker's message for the active delegation: its context, never the Primary's conversation, then what holds for every turn of it.</summary>
    /// <param name="context">What the Worker is given to take up the delegation (<see cref="ContextProjection.Complete"/>).</param>
    public static string Worker(WorkflowTask task, DirectTaskDefinition definition, ContextPacket context, bool resumed, bool recovering, bool maySignal)
    {
        var introduction = !resumed
            ? WorkerRole
            : $"{(recovering ? "Continue the work delegated to you. A previous attempt was interrupted by a runtime failure." : "Further work of the same task is delegated to you.")} What follows is current and takes precedence over anything earlier in this conversation.{ChangedSinceDelegation(task)}";
        var text = new StringBuilder();

        text.AppendLine(ContextRenderer.Render(context, introduction));

        // What changed the task since this conversation was last delegated to is read from the task context, except the change recorded last, which it is given.
        if (resumed && PreviousDelegationRevision(task) is not null)
        {
            text.AppendLine();
            text.AppendLine(DirectPathPrompts.JustRecorded(TaskContextProjector.Project(task).History[^1]));
        }

        if (recovering)
        {
            text.AppendLine();
            text.AppendLine(DirectPathPrompts.InterruptedAttempt);
        }

        text.AppendLine();

        return DirectPathPrompts.AppendTaskBody(text, task, definition, maySignal, mayProposeWhat: false, mayProposeHow: false, PromptAudience.Worker);
    }

    /// <summary>What the Worker is and how it carries out a delegation.</summary>
    public static string WorkerGuidance(WorkflowTask task, DirectTaskDefinition definition, bool maySignal)
    {
        var text = new StringBuilder();

        text.AppendLine(WorkerRole);
        text.AppendLine();
        DirectPathPrompts.AppendWorkerGuidance(text, task, definition, maySignal);

        return text.ToString();
    }

    /// <summary>Where a Worker delegated to before finds only what changed since its previous delegation; empty when nothing did.</summary>
    private static string ChangedSinceDelegation(WorkflowTask task)
    {
        if (PreviousDelegationRevision(task) is not { } ordinal)
            return string.Empty;

        return $" Your previous delegation was made at semantic revision {ordinal}; what changed the task after it is in the task context (view \"{TaskContextPages.HistorySection}\", cursor \"history:{ordinal}\").";
    }

    /// <summary>The semantic revision of the delegation before the current one, when the task has changed since; otherwise null.</summary>
    private static int? PreviousDelegationRevision(WorkflowTask task)
        => task.Delegations is [.., var previous, _] && previous.SemanticRevisionId != task.CurrentSemanticRevisionId
            ? task.SemanticRevisions.First(r => r.Id == previous.SemanticRevisionId).Ordinal
            : null;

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

        text.AppendLine($"The Worker, executing your delegation, reported new evidence and it was recorded: {ReclassificationText.Effect(task, reclassification)}.");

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
}
