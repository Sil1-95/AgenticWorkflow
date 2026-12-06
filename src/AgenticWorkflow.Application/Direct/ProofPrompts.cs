using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Proofs;

namespace AgenticWorkflow.Application.Direct;

/// <summary>
/// What the independent prover is told, what the working agent is told when a proof did not pass or no contract exists, and how the working agent is told it may write a
/// Proof Contract. The prover's message is its context packet, which is read from the authoritative task state alone, and how to prove and answer; what changed
/// the task since it was given it reads from the durable task context. It never contains a transcript, the working agent's reasoning, a reviewer's conversation
/// or an earlier prover's conversation; on a re-proof the packet carries the earlier proof's structured per-claim results, which are part of the task state.
/// </summary>
internal static class ProofPrompts
{
    private const string ProofSubmissionTool = AgentProofSubmission.ToolName;

    /// <summary>The first and only message of a fresh prover session.</summary>
    /// <param name="context">What the prover is given to take up the task (<see cref="ContextProjection.Complete"/>).</param>
    public static string Prover(WorkflowTask task, DirectTaskDefinition definition, ContextPacket context)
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

    /// <summary>What the prover is, how it proves and how it answers, as the durable work context holds it.</summary>
    public static string Guidance(WorkflowTask task, DirectTaskDefinition definition)
        => $"{Introduction(task, "in this work context")}{Environment.NewLine}{Environment.NewLine}{Instructions(definition)}";

    private static string Introduction(WorkflowTask task, string where)
        => $"You are the independent PROVER of a finished piece of work (proof round {task.Proofs.Length + 1}). You did not write it and you have no memory of how it was written. Your job is to establish, claim by claim, whether the Proof Contract {where} actually holds for the repository as it is now. The task it serves is the one that now stands: as first given, with every later change recorded in the task context.";

    private static string Instructions(DirectTaskDefinition definition)
    {
        var text = new StringBuilder();

        text.AppendLine("== How to prove ==");
        text.AppendLine($"Workspace: {definition.WorkspacePath} (a Git repository). It holds the candidate you judge: you may read it and run commands in it, and you must not change it.");
        text.AppendLine("For each claim decide whether its acceptance criterion is actually established by evidence you can cite. Use the controller's verification where it covers the claim, read the code, and establish the rest yourself with whatever project commands the claim reasonably needs (tests, a build, starting the application, reading its logs or diagnostics). A claim about behaviour at run time is established by running it, not by reading the code alone. Keep each command purposeful: you are being measured on cost, and rerunning what the verification already ran is waste.");
        text.AppendLine("- pass: the acceptance criterion is demonstrably met AND every evidence requirement of the claim is satisfied by evidence you cite.");
        text.AppendLine("- fail: you found concrete evidence that the claim does not hold.");
        text.AppendLine("- inconclusive: the claim cannot be established either way (for example a required observation is not possible, or a required review is not current). Never pass a claim you did not establish.");
        text.AppendLine($"Evidence you observe yourself is cited by the reference the workflow returns with the observation. Every command you run ends its result with its reference (`command:ev-...`). To cite the content of a file, read it with the `{AgentFileObservation.ToolName}` tool, which returns it with its reference (`file:ev-...`); reading a file any other way gives nothing to cite. Copy a reference exactly as it was returned: never count your tool calls, never number them and never make a reference up. A command that was refused or did not run has no reference.");
        text.AppendLine($"A `requires: observation:` line asks for a targeted observation by you: run a command that shows it, or observe the file that shows it, and cite that reference. A `requires: file:<path>` line asks you to observe exactly that file with `{AgentFileObservation.ToolName}` and cite it.");
        text.AppendLine("Do NOT block on style, naming, formatting or preference, and do not reopen the approved WHAT or HOW.");
        text.AppendLine(ContextRenderer.CandidateRule("proof"));
        text.AppendLine();
        text.AppendLine("== How to answer ==");
        text.AppendLine($"When you have decided, call the `{ProofSubmissionTool}` tool exactly once. That is the only way your proof is recorded; text you write in the conversation is not read.");
        text.AppendLine($"- summary: your overall judgment in a few sentences (at most {ProofReport.MaxSummaryLength} characters).");
        text.AppendLine($"- claims: one entry for EVERY claim of the contract (no more, no fewer), each with claim_id, verdict (pass, fail or inconclusive), evidence (typed references: `verification:<check>`, `review:<id>`, `command:<evidence-id>` or `file:<evidence-id>`; at most {ProofClaimResult.MaxEvidenceRefs}) and a short summary (at most {ProofClaimResult.MaxSummaryLength} characters) of why.");
        text.AppendLine("The overall verdict is derived from your claim verdicts; you do not submit one.");
        text.Append("Submit once. Do nothing after submitting.");

        return text.ToString();
    }

