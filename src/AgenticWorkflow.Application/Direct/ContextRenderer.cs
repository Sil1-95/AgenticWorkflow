using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Reviews;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Application.Direct;

/// <summary>
/// The one rendering of a <see cref="ContextPacket"/>: a fact reads the same whichever role is told it. What a role is told to do with a stage or a tool is not
/// part of the packet and is said by whoever composes the message. Plain text without markup a host would interpret.
/// </summary>
internal static class ContextRenderer
{
    private const int MaxListedPaths = 40;

    /// <summary>The parts of <paramref name="packet"/> as one text, in a fixed order, each separated by a blank line.</summary>
    /// <param name="introduction">What the reader is told it is, placed right after the task.</param>
    public static string Render(ContextPacket packet, string? introduction = null)
    {
        ArgumentNullException.ThrowIfNull(packet);

        var sections = new List<string?>
        {
            packet.Intent is { } intent ? $"Task: {intent.Trim()}" : null,
            introduction,
            Identity(packet),
            ContextAccess(packet),
            packet.What is { } what ? TaskContextText.Anchor(what) : null,
            packet.How is { } how ? TaskContextText.Anchor(how, packet.Identity.Revision.Id.Value) : null,
            packet.HasProvisionalWork ? ProvisionalWork(packet.Assignment.Authority) : null,
        };

        if (packet.Work is { } work)
            sections.AddRange([ChangedPaths(packet, work), Implementation(packet, work), NoChange(packet, work), Verification(packet, work)]);

        sections.AddRange(
        [
            packet.ProofContract is { } contract ? Contract(packet, contract) : null,
            packet.Review is { } review ? ReviewSection(packet, review) : null,
            packet.Proof is { } proof ? ProofSection(packet, proof) : null,
            packet.EarlierHandback is { } handback ? Quoted("An earlier delegation of this work was handed back:", handback.Reason.Trim()) : null,
            packet.Assignment.Delegation is { } delegation ? Brief(delegation) : null,
            Assignment(packet),
        ]);

        return string.Join($"{Environment.NewLine}{Environment.NewLine}", sections.Where(s => !string.IsNullOrEmpty(s)));
    }

    /// <summary>What a person may have approved and the agent plans on, as the agent is told it: nothing is called approved that no person approved.</summary>
    internal static string Assumptions(bool whatApproved, bool howApproved)
        => (whatApproved, howApproved) switch
        {
            (true, true) => "the approved WHAT or HOW, or your own plan,",
            (true, false) => "the approved WHAT, or your own plan,",
            (false, true) => "the approved HOW, or your own plan,",
            _ => "your own plan",
        };

