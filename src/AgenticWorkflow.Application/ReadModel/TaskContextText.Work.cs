using System.Text;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Application.ReadModel;

// The text of the current work (TaskContextView.Work), in entries a page never cuts: one for each rule set, state, claim, finding and delegation.
public static partial class TaskContextText
{
    private const int PathsPerEntry = 100;

    /// <summary>The current work: for a session, what it is and what its role works from; for a person, the work as it stands and who holds it.</summary>
    public static string Work(TaskContextView view) => Join(WorkEntries(view));

    /// <summary>The parts of <see cref="Work"/> in the order they are read.</summary>
    public static IReadOnlyList<string> WorkEntries(TaskContextView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var work = view.Work ?? throw new ArgumentException("This task context was read without its current work.");
        var role = view.Session?.Role;
        var entries = new List<string> { view.Session is { } session ? SessionHeading(view, session) : WorkHeading(view, work) };

        if (view.Session is { } own)
        {
            entries.Add($"How this assignment is carried out:{Environment.NewLine}{own.Guidance.Trim()}");

            if (own.ChangedPaths is { } paths)
                entries.AddRange(ChangedPaths(paths));
        }

        entries.Add(Rules(work.Rules));

        if (work.Rules.OperatingNotes is { } notes)
            entries.Add($"Operating notes of the project's toolchain:{Environment.NewLine}{notes}");

        entries.Add(Stages(work));
        entries.Add(Implementation(work));

        if (work.Implementation?.NoChange is { } noChange)
            entries.Add(NoChange(role, noChange));

        if (work.Verification is { } verification)
            entries.Add(Verification(role, verification));
        else if (work.Implementation is not null)
            entries.Add("No verification describes the current implementation.");

        if (work.ProofContract is { } contract)
            entries.AddRange(Contract(role, contract));

        if (work.Review is { } review)
            entries.AddRange(ReviewEntries(role, review, work.ReviewFindingsOpen));

        if (work.Proof is { } proof)
            entries.AddRange(ProofEntries(role, proof, work.ProofFindingsOpen));

        if (work.Delegation is { } delegation)
            entries.Add(Delegation(delegation));

        if (work.HandedBack is { } handedBack)
            entries.Add(HandedBack(role, handedBack));

        return entries;
    }

    private static string WorkTitle(TaskContextView view)
        => $"Current work of task {view.TaskId} at semantic revision {view.SemanticRevision.Ordinal} ({view.SemanticRevision.Kind}). Workflow state: {view.State}.";

    private static string SessionHeading(TaskContextView view, AgentSessionContextView session)
    {
        var text = new StringBuilder();

        text.AppendLine(WorkTitle(view));
        text.AppendLine($"This session is the {RoleName(session.Role)} of the task (profile {session.Profile}).");
        text.AppendLine($"Your assignment now: {session.Assignment}");
        text.Append($"What you may change: {session.Authority.MayChange}");

        if (session.IfBlocked is { } blocked)
        {
            text.AppendLine();
            text.AppendLine($"If it cannot be done as it stands: {blocked}");
            text.Append(session.MaySignal ? "Workflow signals are available to you as tools." : "No workflow signal is available to this session.");
        }

        return text.ToString();
    }

    private static string WorkHeading(TaskContextView view, TaskWorkContextView work)
    {
        var text = new StringBuilder();

        text.AppendLine(WorkTitle(view));
        text.AppendLine($"Reason for that state: {view.StateReason}");
        text.Append(work.Holder is { } holder
            ? $"The work is with the {RoleName(holder.Role)} (profile {holder.Profile}). What it may change: {holder.Authority.MayChange}"
            : "The task has ended: nobody holds its work.");

        if (view.AwaitingDecision is { } gate)
            text.Append($"{Environment.NewLine}Nothing proceeds until a person decides at the {Name(gate)} gate.");

        if (view.HasProvisionalWork)
            text.Append($"{Environment.NewLine}The workspace holds provisional work, done before recorded evidence: it is not approved.");

        return text.ToString();
    }

