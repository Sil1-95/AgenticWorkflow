using System.Text;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Reporting;

/// <summary>
/// How formal PROVE reads in <c>aw status</c> and in the run report, from the authoritative history alone. It shows the requirement, the Proof Contract with every claim
/// and its <c>requires:</c> lines, the prover's explicit profile, the current state against the contract, semantics, implementation, verification and review, every proof
/// round in order with its per-claim verdicts and evidence references, the prover's cost, and what happens next. It never shows a transcript: a proof holds none, only the
/// structured report and its provenance.
/// </summary>
internal static class ProofText
{
    private const int ShortSessionLength = 8;
    private const int SummaryLimit = 400;
    private const int ClaimLimit = 300;
    private const int OutputLimit = 200;

    /// <summary>True when there is anything to say about PROVE for this task.</summary>
    public static bool Applies(WorkflowTask task) => task.IsProveRequired || !task.ProofContracts.IsEmpty || !task.Proofs.IsEmpty;

    /// <summary>True while the run is blocked because the last proof was inconclusive and nothing meaningful remains to change (<see cref="ProofInconclusiveBlock"/>).</summary>
    private static bool AwaitsEvidence(WorkflowTask task) => ProofInconclusiveBlock.AwaitsEvidence(task) && task.LatestProof is { Verdict: ProofVerdict.Inconclusive };

    /// <summary>True while the run is blocked on an inconclusive proof whose one repair opportunity has not been given yet.</summary>
    private static bool OpportunityPending(WorkflowTask task) => ProofInconclusiveBlock.IsBlockedBy(task) && !ProofInconclusiveBlock.AwaitsEvidence(task);

    /// <summary>The one-line state: <c>PASS (current)</c>, <c>PASS (STALE)</c>, <c>FAIL</c>, <c>INCONCLUSIVE</c>, <c>none yet</c>.</summary>
    public static string State(WorkflowTask task) => RecoverableContinuation.IsAbortOnly(task) ? FinalState(task) : OpportunityPending(task) ? "INCONCLUSIVE (the working agent's one opportunity to make it establishable is still pending: 'aw continue' gives it; evidence is not yet said to be required)" : AwaitsEvidence(task) ? "INCONCLUSIVE (evidence required; not a failure and not a pass: 'aw continue' runs a fresh prover once it is available)" : task.ProofStatus switch
    {
        ProofStatus.PassedCurrent => "PASS (current)",
        ProofStatus.PassedStale => "PASS (STALE: the task changed since; historical, it cannot complete the run)",
        ProofStatus.Failed => "FAIL (the working agent has not answered the proof yet)",
        ProofStatus.Inconclusive => "INCONCLUSIVE (the working agent has not answered the proof yet)",
        ProofStatus.NotPassedStale => "not passed (STALE: the task changed since; a fresh proof is due after verification)",
        _ => NoneYet(task),
    };

    /// <summary>The state of a run that can only be aborted: what is on record, with nothing said to be still to come.</summary>
    private static string FinalState(WorkflowTask task) => task.ProofStatus switch
    {
        ProofStatus.PassedCurrent => "PASS (current)",
        ProofStatus.PassedStale => "PASS (STALE: the task changed since; historical)",
        ProofStatus.Failed => "FAIL (the findings stand)",
        ProofStatus.Inconclusive => "INCONCLUSIVE (not a pass)",
        ProofStatus.NotPassedStale => "not passed (STALE: the task changed since; historical)",
        _ => "none recorded",
    };

    private static string NoneYet(WorkflowTask task)
    {
        if (task.IsProofContractMissing)
            return "none yet (no Proof Contract for the current semantics: nothing may be implemented until the working agent submits one)";

        return task.IsProveDue ? "none yet (due now)" : "none yet (due after verification)";
    }

