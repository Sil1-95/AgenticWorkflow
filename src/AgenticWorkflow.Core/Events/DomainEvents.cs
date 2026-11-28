using AgenticWorkflow.Core.Authority;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Policy;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Reviews;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Core.Events;

/// <summary>
/// A fact that happened to a task. The hierarchy is closed (private-protected constructor): only the kernel
/// defines event types, so the replay switch is exhaustive by construction. Payloads carry no task id or
/// timestamp of their own beyond what the records inside them define; those live on <see cref="EventEnvelope"/>.
/// </summary>
public abstract record DomainEvent
{
    private protected DomainEvent()
    {
    }

    /// <summary>Stable machine-readable name of the event type.</summary>
    public abstract string Kind { get; }
}

public static class EventKinds
{
    public const string TaskCreated = "task_created";
    public const string WorkflowStateChanged = "workflow_state_changed";
    public const string SemanticRevisionCreated = "semantic_revision_created";
    public const string ImplementationRevisionRecorded = "implementation_revision_recorded";
    public const string RoleBound = "role_bound";
    public const string AuthorityEnvelopeChanged = "authority_envelope_changed";
    public const string PolicyDecisionRecorded = "policy_decision_recorded";
    public const string VerificationRecorded = "verification_recorded";
    public const string GateOpened = "gate_opened";
    public const string GateDecided = "gate_decided";
    public const string ReclassificationRecorded = "reclassification_recorded";
    public const string ReviewRequested = "review_requested";
    public const string ReviewRecorded = "review_recorded";
    public const string ProofContractRecorded = "proof_contract_recorded";
    public const string ProofRecorded = "proof_recorded";
    public const string ExecutionDelegated = "execution_delegated";
    public const string ExecutionReturned = "execution_returned";
    public const string RoleRebound = "role_rebound";
    public const string RoleMaterialized = "role_materialized";
    public const string NoChangeReported = "no_change_reported";
}

/// <summary>
/// First event of every stream. Creates the task in RUNNING together with its initial semantic revision and the acceptance requirement it will be
/// completed under: a human-required task completes only through an accepted gate.
/// <see cref="WhatRequired"/> records the human's per-run requirement that the WHAT be approved before implementation; it is persisted here, in the
/// authoritative creation, so nothing later can remove it.
/// <see cref="HowRequired"/> is the same for the HOW (implementation strategy) approval; the two requirements are independent.
/// <see cref="ReviewRequired"/> is the same for the independent REVIEW of the verified implementation; it implies neither the WHAT nor the HOW, and neither
/// implies it.
/// <see cref="ProveRequired"/> is the same for formal PROVE (a Proof Contract judged by an independent prover); it implies none of the others and none implies it.
/// <see cref="ExecutionStrategy"/> says how execution may be composed (whether a Worker may exist).
/// </summary>
public sealed record TaskCreated(
    string Intent,
    CompletionBoundary CompletionBoundary,
    SemanticRevision InitialSemanticRevision,
    AcceptanceRequirement Acceptance,
    bool WhatRequired = false,
    bool HowRequired = false,
    bool ReviewRequired = false,
    bool ProveRequired = false,
    ExecutionStrategy ExecutionStrategy = ExecutionStrategy.Adaptive) : DomainEvent
{
    public override string Kind => EventKinds.TaskCreated;
}

/// <summary>An explicit, reasoned workflow-state change. <see cref="From"/> is recorded so history is self-checking.</summary>
public sealed record WorkflowStateChanged(WorkflowState From, WorkflowState To, string Reason) : DomainEvent
{
    public override string Kind => EventKinds.WorkflowStateChanged;
}

public sealed record SemanticRevisionCreated(SemanticRevision Revision) : DomainEvent
{
    public override string Kind => EventKinds.SemanticRevisionCreated;
}

public sealed record ImplementationRevisionRecorded(ImplementationRevision Revision) : DomainEvent
{
    public override string Kind => EventKinds.ImplementationRevisionRecorded;
}

/// <summary>
/// The Primary concluded that the task needs no project change. One atomic fact: the <see cref="Disposition"/> and the one <see cref="Revision"/> that identifies
/// the exact workspace state it is about, so the conclusion never exists without that state and the state is never mistaken for an implementation: work that
/// changed the project is recorded only by <see cref="ImplementationRevisionRecorded"/>. Verification, REVIEW, PROVE and ACCEPT bind that revision as usual.
/// </summary>
public sealed record NoChangeReported(NoChangeDisposition Disposition, ImplementationRevision Revision) : DomainEvent
{
    public override string Kind => EventKinds.NoChangeReported;
}

/// <summary>A role that had no binding was explicitly bound to a profile. An existing binding is replaced only by <see cref="RoleRebound"/>.</summary>
public sealed record RoleBound(RoleBinding Binding) : DomainEvent
{
    public override string Kind => EventKinds.RoleBound;
}

/// <summary>
/// A person replaced the binding of a role that had never materialized. <see cref="PreviousProfile"/> is recorded so history is self-checking; the earlier binding
/// stays in the history. It changes nothing but that one binding.
/// </summary>
public sealed record RoleRebound(RoleBinding Binding, ProfileId PreviousProfile, BindingChangeOrigin Origin) : DomainEvent
{
    public override string Kind => EventKinds.RoleRebound;
}

