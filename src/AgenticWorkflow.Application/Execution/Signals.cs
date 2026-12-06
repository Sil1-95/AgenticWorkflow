using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Execution;

// The agent-to-controller signal. A native question is something the agent's own interface asks a person; a workflow signal is something the agent
// deliberately tells the CONTROLLER, through a typed, bounded channel the runtime provides. Nothing here knows Claude, hooks, MCP or Herdr: a runtime
// translates its own mechanism into these values, and the controller never reads terminal text, transcripts or prose to find one.

/// <summary>
/// The agent deliberately asked the workflow for a human-owned answer, because something the task depends on is missing or ambiguous and it cannot be settled
/// from the repository. <see cref="Question"/> is what the person is asked and <see cref="Reason"/> why the answer materially affects the work. Both are
/// bounded by Core when the gate is opened (<c>ClarificationRequest</c>); they are display text, never authority.
/// </summary>
public sealed record AgentClarificationSignal(string Question, string Reason)
{
    /// <summary>
    /// The name of the capability as the agent sees it. Part of the provider-neutral contract: a runtime must expose a tool of exactly this name (under whatever
    /// prefix its own harness adds), taking a <c>question</c> and a <c>reason</c>, and the direct-path instructions refer to it by this name.
    /// </summary>
    public const string ToolName = "request_clarification";
}

/// <summary>One decision of a WHAT or HOW proposal as the agent wrote it: what is to be decided, the project file that states it and, optionally, the section.</summary>
public sealed record AgentSurfaceDecision(string Decision, string Artifact, string? Section = null);

/// <summary>
/// The agent says the WHAT it wrote in the task's change files is ready for a person to approve. It names the current specifications that are relevant to it
/// (<see cref="BaseSpecs"/>) and the decisions that are the person's to make. It carries no specification text and no identity of any file: the controller reads
/// the files and computes those itself. Every member is bounded and checked when the gate is opened; none is authority. It is a distinct signal from
/// <see cref="AgentClarificationSignal"/>: a question asks for missing information, a proposal asks for approval of a specification.
/// </summary>
public sealed record AgentWhatSignal(IReadOnlyList<string> BaseSpecs, string? Summary, IReadOnlyList<AgentSurfaceDecision> Decisions)
{
    /// <summary>
    /// The name of the capability as the agent sees it. Part of the provider-neutral contract: a runtime must expose a tool of exactly this name (under whatever
    /// prefix its own harness adds), taking a <c>base_specs</c> list, an optional <c>summary</c> and a <c>decisions</c> list of <c>decision</c>, <c>artifact</c> and
    /// optional <c>section</c>, and the direct-path instructions refer to it by this name.
    /// </summary>
    public const string ToolName = "propose_what";
}

/// <summary>
/// The agent says the design it wrote in the task's change files is ready for a person to approve. It names the further current designs it builds on
/// (<see cref="BaseDesigns"/>; those beside the current specifications of an approved WHAT take part whether named or not) and the technical decisions that are
/// the person's to make. Like <see cref="AgentWhatSignal"/> it carries no file text and no identity of any file: the controller reads the files and computes
/// those itself. Every member is bounded and checked when the gate is opened; none is authority. The WHAT is intent, the HOW is design.
/// </summary>
public sealed record AgentHowSignal(IReadOnlyList<string> BaseDesigns, string? Summary, IReadOnlyList<AgentSurfaceDecision> Decisions)
{
    /// <summary>
    /// The name of the capability as the agent sees it. Part of the provider-neutral contract: a runtime must expose a tool of exactly this name (under whatever
    /// prefix its own harness adds), taking a <c>base_designs</c> list, an optional <c>summary</c> and a <c>decisions</c> list of <c>decision</c>, <c>artifact</c>
    /// and optional <c>section</c>, and the direct-path instructions refer to it by this name.
    /// </summary>
    public const string ToolName = "propose_how";
}