    /// <summary>The header line of <c>aw status</c> that describes the requirement.</summary>
    public static void AppendRequirement(StringBuilder text, WorkflowTask task)
    {
        if (task.ProveRequired)
            text.AppendLine("PROVE: REQUIRED (--require prove; fixed when the run was created)");
        else if (task.ProveEscalated)
            text.AppendLine($"PROVE: REQUIRED (requested by the agent with a Proof Contract: {Format.Bounded(task.ProofContracts[0].Rationale, 200)}; additive, it cannot be lowered)");
    }

    /// <summary>The full proof section: prover, contract, state, rounds in order, next step.</summary>
    public static void Append(StringBuilder text, WorkflowTask task)
    {
        if (!Applies(task))
            return;

        text.AppendLine(task.RoleBindings.TryGetValue(WellKnownRoles.Prover, out var binding)
            ? $"Prover: profile '{binding.Profile.Id}' (explicitly bound; a fresh conversation for every proof)"
            : "Prover: NOT BOUND (no prover profile selected; no other role's profile is ever used instead)");

        AppendContract(text, task);
        text.AppendLine($"Proof: {State(task)}");

        foreach (var proof in task.Proofs)
            AppendRound(text, task, proof);

        var next = NextStep(task);

        if (next is not null)
            text.AppendLine($"Proof next step: {next}");
    }

    /// <summary>The current Proof Contract with every claim and its requirements, then the number of earlier (stale) contracts.</summary>
    public static void AppendContract(StringBuilder text, WorkflowTask task)
    {
        if (task.CurrentProofContract is not { } contract)
        {
            text.AppendLine(task.ProofContracts.IsEmpty
                ? "Proof Contract: none submitted"
                : $"Proof Contract: none for the current semantic revision ({task.ProofContracts.Length} earlier one(s) are stale and prove nothing now)");
            return;
        }

        text.AppendLine($"Proof Contract: {contract.Claims.Length} claim(s), hash {Short(contract.ContentHash, 12)}, bound to semantic revision {task.CurrentSemanticRevision.Ordinal} (immutable for it)");
        text.AppendLine($"  rationale: {Format.Bounded(contract.Rationale, SummaryLimit)}");

        foreach (var claim in contract.Claims)
        {
            text.AppendLine($"  claim {claim.Id}: {Format.Bounded(claim.Statement, ClaimLimit)}");
            text.AppendLine($"    criterion: {Format.Bounded(claim.AcceptanceCriterion, ClaimLimit)}");

            foreach (var requirement in claim.Evidence)
                text.AppendLine($"    requires: {Format.Bounded(requirement.ToString(), ClaimLimit)}");
        }

        var earlier = task.ProofContracts.Length - 1;

        if (earlier > 0)
            text.AppendLine($"  ({earlier} earlier contract(s) for superseded semantics are kept as history)");
    }