    private static IEnumerable<string> ChangedPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            yield return "Changed files: none were detected against the state the current stretch of work began with. Use `git status` and `git diff` to inspect the repository.";
            yield break;
        }

        var heading = $"Files changed in the current stretch of work ({paths.Count}; `git status` and `git diff` show the content):";

        foreach (var part in paths.Chunk(PathsPerEntry))
        {
            yield return $"{heading}{Environment.NewLine}{string.Join(Environment.NewLine, part.Select(p => $"- {p}"))}";
            heading = "Changed files, continued:";
        }
    }

    private static string Rules(WorkRulesView rules)
    {
        var text = new StringBuilder();

        text.AppendLine("Rules the work is held to:");
        text.AppendLine($"Workspace: {rules.Workspace} (a Git repository).");

        if (rules.AllowedPaths.Count > 0)
            text.AppendLine($"The work may change only: {string.Join(", ", rules.AllowedPaths)}.");

        if (rules.ProtectedPaths.Count > 0)
            text.AppendLine($"The work must not change: {string.Join(", ", rules.ProtectedPaths)}.");

        text.AppendLine(rules.Prohibitions);

        if (rules.ReservedForHuman.Count > 0)
            text.AppendLine($"Reserved for a human, never do these: {string.Join(", ", rules.ReservedForHuman)}.");

        if (rules.SpecificationChange is { } change)
            text.AppendLine($"Specification change of the task: {change}");

        if (rules.Checks.Count == 0)
        {
            text.Append("The project defines no verification check, so the controller cannot verify the work by running commands. A person judges the result.");
        }
        else
        {
            text.Append("The controller verifies the work with these checks:");

            foreach (var check in rules.Checks)
                text.Append($"{Environment.NewLine}- {check.Id}: {check.Description}");
        }

        return text.ToString();
    }

    private static string Stages(TaskWorkContextView work)
    {
        var text = new StringBuilder();

        text.AppendLine($"Execution strategy: {work.ExecutionStrategy}.");
        text.AppendLine(work.ImplementationPermitted
            ? "Everything that must precede implementation exists."
            : "Implementation is not yet permitted: an approval or the Proof Contract it requires does not exist.");
        text.Append($"Independent review: {Required(work.ReviewRequired)}. Formal PROVE: {Required(work.ProveRequired)}.");

        if (work.ProofContractMissing)
            text.Append(" No Proof Contract exists for the current semantics.");

        return text.ToString();
    }

    private static string Implementation(TaskWorkContextView work)
    {
        if (work.Implementation is not { } implementation)
            return "No implementation revision is recorded.";

        var currency = implementation.TargetsCurrentSemantics
            ? "the current one"
            : "an earlier one, so this implementation is not current";

        return $"Implementation revision: {implementation.Id} (workspace fingerprint {implementation.Fingerprint}), recorded under semantic revision {implementation.SemanticOrdinal}, {currency}.";
    }

    private static string NoChange(AgentSessionPurpose? role, NoChangeView noChange)
        => $"The conclusion that no project change is required:{Environment.NewLine}{ContextRenderer.NoChangeMeaning(role)}{Environment.NewLine}"
           + $"Result: {NoChangeText.Result} ({NoChangeText.CategoryName(noChange.Category)}){Environment.NewLine}"
           + $"Reason: {noChange.Rationale.Trim()}{Environment.NewLine}"
           + $"Evidence: {noChange.Evidence.Trim()}";

    private static string Verification(AgentSessionPurpose? role, VerificationRunView verification)
    {
        var text = new StringBuilder();

        text.Append($"Verification the controller holds for exactly this implementation (run {verification.Id}, {verification.Outcome.ToString().ToLowerInvariant()}):");

        foreach (var check in verification.Checks)
        {
            var source = check.Observation is null ? "executed by the controller" : "agent-observed, not re-executed";
            var reason = string.IsNullOrWhiteSpace(check.EvidenceReason) ? string.Empty : $" [{check.EvidenceReason}]";

            text.Append($"{Environment.NewLine}- {check.CheckId}: {check.Outcome.ToString().ToLowerInvariant()} ({source}). {check.Summary.Trim()}{reason}");
        }

        if (ContextRenderer.VerificationAdvice(role, verification.Outcome) is { } advice)
            text.Append($"{Environment.NewLine}{advice}");

        return text.ToString();
    }

    private static IEnumerable<string> Contract(AgentSessionPurpose? role, ProofContractView contract)
    {
        var heading = role == AgentSessionPurpose.Prove
            ? $"The Proof Contract (written by the working agent for semantic revision {contract.SemanticOrdinal}; it is fixed and you may not change or add claims):"
            : $"The Proof Contract in force (fixed for semantic revision {contract.SemanticOrdinal}). An independent prover judges these claims:";

        yield return $"{heading}{Environment.NewLine}Rationale: {contract.Rationale.Trim()}";

        foreach (var claim in contract.Claims)
        {
            var text = new StringBuilder();

            text.AppendLine($"Claim {claim.Id}: {claim.Statement.Trim()}");
            text.Append($"  Acceptance criterion: {claim.AcceptanceCriterion.Trim()}");

            foreach (var requirement in claim.Evidence)
                text.Append($"{Environment.NewLine}  requires: {ProofEvidenceRequirement.KindName(requirement.Kind)}:{requirement.Subject ?? "current-pass"}");

            yield return text.ToString();
        }
    }

    private static IEnumerable<string> ReviewEntries(AgentSessionPurpose? role, ReviewRoundView review, bool open)
    {
        var verdict = ContextRenderer.VerdictName(review.Verdict);
        var identity = $"review {review.Id}, round {review.Round}, {verdict}, of semantic revision {review.SemanticOrdinal}";
        var currency = review.IsCurrent
            ? "It describes the current implementation."
            : "It describes an earlier state: it is not a verdict on the current one.";
        var heading = role == AgentSessionPurpose.Review
            ? $"A previous independent review ({identity}). {currency} Check what is in the repository now; do not assume its findings were addressed, and do not assume they were not."
            : open
                ? $"Open findings of the independent review ({identity}). {currency}"
                : $"The latest independent review ({identity}). {currency}";

        if (role == AgentSessionPurpose.Prove && review.IsCurrent)
            heading = $"{heading} A claim that requires `review:current-pass` is satisfied by citing `review:{review.Id}`.";

        var notes = string.IsNullOrWhiteSpace(review.Notes) ? string.Empty : $"{Environment.NewLine}Notes: {review.Notes.Trim()}";

        yield return $"{heading}{Environment.NewLine}Summary: {review.Summary.Trim()}{notes}";

        var number = 1;

        foreach (var finding in review.Findings)
        {
            yield return $"Review finding {number++}. {finding.Title.Trim()}{(finding.Location is null ? string.Empty : $" ({finding.Location})")}{Environment.NewLine}"
                         + $"   Evidence: {finding.Evidence.Trim()}{Environment.NewLine}"
                         + $"   Impact: {finding.Impact.Trim()}{Environment.NewLine}"
                         + $"   Recommendation: {finding.Recommendation.Trim()}";
        }
    }

    private static IEnumerable<string> ProofEntries(AgentSessionPurpose? role, ProofRoundView proof, bool open)
    {
        var verdict = ProofReport.VerdictName(proof.Verdict).ToUpperInvariant();
        var identity = $"proof round {proof.Round}, {verdict}, of semantic revision {proof.SemanticOrdinal}";
        var currency = proof.IsCurrent
            ? "It describes the current implementation."
            : "It describes an earlier state: its verdicts do not hold for the current one.";
        var heading = role == AgentSessionPurpose.Prove
            ? $"A previous formal proof ({identity}). {currency} Establish each claim again from what is in the repository now; do not assume its verdicts still hold, and do not assume they do not."
            : open
                ? $"Open findings of the formal proof ({identity}). {currency}"
                : $"The latest formal proof ({identity}). {currency}";

        yield return $"{heading}{Environment.NewLine}Summary: {proof.Summary.Trim()}";

        foreach (var result in proof.Claims)
        {
            var cited = result.Evidence.Count == 0
                ? string.Empty
                : $"{Environment.NewLine}  cited: {string.Join(", ", result.Evidence.Select(e => $"{ProofEvidenceRef.KindName(e.Kind)}:{e.Value}"))}";

            yield return $"Proof result for claim {result.ClaimId}: {ProofReport.VerdictName(result.Verdict).ToUpperInvariant()}. {result.Summary.Trim()}{cited}";
        }
    }

    private static string Delegation(DelegationView delegation)
    {
        var brief = Quoted(
            $"The delegation in force (to the Worker, profile {delegation.WorkerProfile}, made at semantic revision {delegation.SemanticOrdinal}). The Primary's brief:",
            delegation.Brief.Trim());
        var why = delegation.Origin == DelegationOrigin.Adaptive
            ? $"Why it was delegated ({delegation.ReasonCategory}): {delegation.Reason.Trim()}"
            : "It was delegated because the task requires delegated execution.";

        return $"{brief}{Environment.NewLine}{why}";
    }

    private static string HandedBack(AgentSessionPurpose? role, DelegationView delegation)
    {
        var handback = Quoted(
            $"A delegation of this work (made at semantic revision {delegation.SemanticOrdinal}) was handed back. The Worker's reason, verbatim:",
            delegation.HandbackReason!.Trim());

        return role == AgentSessionPurpose.Worker
            ? handback
            : $"{handback}{Environment.NewLine}{Quoted("The brief that delegation was given:", delegation.Brief.Trim())}";
    }

    private static string Required(bool required) => required ? "required" : "not required";

    private static string RoleName(AgentSessionPurpose role)
        => role switch
        {
            AgentSessionPurpose.Review => "Reviewer",
            AgentSessionPurpose.Prove => "Prover",
            AgentSessionPurpose.Worker => "Worker",
            _ => "Primary",
        };
}