/// <summary>
/// The agent deliberately reported new evidence that invalidates the assumptions of a stage the workflow already settled, or never opened. It is a typed
/// report, never a transcript or prose to be interpreted: <see cref="Evidence"/> is what was found, <see cref="Stage"/> the earliest stage that must be reconsidered
/// (the WHAT when the intent itself is in question, the HOW when only the strategy is) and <see cref="Reason"/> why that evidence means the stage no longer holds.
/// All three are display text or a closed enum, bounded by Core when the reclassification is recorded; none is authority. It can only add rigor: there is no
/// signal that removes a requirement, and a report that changes nothing (the stage is already being reconsidered) is refused.
/// </summary>
public sealed record AgentReclassificationSignal(string Evidence, ReclassificationStage Stage, string Reason)
{
    /// <summary>
    /// The name of the capability as the agent sees it. Part of the provider-neutral contract: a runtime must expose a tool of exactly this name (under whatever
    /// prefix its own harness adds), taking an <c>evidence</c>, a <c>stage</c> ("what" or "how") and a <c>reason</c>, and the direct-path instructions refer to it by this name.
    /// </summary>
    public const string ToolName = "report_reclassification";
}

/// <summary>
/// The agent deliberately asked for an independent REVIEW of its verified work. Additive only: it can add the requirement and never remove one, it is not a
/// semantic change and it invalidates nothing. <see cref="Reason"/> is display text bounded by Core when the request is recorded.
/// </summary>
public sealed record AgentReviewRequestSignal(string Reason)
{
    /// <summary>The name of the capability as the agent sees it: a tool of exactly this name taking a <c>reason</c>.</summary>
    public const string ToolName = "request_review";
}

/// <summary>
/// The Primary deliberately delegated execution to a Worker: <see cref="Brief"/> is what the Worker is asked to do; <see cref="Category"/> and
/// <see cref="Rationale"/> say why a separate session is worth it (required where the Primary chooses to delegate, absent where the person required it). Bounded
/// and validated by Core when it is recorded. It approves nothing: it is refused while a required stage is unapproved. It ends the Primary's turn.
/// </summary>
public sealed record AgentDelegationSignal(string Brief, DelegationReasonCategory? Category = null, string? Rationale = null)
{
    /// <summary>The name of the capability as the Primary sees it: a tool of exactly this name taking a <c>brief</c> and, when asked, its reason.</summary>
    public const string ToolName = "delegate_execution";
}

/// <summary>
/// The Worker handed its delegation back to the Primary: it cannot complete the work as bounded, and nothing about the task's meaning changed (new evidence is
/// reported as such instead). It ends the Worker's turn.
/// </summary>
public sealed record AgentHandbackSignal(string Reason)
{
    /// <summary>The name of the capability as the Worker sees it: a tool of exactly this name taking a <c>reason</c>.</summary>
    public const string ToolName = "return_execution";
}

/// <summary>
/// The Primary concluded that the task needs no project change: the outcome already holds, or the task rightly modifies nothing. <see cref="Evidence"/> is what it
/// observed. The only way an unchanged workspace counts as the task's result; it claims nothing about verification and ends the Primary's turn. Bounded by Core
/// when it is recorded (<c>NoChangeDisposition</c>).
/// </summary>
public sealed record AgentNoChangeSignal(NoChangeCategory Category, string Rationale, string Evidence)
{
    /// <summary>The name of the capability as the Primary sees it: a tool of exactly this name taking a <c>category</c>, a <c>rationale</c> and <c>evidence</c>.</summary>
    public const string ToolName = "report_no_change";
}

/// <summary>One finding of a submitted review, exactly as the reviewer wrote it. Bounded and validated by Core when the report is built.</summary>
public sealed record AgentReviewFinding(string Title, string Evidence, string Impact, string Recommendation, string? Location);

/// <summary>
/// The independent reviewer's structured report, submitted by its one capability, never read from the terminal or a transcript. <see cref="Verdict"/> is the text
/// the reviewer chose ("PASS" or "CHANGES_REQUIRED"); anything else is a malformed report. Every member is validated and bounded by Core when the report is recorded.
/// </summary>
public sealed record AgentReviewSubmission(string Verdict, string Summary, IReadOnlyList<AgentReviewFinding> Findings, string? Notes)
{
    /// <summary>The name of the capability as the reviewer sees it: a tool of exactly this name taking the members of this record.</summary>
    public const string ToolName = "submit_review";
}

/// <summary>
/// One claim of a submitted Proof Contract, exactly as the agent wrote it. <see cref="Evidence"/> entries are (kind, subject) pairs of the closed vocabulary
/// (<c>verification</c> with a configured check name, <c>review</c> with no subject or <c>current-pass</c>, <c>observation</c> with a short description). Bounded and
/// validated by Core when the contract is built; a malformed contract is rejected whole.
/// </summary>
public sealed record AgentProofClaim(string Id, string Statement, IReadOnlyList<AgentProofEvidenceRequirement> Evidence, string AcceptanceCriterion);