    /// <summary>A review's summary and findings.</summary>
    internal static string Findings(Review review)
    {
        var text = new StringBuilder();

        text.AppendLine($"Summary: {review.Report.Summary.Trim()}");

        var number = 1;

        foreach (var finding in review.Report.Findings)
        {
            text.AppendLine($"{number++}. {finding.Title.Trim()}{(finding.Location is null ? string.Empty : $" ({finding.Location})")}");
            text.AppendLine($"   Evidence: {finding.Evidence.Trim()}");
            text.AppendLine($"   Impact: {finding.Impact.Trim()}");
            text.AppendLine($"   Recommendation: {finding.Recommendation.Trim()}");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>A proof's summary and its results claim by claim.</summary>
    /// <param name="onlyNotPassed">True to leave out the claims that were established.</param>
    internal static string Results(Proof proof, bool onlyNotPassed)
    {
        var text = new StringBuilder();

        text.AppendLine($"Summary: {proof.Report.Summary.Trim()}");

        foreach (var result in proof.Report.Claims.Where(r => !onlyNotPassed || r.Verdict != ProofVerdict.Pass))
            text.AppendLine($"- Claim {result.ClaimId}: {ProofReport.VerdictName(result.Verdict).ToUpperInvariant()}. {result.Summary.Trim()}");

        return text.ToString().TrimEnd();
    }

    internal static string VerdictName(ReviewVerdict verdict) => verdict == ReviewVerdict.Pass ? "PASS" : "CHANGES_REQUIRED";

    private static bool Judges(ContextPacket packet) => packet.Identity.Role is AgentSessionPurpose.Review or AgentSessionPurpose.Prove;

    private static string Identity(ContextPacket packet)
    {
        var revision = packet.Identity.Revision;
        var current = $"Semantic revision {revision.Ordinal} ({revision.Kind}).";

        return packet.Identity.Change is { } change ? $"{current}{Environment.NewLine}Specification change: {change.Directory}" : current;
    }

    /// <summary>
    /// Where the task is kept, said in every message. A packet that takes up the task also says when it has changed since it was given, because what such a packet
    /// calls the task is then not all of it.
    /// </summary>
    private static string ContextAccess(ContextPacket packet)
    {
        var access = $"Authoritative task context: {AgentTaskContextReader.ToolName} (views \"{TaskContextPages.CurrentSection}\", \"{TaskContextPages.HistorySection}\", \"{TaskContextPages.WorkSection}\"). This conversation is working context, not authority: read it whenever you need the task or your work and this conversation may not hold it as it now stands.";
        var revision = packet.Identity.Revision.Ordinal;

        if (packet.Intent is null || revision == 1)
            return access;

        var changed = revision == 2 ? "semantic revision 2" : $"semantic revisions 2 to {revision}";
        var before = Judges(packet) ? "judge anything" : "decide or change anything";

        return $"{access}{Environment.NewLine}The task has changed since it was first given ({changed}), and those changes are not repeated here. Read them (view \"{TaskContextPages.HistorySection}\", every page) before you {before} that depends on what is asked.";
    }

    private static string ProvisionalWork(WriteAuthority authority)
        => authority.IsImplementation
            ? "The workspace still holds work done under the assumptions that the new evidence invalidated. Adapt it to what is in force now: keep what still fits, change what does not, and do not start over unless nothing fits."
            : "The workspace holds provisional work, done before the recorded evidence: it is not approved and may need reconsideration. Apart from what you are told below that you may write, it must not change now.";

    private static string? ChangedPaths(ContextPacket packet, WorkState work)
    {
        var paths = work.ChangedPaths;

        if (paths.IsEmpty)
        {
            return Judges(packet)
                ? "Changed files: none were detected against the state the current stretch of work began with. Use `git status` and `git diff` to inspect the repository."
                : null;
        }

        var text = new StringBuilder();

        text.AppendLine($"Files changed in the current stretch of work ({paths.Length}; `git status` and `git diff` show the content):");

        foreach (var path in paths.Take(MaxListedPaths))
            text.AppendLine($"- {path}");

        if (paths.Length > MaxListedPaths)
            text.AppendLine($"- and {paths.Length - MaxListedPaths} more (see 'git status')");

        return text.ToString().TrimEnd();
    }

    private static string? Implementation(ContextPacket packet, WorkState work)
    {
        if (work.Implementation is not { } implementation)
            return null;

        var currency = work.ImplementationOf == packet.Identity.Revision.Ordinal
            ? "the current one"
            : "an earlier one, so this implementation is not current";

        return $"Implementation revision: {implementation.Id} (workspace fingerprint {implementation.Fingerprint}), recorded under semantic revision {work.ImplementationOf}, {currency}.";
    }

    private static string? NoChange(ContextPacket packet, WorkState work)
    {
        if (work.NoChange is not { } noChange)
            return null;

        return $"The conclusion that no project change is required:{Environment.NewLine}{NoChangeMeaning(packet.Identity.Role)}{Environment.NewLine}{NoChangeText.Render(noChange)}";
    }

    /// <summary>What a recorded no-change conclusion is to <paramref name="role"/>; without a role, to whoever reads the task.</summary>
    internal static string NoChangeMeaning(AgentSessionPurpose? role)
        => role switch
        {
            AgentSessionPurpose.Review => "The working agent changed nothing for the current requirement and concluded that nothing should be changed. What you judge is that conclusion over the repository as it is. It is the agent's claim, not an established fact: check its evidence yourself, and answer CHANGES_REQUIRED if the requested outcome does not hold or a change is required.",
            AgentSessionPurpose.Prove => "Nothing was changed for the current requirement: the repository as it is, is the state under proof. The conclusion below is context and the agent's claim, not evidence; every claim of the contract still has to be established by you.",
            _ => "The recorded conclusion for the current requirement is that no project change is required.",
        };

    private static string? Verification(ContextPacket packet, WorkState work)
    {
        if (work.Verification is not { } verification)
            return null;

        var text = new StringBuilder();

        text.AppendLine($"Verification the controller holds for exactly this implementation (run {verification.Id}, {verification.Outcome.ToString().ToLowerInvariant()}):");

        foreach (var check in verification.Checks)
        {
            var source = check.Source == VerificationEvidenceSource.AgentObserved ? "agent-observed, not re-executed" : "executed by the controller";
            text.AppendLine($"- {check.CheckId}: {check.Outcome.ToString().ToLowerInvariant()} ({source}). {check.Summary.Trim()}{(string.IsNullOrWhiteSpace(check.EvidenceReason) ? string.Empty : $" [{check.EvidenceReason}]")}");
        }

        if (VerificationAdvice(packet.Identity.Role, verification.Outcome) is { } advice)
            text.AppendLine(advice);

        return text.ToString().TrimEnd();
    }

    /// <summary>What a verification means for <paramref name="role"/> beyond its results, or null when its results say it all.</summary>
    internal static string? VerificationAdvice(AgentSessionPurpose? role, VerificationOutcome outcome)
    {
        if (outcome == VerificationOutcome.Unavailable)
        {
            return role switch
            {
                AgentSessionPurpose.Review => "None: the project defines no verification check, so nothing was run and nothing about this implementation is verified. Do not assume it works. Establish what matters by reading the code or by a narrow, targeted check.",
                AgentSessionPurpose.Prove => "None: the project defines no verification check, so nothing was run and there is no `verification:<check>` to cite. Establish each claim by your own observation.",
                _ => "None: the project defines no verification check, so nothing was run and nothing about this implementation is verified.",
            };
        }

        return role switch
        {
            AgentSessionPurpose.Prove => "These results are current and authoritative: cite them (as `verification:<check>`) instead of reproducing them. Do NOT run the configured checks again; they already ran against exactly this state. Run whatever else a claim needs that the results above do not already show.",
            AgentSessionPurpose.Review => "These results are current and authoritative. Do NOT run the configured checks again: they already ran against exactly this state. Run a command yourself only for a specific, concrete concern the results above do not already answer, and then keep it narrow.",
            _ => null,
        };
    }

    private static string Contract(ContextPacket packet, ProofContract contract)
    {
        var text = new StringBuilder();
        var revision = packet.Identity.Revision.Ordinal;

        text.AppendLine(packet.Identity.Role == AgentSessionPurpose.Prove
            ? $"The Proof Contract (written by the working agent for semantic revision {revision}; it is fixed and you may not change or add claims):"
            : $"The Proof Contract in force (fixed for semantic revision {revision}). An independent prover will judge these claims; the work must make them true:");
        text.AppendLine($"Rationale: {contract.Rationale.Trim()}");

        foreach (var claim in contract.Claims)
        {
            text.AppendLine($"Claim {claim.Id}: {claim.Statement.Trim()}");
            text.AppendLine($"  Acceptance criterion: {claim.AcceptanceCriterion.Trim()}");

            foreach (var requirement in claim.Evidence)
                text.AppendLine($"  requires: {requirement}");
        }

        return text.ToString().TrimEnd();
    }

    private static string ReviewSection(ContextPacket packet, Review review)
    {
        var verdict = VerdictName(review.Verdict);

        switch (packet.Identity.Role)
        {
            case AgentSessionPurpose.Review:
                return $"The previous review (round {review.Round}, {verdict}) and what was done since:{Environment.NewLine}{Findings(review)}{Environment.NewLine}The working agent has worked on these findings since. Check what is actually in the repository now; do not assume they were addressed, and do not assume they were not.";

            case AgentSessionPurpose.Prove:
                var notes = string.IsNullOrWhiteSpace(review.Report.Notes) ? string.Empty : $"{Environment.NewLine}Notes: {review.Report.Notes.Trim()}";

                return $"The independent review of exactly this implementation (review {review.Id}, {verdict}):{Environment.NewLine}Summary: {review.Report.Summary.Trim()}{notes}{Environment.NewLine}A claim that requires `review:current-pass` is satisfied by citing `review:{review.Id}`. The review is judgment about the code, not proof of a claim by itself.";

            default:
                return Quoted("Open findings of the independent review:", Findings(review));
        }
    }

    private static string ProofSection(ContextPacket packet, Proof proof)
    {
        var verdict = ProofReport.VerdictName(proof.Verdict).ToUpperInvariant();

        return packet.Identity.Role switch
        {
            AgentSessionPurpose.Prove => $"The previous proof (round {proof.Round}, {verdict}) and what was done since:{Environment.NewLine}{Results(proof, onlyNotPassed: false)}{Environment.NewLine}The working agent has worked on these since. Establish each claim again from what is in the repository now; do not assume the earlier verdicts still hold, and do not assume they do not.",
            AgentSessionPurpose.Review => $"The latest formal proof did not pass (round {proof.Round}, {verdict}); the working agent has worked on it since:{Environment.NewLine}{Results(proof, onlyNotPassed: true)}",
            _ => Quoted("Open findings of the formal proof:", Results(proof, onlyNotPassed: true)),
        };
    }

    private static string Brief(ExecutionDelegation delegation)
    {
        var brief = Quoted("The Primary's brief:", delegation.Brief.Trim());

        return delegation.Origin == DelegationOrigin.Adaptive ? $"{brief}{Environment.NewLine}Why it was delegated: {delegation.Rationale.Trim()}" : brief;
    }

    private static string Quoted(string heading, string body)
        => $"{heading}{Environment.NewLine}<<<{Environment.NewLine}{body}{Environment.NewLine}>>>";

    private static string Assignment(ContextPacket packet)
    {
        var text = new StringBuilder();

        text.AppendLine($"Your assignment now: {AssignmentText(packet)}");
        text.Append($"What you may change: {MayChange(packet.Assignment.Authority, Judges(packet))}");

        if (IfBlocked(packet) is { } escape)
        {
            text.AppendLine();
            text.Append($"If it cannot be done as it stands: {escape}");
        }

        return text.ToString();
    }

    /// <summary>What the reader of <paramref name="packet"/> is there to do, in words.</summary>
    internal static string AssignmentText(ContextPacket packet)
        => packet.Assignment.Kind switch
        {
            AssignmentKind.AuthorWhat => "write the WHAT of this task's change and propose it for a person's approval. Implement nothing before it is approved.",
            AssignmentKind.AuthorHow => "write the HOW (the design) and propose it for a person's approval. Implement nothing before it is approved. The design answers the requirements; it does not change them.",
            AssignmentKind.WriteProofContract => "record the Proof Contract for the current semantics before anything is changed.",
            AssignmentKind.Delegate => "decide how the task proceeds and delegate its execution to a Worker. Implement nothing yourself.",
            AssignmentKind.Implement => $"implement the task as it stands now{Within(packet.What is not null, packet.How is not null)}.",
            AssignmentKind.ExecuteDelegation => "carry out the work the Primary's brief delegates to you, within the task as it stands now.",
            AssignmentKind.AddressFindings => "address the open findings against the task as it stands now.",
            AssignmentKind.Review => "independently review the current implementation.",
            AssignmentKind.Prove => "independently establish, claim by claim, whether the Proof Contract holds.",
            _ => throw new ArgumentOutOfRangeException(nameof(packet), packet.Assignment.Kind, "Unknown assignment."),
        };

    /// <summary>What to do when the assignment cannot be carried out as it stands; null for a judge, whose answer says it.</summary>
    internal static string? IfBlocked(ContextPacket packet)
        => Judges(packet) ? null : Escape(packet);

    private static string Within(bool whatApproved, bool howApproved)
        => (whatApproved, howApproved) switch
        {
            (true, true) => ", and within the approved WHAT and HOW",
            (true, false) => ", and within the approved WHAT",
            (false, true) => ", and within the approved HOW",
            _ => string.Empty,
        };

    /// <summary>What may be written, in words, from the write authority the controller enforces and from nothing else.</summary>
    /// <param name="judge">True for a reviewer or prover, which may run commands and changes nothing.</param>
    internal static string MayChange(WriteAuthority authority, bool judge)
    {
        if (authority.IsImplementation)
        {
            return authority.Frozen is { } frozen
                ? $"the project files this work needs, within the task's scope and limits. Controller-owned, never to be created, edited or deleted: everything under `{frozen.Change.CurrentDirectory}/`{ApprovedFiles(frozen, authority.Approved)}. The change's tasks.md is yours to keep up to date; it cannot change the design or what is required."
                : "the project files this work needs, within the task's scope and limits.";
        }

        var commands = authority.RestrictsCommands && !judge ? " Only inspection and the configured checks may be run." : string.Empty;

        if (authority.Authoring is { } layout)
        {
            var guarded = authority.ProtectedPaths.Count > 0 ? " A protected path stays read-only even there." : string.Empty;
            var writable = authority.Approved == ApprovedSpecification.Nothing
                ? $"those of the active change, under `{layout.Change.Directory}/`"
                : $"{authority.Approved.WritableChangeFiles()} under `{layout.Change.Directory}/`";

            return $"implementation is locked. The only files you may create, edit or delete are {writable}. "
                   + $"Everything else is read-only, including everything under `{layout.Change.CurrentDirectory}/`{ApprovedFiles(layout, authority.Approved)}.{guarded}{commands}";
        }

        return judge
            ? "nothing. You may run commands, but you do not implement: the controller verifies that the workspace is exactly as you found it."
            : $"nothing: create, edit and delete no file now.{commands}";
    }

    /// <summary>What a reviewer or prover is told about the candidate it judges: what it must leave alone, and what happens to its <paramref name="verdict"/> if it does not.</summary>
    internal static string CandidateRule(string verdict)
        => "You do not implement: do not create, edit or delete project files, repair what you find, or commit anything. The controller compares the workspace after your session, and if it changed "
           + $"your {verdict} is not recorded and the run is blocked. A file a command writes counts unless Git ignores it, so send other output outside the workspace.";

    private static string ApprovedFiles(SpecificationLayout layout, ApprovedSpecification approved)
    {
        var directory = layout.Change.Directory;
        var what = approved.HasFlag(ApprovedSpecification.What) ? $", the approved WHAT (proposal.md, specs/ and .openspec.yaml under `{directory}/`)" : string.Empty;
        var how = approved.HasFlag(ApprovedSpecification.How) ? $", the approved capability designs (specs/<capability>/design.md under `{directory}/`)" : string.Empty;

        return what + how;
    }

    private static string Escape(ContextPacket packet)
    {
        if (!packet.Assignment.MaySignal)
            return "say what is wrong and stop instead of working around it.";

        var reclassify = AgentReclassificationSignal.ToolName;
        var wrong = $"if {Assumptions(packet.What is not null, packet.How is not null)} rests on something that is no longer true, report it with {reclassify}";

        return packet.Assignment.Kind switch
        {
            AssignmentKind.AuthorWhat => $"if a decision only a person can make is open, ask it with {AgentClarificationSignal.ToolName} and stop; do not settle it in the proposal.",
            AssignmentKind.AuthorHow => $"if the requirements themselves are wrong or open, do not redefine them: report it with {reclassify} (stage \"what\") and stop.",
            _ when packet.Identity.Role == AgentSessionPurpose.Worker => $"{wrong} and stop. If you cannot complete the work within its bounds, hand it back with {AgentHandbackSignal.ToolName} and stop.",
            _ => $"{wrong} (stage \"what\" if what is required is affected, \"how\" if only the design is) and stop; do not work around it.",
        };
    }
}