    /// <summary>The rounds in the order they were recorded; the final run report keeps them all.</summary>
    public static void AppendRound(StringBuilder text, WorkflowTask task, Proof proof)
    {
        var currency = task.IsProofCurrent(proof) ? "current" : "historical";
        var verdict = ProofReport.VerdictName(proof.Verdict).ToUpperInvariant();
        var cost = $"{Format.Duration(TimeSpan.FromMilliseconds(proof.ProverMilliseconds))}, {proof.ProverCommandCount} prover command(s)";
        var rerun = proof.ConfiguredCheckRerun
            ? $"a configured check was re-run (duplicated verification {Format.Duration(TimeSpan.FromMilliseconds(proof.DuplicatedVerificationMilliseconds))})"
            : "no configured check re-run";
        var review = proof.ReviewId is null ? "no review evidence" : proof.ReviewEvidenceReused ? "review evidence reused" : "review passed, its evidence not cited";

        text.AppendLine($"  Proof round {proof.Round}: {verdict} ({currency})");
        text.AppendLine($"    prover conversation {Short(proof.ProverSession)}, independent of the working conversation {Short(proof.WorkingAgentSession)}; report {Short(proof.ReportHash, 12)}; contract {Short(proof.ContractHash, 12)}");
        text.AppendLine($"    cost: {cost}; {rerun}; {review}");
        text.AppendLine($"    summary: {Format.Bounded(proof.Report.Summary, SummaryLimit)}");

        foreach (var result in proof.Report.Claims)
        {
            var refs = result.Evidence.IsEmpty ? "no evidence cited" : string.Join(", ", result.Evidence.Select(e => e.ToString()));
            text.AppendLine($"    claim {result.ClaimId}: {ProofReport.VerdictName(result.Verdict).ToUpperInvariant()} ({Format.Bounded(refs, ClaimLimit)})");
            text.AppendLine($"      {Format.Bounded(result.Summary, ClaimLimit)}");
        }

        foreach (var observation in proof.Observations)
        {
            if (observation.Kind == ProofEvidenceRefKind.File)
            {
                text.AppendLine($"    {observation.Reference}: file {Format.Bounded(observation.Subject, ClaimLimit)} as read then ({observation.Length} bytes, sha256 {Short(observation.Digest, 12)}; content in 'aw status --json')");
                continue;
            }

            text.AppendLine($"    {observation.Reference}: ran {Format.Bounded(observation.Subject, ClaimLimit)}{(observation.ReportedFailure ? " (reported as failed)" : string.Empty)}");
            text.AppendLine($"      output: {(observation.Content.Length == 0 ? "(none)" : Format.Bounded(observation.Content, OutputLimit))}");
        }

        foreach (var command in proof.ProverCommands)
            text.AppendLine($"    prover command: {Format.Bounded(command, ClaimLimit)}");
    }

    /// <summary>What the workflow does next about PROVE, or null when nothing about it is pending.</summary>
    public static string? NextStep(WorkflowTask task)
    {
        if (!task.IsProveRequired || task.WorkflowState is WorkflowState.Completed or WorkflowState.Cancelled)
            return null;

        if (RecoverableContinuation.IsAbortOnly(task))
            return $"none: the run is BLOCKED and cannot be continued, so no repair or further proof happens in it; 'aw abort {task.Id}' is what it can still be told";

        if (task.IsProofContractMissing && task.ProofStatus is ProofStatus.None or ProofStatus.PassedStale or ProofStatus.NotPassedStale)
            return "the working agent submits a Proof Contract for the current semantics before anything more is implemented (one reminder, then the run blocks), then verification runs" + (task.IsReviewRequired ? ", reviewed" : string.Empty) + " and a fresh prover proves it";

        if (OpportunityPending(task))
            return "'aw continue' gives the working agent its one opportunity to make the claim establishable; if it leaves the candidate unchanged the run blocks as evidence required";

        if (AwaitsEvidence(task))
            return "evidence or an external condition is required; once it is available 'aw continue' runs a fresh independent prover over the same candidate and contract";

        return task.ProofStatus switch
        {
            ProofStatus.PassedCurrent => task.EffectiveAcceptance == AcceptanceRequirement.HumanRequired
                ? "the proof passed; the ACCEPT gate is next (PROVE is never ACCEPT: you still decide)"
                : "the proof passed; the controller completes the run",
            ProofStatus.Failed or ProofStatus.Inconclusive => "the ORIGINAL working conversation repairs what the proof found (resumed with a bounded delta only), verification runs on the repair" + (task.IsReviewRequired ? ", reviewed" : string.Empty) + ", then a NEW fresh prover proves it",
            ProofStatus.PassedStale or ProofStatus.NotPassedStale => "verification runs on the current implementation again" + (task.IsReviewRequired ? ", it is reviewed again" : string.Empty) + ", then a NEW fresh prover proves it",
            _ => task.IsProveDue
                ? "a fresh independent prover proves the contract over the current work"
                : "implementation and verification come first" + (task.IsReviewRequired ? ", then review" : string.Empty) + ", then a fresh independent prover proves the contract",
        };
    }

    private static string Short(string value, int length = ShortSessionLength)
        => value.Length <= length ? value : value[..length];
}