/// <summary>One evidence requirement of a submitted claim: a kind from the closed vocabulary and its subject.</summary>
public sealed record AgentProofEvidenceRequirement(string Kind, string? Subject);

/// <summary>
/// The working agent's structured Proof Contract: the consequential claims its work must make true and the closed-vocabulary evidence each needs. Additive: it can add
/// the PROVE requirement to a run that did not force it and never remove one. It is a typed signal, never read from prose, and it is not itself proof of anything.
/// </summary>
public sealed record AgentProveRequestSignal(string Rationale, IReadOnlyList<AgentProofClaim> Claims)
{
    /// <summary>The name of the capability as the agent sees it: a tool of exactly this name taking the members of this record.</summary>
    public const string ToolName = "request_prove";
}

/// <summary>One claim result of a submitted proof, exactly as the prover wrote it. <see cref="Evidence"/> are typed references (<c>verification:name</c>, <c>review:id</c>, <c>command:evidence-id</c>, <c>file:evidence-id</c>).</summary>
public sealed record AgentProofClaimResult(string ClaimId, string Verdict, IReadOnlyList<string> Evidence, string Summary);

/// <summary>
/// The independent prover's structured report, submitted by its one capability, never read from the terminal or a transcript. The overall verdict is derived from the
/// claim verdicts by Core, never submitted. Every member is validated and bounded by Core when the proof is recorded.
/// </summary>
public sealed record AgentProofSubmission(string Summary, IReadOnlyList<AgentProofClaimResult> Claims)
{
    /// <summary>The name of the capability as the prover sees it: a tool of exactly this name taking the members of this record.</summary>
    public const string ToolName = "submit_proof";
}

/// <summary>The capability an independent prover is given to observe one file of the workspace as citable evidence: the content it is returned is recorded, with its reference.</summary>
public static class AgentFileObservation
{
    /// <summary>The name of the capability as the prover sees it: a tool of exactly this name taking <c>path</c>.</summary>
    public const string ToolName = "observe_file";
}

/// <summary>
/// Optional capability of an <see cref="IAgentRuntime"/> (the same pattern as <c>IExecutionEvidenceSource</c> and <see cref="IAgentConversationRuntime"/>): it can
/// report the signals an agent raised during one turn of one session. A runtime without it is simply never asked, and an agent run on it cannot raise a
/// workflow question.
/// <para>
/// The runtime is responsible for the signal's identity: only a signal raised by <em>that</em> session during <em>that</em> turn is reported. A signal from
/// another session, an earlier turn, a stale channel or a forged record never appears here.
/// </para>
/// </summary>
public interface IAgentSignalSource
{
    /// <summary>True when this runtime can receive workflow signals from sessions it launches for <paramref name="profile"/>.</summary>
    bool CanSignal(ProfileId profile);

    /// <summary>
    /// The same for sessions launched for <paramref name="purpose"/>: one profile may be launched differently for each (a Primary, a Worker, a reviewer and a prover are offered
    /// different capabilities). A runtime that launches every purpose alike answers as for the profile.
    /// </summary>
    bool CanSignal(ProfileId profile, AgentSessionPurpose purpose) => CanSignal(profile);

    /// <summary>
    /// The execution delegations the Primary raised in <paramref name="turn"/> of <paramref name="session"/>, under the same identity rules as
    /// <see cref="CollectClarificationsAsync"/>. A runtime that has no such signal reports none.
    /// </summary>
    Task<IReadOnlyList<AgentDelegationSignal>> CollectDelegationsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentDelegationSignal>>([]);

    /// <summary>The no-change conclusions the Primary raised in <paramref name="turn"/> of <paramref name="session"/>, under the same identity rules.</summary>
    Task<IReadOnlyList<AgentNoChangeSignal>> CollectNoChangeReportsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentNoChangeSignal>>([]);

    /// <summary>The handbacks the Worker raised in <paramref name="turn"/> of <paramref name="session"/>, under the same identity rules.</summary>
    Task<IReadOnlyList<AgentHandbackSignal>> CollectHandbacksAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentHandbackSignal>>([]);