    /// <summary>Sent to the same prover session when its turn ended without a submitted proof.</summary>
    public static string NotSubmitted()
        => $"Your turn ended without a proof being recorded. Reach a verdict for every claim and call the `{ProofSubmissionTool}` tool exactly once with summary and claims. Nothing else records a proof.";

    /// <summary>Sent to the same prover session when its proof could not be recorded because it did not resolve against the state it describes. It lists what the session can cite.</summary>
    public static string Refused(string problem, IReadOnlyList<ProofObservation> citable)
    {
        const int Listed = 30;

        var text = new StringBuilder($"Your proof was not recorded: {problem}.");

        if (citable.Count == 0)
        {
            text.AppendLine($" Your session has no recorded observation to cite yet: run a command, or observe a file with `{AgentFileObservation.ToolName}`, and use the reference returned.");
        }
        else
        {
            text.AppendLine(" The observations recorded in your session, by reference:");

            foreach (var observation in citable.TakeLast(Listed))
                text.AppendLine($"- {observation.Reference}: {BoundedText.Line(observation.Subject, 120)}");

            if (citable.Count > Listed)
                text.AppendLine($"({citable.Count - Listed} earlier one(s) not listed)");
        }

        text.Append($"Submit a corrected proof with the `{ProofSubmissionTool}` tool exactly once; cite only references that were returned to you, copied exactly, and use inconclusive for a claim you cannot establish.");

        return text.ToString();
    }

    /// <summary>The delta sent to the ORIGINAL working conversation when the proof did not pass: only the authoritative per-claim results, never the prover's conversation.</summary>
    public static string Findings(Proof proof, bool recovering = false)
    {
        ArgumentNullException.ThrowIfNull(proof);

        var text = new StringBuilder();

        if (recovering)
        {
            text.AppendLine("A previous attempt at addressing this formal proof was interrupted by a runtime failure and may already have changed the working tree. Inspect the current workspace first and preserve any correct work already completed.");
            text.AppendLine();
        }

        text.AppendLine($"Formal PROVE did not establish every claim of your Proof Contract ({ProofReport.VerdictName(proof.Verdict).ToUpperInvariant()}):");
        text.AppendLine(ContextRenderer.Results(proof, onlyNotPassed: true));
        text.AppendLine();

        if (proof.Verdict == ProofVerdict.Inconclusive)
        {
            text.Append("The proof could not establish a claim; that is not by itself a defect in the implementation. This is your one opportunity to make the claim establishable. Change the project only if there is a legitimate change that does so (for example a test, or observability that lets the claim be observed). If there is no justified implementation change - the evidence or condition the proof needs is outside the project - do not invent one: leave the workspace unchanged and finish, and the run will wait for that evidence to be provided. The Proof Contract is fixed for this semantic revision and cannot be edited; if a claim is itself wrong because the approved WHAT/HOW is no longer valid, use the existing reclassification mechanism rather than silently changing semantics. You cannot mark a claim proved.");
            return text.ToString();
        }

        text.Append("Address what is not established against the current authoritative semantics and repository. The Proof Contract is fixed for this semantic revision and cannot be edited; if a claim is itself wrong because the approved WHAT/HOW is no longer valid, use the existing reclassification mechanism rather than silently changing semantics.");
        text.AppendLine();
        text.AppendLine();
        text.Append("If, after inspecting the repository, you conclude the verdict is mistaken, leave the workspace unchanged for it and finish: one fresh independent prover will re-check the unchanged candidate once, and if it still fails the findings stand. You cannot mark a claim proved.");

        return text.ToString();
    }

    /// <summary>The one reminder sent to the working agent when PROVE is required and no Proof Contract exists for the current semantics.</summary>
    public static string ContractMissing(WorkflowTask task, DirectTaskDefinition definition, string? problem = null)
        => $"Formal PROVE is required for this task and you have {(problem is null ? "not submitted a Proof Contract for the current semantics" : $"no usable Proof Contract for the current semantics (your last submission was not recorded: {problem})")}. Nothing can be implemented until one is recorded. Call the `{AgentProveRequestSignal.ToolName}` tool exactly once with a short rationale and 1 to {ProofContract.MaxClaims} claims, each with an id, a statement of what must be true, an acceptance criterion and the evidence it needs. {EvidenceVocabulary(task, definition)}";