/// <summary>
/// A native agent conversation started as a role's instance, under the profile bound to the role. From the first one on the role's binding cannot be replaced.
/// It changes no state, revision or evidence. A resumed conversation is the same instance and is not recorded again.
/// </summary>
public sealed record RoleMaterialized(RoleInstance Instance) : DomainEvent
{
    public override string Kind => EventKinds.RoleMaterialized;
}

/// <summary>
/// The Primary handed EXECUTE under one semantic revision to a Worker. From here on execution is the Worker's, until a new semantic revision or its handback.
/// </summary>
public sealed record ExecutionDelegated(ExecutionDelegation Delegation) : DomainEvent
{
    public override string Kind => EventKinds.ExecutionDelegated;
}

/// <summary>
/// The Worker handed the active delegation back without changing the task's meaning: execution is the Primary's again. It records no implementation and
/// invalidates nothing.
/// </summary>
public sealed record ExecutionReturned(ExecutionHandback Handback) : DomainEvent
{
    public override string Kind => EventKinds.ExecutionReturned;
}

/// <summary>The whole authority envelope was replaced under the stated (current) semantic revision.</summary>
public sealed record AuthorityEnvelopeChanged(
    SemanticRevisionId SemanticRevisionId,
    AuthorityEnvelope Envelope,
    string Reason) : DomainEvent
{
    public override string Kind => EventKinds.AuthorityEnvelopeChanged;
}

public sealed record PolicyDecisionRecorded(PolicyDecision Decision) : DomainEvent
{
    public override string Kind => EventKinds.PolicyDecisionRecorded;
}

/// <summary>A finished lightweight verification of one exact implementation revision.</summary>
public sealed record VerificationRecorded(VerificationRun Run) : DomainEvent
{
    public override string Kind => EventKinds.VerificationRecorded;
}

/// <summary>
/// A workflow-owned human gate was opened over the exact state it binds. Applying it moves the task from RUNNING to AWAITING_HUMAN;
/// from then on only a <see cref="GateDecided"/> can move the task, never a plain state change.
/// </summary>
public sealed record GateOpened(Gate Gate) : DomainEvent
{
    public override string Kind => EventKinds.GateOpened;
}

/// <summary>
/// The one decision that closes the open gate. Applying it moves the task: accept to COMPLETED, request changes to RUNNING,
/// cancel to CANCELLED.
/// </summary>
public sealed record GateDecided(GateDecision Decision) : DomainEvent
{
    public override string Kind => EventKinds.GateDecided;
}

/// <summary>
/// New evidence invalidated the assumptions of a stage. One atomic fact: the <see cref="Reclassification"/> (evidence, stage, the exact gates it invalidated)
/// and the one <see cref="SemanticRevision"/> (kind <c>agent_reclassification</c>) it creates, so a reclassification never exists without its revision. The task stays
/// RUNNING; the stage it targets is unsatisfied until a new proposal is approved. Nothing is deleted: the invalidated gates, implementation and verification remain in
/// history and are simply no longer current.
/// </summary>
public sealed record ReclassificationRecorded(Reclassification Reclassification, SemanticRevision Revision) : DomainEvent
{
    public override string Kind => EventKinds.ReclassificationRecorded;
}

/// <summary>
/// The working agent asked for an independent REVIEW. Additive only: it adds the requirement, creates no semantic revision, invalidates no gate and can never be
/// undone. Like a reclassification it is a recorded fact, never parsed from prose.
/// </summary>
public sealed record ReviewRequested(ReviewRequest Request) : DomainEvent
{
    public override string Kind => EventKinds.ReviewRequested;
}

/// <summary>
/// An independent review of the current verified implementation was recorded: the reviewer's report with the provenance that makes it count. It changes no state
/// but the review history; whether it satisfies the requirement is derived from what it is bound to (see <c>WorkflowTask.ReviewStatus</c>).
/// </summary>
public sealed record ReviewRecorded(Review Review) : DomainEvent
{
    public override string Kind => EventKinds.ReviewRecorded;
}

/// <summary>
/// The working agent submitted its Proof Contract, bound to the semantic revision it was written for. Recording it is also how the agent adds PROVE to a run that did
/// not force it: additive only, creating no semantic revision, invalidating nothing and never undone. Like a reclassification it is a recorded fact, never parsed from prose.
/// </summary>
public sealed record ProofContractRecorded(ProofContract Contract) : DomainEvent
{
    public override string Kind => EventKinds.ProofContractRecorded;
}

/// <summary>
/// A formal proof over the current Proof Contract was recorded: the prover's report with the provenance that makes it count. It changes no state but the proof
/// history; whether it satisfies the requirement is derived from what it is bound to (see <c>WorkflowTask.ProofStatus</c>).
/// </summary>
public sealed record ProofRecorded(Proof Proof) : DomainEvent
{
    public override string Kind => EventKinds.ProofRecorded;
}