    /// <summary>
    /// The clarification signals the agent raised in <paramref name="turn"/> of <paramref name="session"/>, in the order they arrived. Normally zero or one: the
    /// runtime stops the turn at the first. More than one is reported as such, never merged, so the controller can reject the conflict.
    /// </summary>
    Task<IReadOnlyList<AgentClarificationSignal>> CollectClarificationsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default);

    /// <summary>
    /// The WHAT proposals the agent raised in <paramref name="turn"/> of <paramref name="session"/>, under the same identity rules as
    /// <see cref="CollectClarificationsAsync"/>: only this session and this turn, in arrival order, never merged. A runtime that has no such signal reports none.
    /// </summary>
    Task<IReadOnlyList<AgentWhatSignal>> CollectWhatProposalsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentWhatSignal>>([]);

    /// <summary>
    /// The HOW proposals the agent raised in <paramref name="turn"/> of <paramref name="session"/>, under the same identity rules as
    /// <see cref="CollectClarificationsAsync"/>: only this session and this turn, in arrival order, never merged. A runtime that has no such signal reports none.
    /// </summary>
    Task<IReadOnlyList<AgentHowSignal>> CollectHowProposalsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentHowSignal>>([]);

    /// <summary>
    /// The reclassification reports the agent raised in <paramref name="turn"/> of <paramref name="session"/>, under the same identity rules as
    /// <see cref="CollectClarificationsAsync"/>: only this session and this turn, in arrival order, never merged. A runtime that has no such signal reports none.
    /// </summary>
    Task<IReadOnlyList<AgentReclassificationSignal>> CollectReclassificationsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentReclassificationSignal>>([]);

    /// <summary>
    /// The review requests the agent raised in <paramref name="turn"/> of <paramref name="session"/>, under the same identity rules as
    /// <see cref="CollectClarificationsAsync"/>. A runtime that has no such signal reports none.
    /// </summary>
    Task<IReadOnlyList<AgentReviewRequestSignal>> CollectReviewRequestsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentReviewRequestSignal>>([]);

    /// <summary>
    /// The review reports the reviewer session submitted in <paramref name="turn"/>, under the same identity rules: only this session and this turn, in arrival order,
    /// never merged (more than one is reported as such so the controller can reject the duplicate). A runtime that has no such signal reports none.
    /// </summary>
    Task<IReadOnlyList<AgentReviewSubmission>> CollectReviewSubmissionsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentReviewSubmission>>([]);

    /// <summary>
    /// The Proof Contracts the working agent submitted in <paramref name="turn"/> of <paramref name="session"/>, under the same identity rules as
    /// <see cref="CollectClarificationsAsync"/>: only this session and this turn, in arrival order, never merged (more than one is reported as such so the controller can reject the duplicate).
    /// A runtime that has no such signal reports none.
    /// </summary>
    Task<IReadOnlyList<AgentProveRequestSignal>> CollectProveRequestsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentProveRequestSignal>>([]);

    /// <summary>
    /// The proof reports the prover session submitted in <paramref name="turn"/>, under the same identity rules: only this session and this turn, in arrival order,
    /// never merged (more than one is reported as such so the controller can reject the duplicate). A runtime that has no such signal reports none.
    /// </summary>
    Task<IReadOnlyList<AgentProofSubmission>> CollectProofSubmissionsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentProofSubmission>>([]);
}

/// <summary>
/// Where the controller keeps the workspace baseline of a stretch of work across the process boundary of a CLARIFY wait. The baseline is saved <em>before</em>
/// the question is opened, keyed by the question's gate id, so the stretch that continues after the answer is judged against the workspace as it was before the
/// agent asked (the continuation baseline, reused: the same record serves a requested-changes continuation, keyed by its gate).
/// </summary>
public interface IContinuationBaselineSink
{
    /// <summary>Durably records <paramref name="baseline"/> for <paramref name="gate"/> of <paramref name="task"/>. Throws when it could not be kept.</summary>
    Task SaveAsync(TaskId task, GateId gate, ImplementationState baseline, CancellationToken cancellationToken = default);
}

/// <summary>
/// The optional agent-signal capabilities bundled for the runner (the CLARIFY question, the WHAT proposal and the HOW proposal): how a signal arrives, and what
/// the controller keeps outside the process for it, which is the baseline of a wait, the files a WHAT offered and the start of a turn not yet judged.
/// </summary>
public sealed record AgentClarificationSupport(IAgentSignalSource Signals, IContinuationBaselineSink Baselines, ISpecificationSnapshotStore Snapshots, IUnjudgedTurnStore UnjudgedTurns);