    /// <summary>How the working agent is told to write the Proof Contract on a run that forces PROVE.</summary>
    /// <param name="beforeDelegating">True for a Primary that must delegate: it writes the contract before it delegates the work it is about.</param>
    public static string RequiredGuidance(WorkflowTask task, DirectTaskDefinition definition, bool beforeDelegating = false)
        => $"Formal PROVE is required for this task: an independent prover will judge a Proof Contract that YOU write, and it must be recorded BEFORE anything is changed{(task.MayImplement ? string.Empty : " (write it once the required approvals are given)")}. Read what you need to identify the consequential requirements (reading, searching, read-only git and the configured checks are available), then call the `{AgentProveRequestSignal.ToolName}` tool exactly once with a short rationale and 1 to {ProofContract.MaxClaims} claims: the consequential things that must be true for this work to be correct (not a restatement of your tests), each with an id (short, stable, e.g. c1), a statement, an acceptance criterion and the evidence it needs. Until then every file change is refused; once it is recorded you are told to {(beforeDelegating ? "delegate" : "continue")}. {EvidenceVocabulary(task, definition)} The contract is immutable for its semantic revision, so write it once and honestly; it is not itself proof of anything.";

    /// <summary>
    /// A turn's message while the project is locked for want of a Proof Contract. A task whose stages are still unapproved may change nothing anyway, and is told
    /// about the contract when they are settled.
    /// </summary>
    public static string WithLockNote(WorkflowTask task, WriteAuthority authority, string prompt)
    {
        if (!task.MayImplement)
            return prompt;

        var settled = authority.Approved switch
        {
            ApprovedSpecification.Nothing => string.Empty,
            ApprovedSpecification.What | ApprovedSpecification.How => " (its WHAT and HOW are approved)",
            _ => $" (its {authority.Approved.StageNames()} is approved)",
        };
        var writable = $"{authority.Approved.WritableChangeFiles()}{settled}";

        var locked = authority.Authoring is { } layout
            ? $"Changes are locked until `{AgentProveRequestSignal.ToolName}` has recorded the Proof Contract for the current semantics. The one exception: your file tools may create or edit the specification artifacts of the change `{layout.ActiveChange}` ({writable} under {layout.Root}/changes/{layout.ActiveChange}/)."
            : $"Changes are locked: no file can be created, edited or deleted until `{AgentProveRequestSignal.ToolName}` has recorded the Proof Contract for the current semantics.";

        return $"{prompt}{Environment.NewLine}{Environment.NewLine}{locked} Inspect what you need, then call it.";
    }

    /// <summary>The turn sent once the Proof Contract of a locked task is recorded.</summary>
    internal static string ContractRecorded(PromptAudience audience)
        => audience == PromptAudience.DelegatingPrimary
            ? $"Your Proof Contract is recorded. Continue: delegate the execution with the `{AgentDelegationSignal.ToolName}` tool, then stop."
            : "Your Proof Contract is recorded and changes are no longer locked. Continue the task.";

    /// <summary>How the agent is told it may ask for formal proof. Narrow on purpose: it only ever adds rigor.</summary>
    public static string RequestSignal(WorkflowTask task, DirectTaskDefinition definition)
        => $"{AgentProveRequestSignal.ToolName}: only for consequential claims that ordinary checks cannot establish alone (behaviour a test suite does not cover, a property needing a targeted observation). {EvidenceVocabulary(task, definition, brief: true)} It does not stop your turn and cannot be withdrawn. Not for routine work.";

    /// <summary>
    /// The closed evidence vocabulary, stated for THIS task: which controller checks exist to be cited and whether an independent review exists at all. A requirement the task can
    /// never satisfy is refused when the contract is recorded, so the agent is told up front rather than discovering it by being refused. <paramref name="brief"/> states the same
    /// facts in fewer words (the tool's own description carries the general vocabulary).
    /// </summary>
    private static string EvidenceVocabulary(WorkflowTask task, DirectTaskDefinition definition, bool brief = false)
    {
        var checks = string.Join(", ", definition.Checks.Select(c => $"`{c.Id}`"));
        var configured = definition.Checks.Count == 0 ? "none is configured, so do not use it" : $"the configured checks are {checks}, and no others";
        var review = task.IsReviewRequired
            ? "`review:current-pass` (this task requires an independent review, so its current pass can be required)"
            : "Do NOT use `review:current-pass`: no independent review is required for this task, so none will exist and the claim could never be satisfied";

        return brief
            ? $"Evidence can cite only: `verification:<check>` ({configured}), `observation:<short description>`, `file:<relative path>`; {review}."
            : $"Evidence is a list drawn from a closed vocabulary: `verification:<check>` (a controller check that must have passed; {configured}), {review}, `observation:<short description>` (a targeted observation the prover must make itself, by running a command or observing a file) and `file:<relative path>` (one text file of the workspace, at most {ProofObservation.MaxFileBytes / 1024} KiB, that the prover must observe: use it when a claim needs a particular source, configuration or reference file to be inspected). Every claim needs at least one entry.";
    }
}
