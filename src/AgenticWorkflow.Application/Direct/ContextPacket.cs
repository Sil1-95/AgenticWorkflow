using System.Collections.Immutable;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Reviews;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Specifications;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Application.Direct;

/// <summary>
/// What one agent is told of a task: a small, deterministic projection of the authoritative state (where the task stands, the project files it points at and the
/// workspace as observed) for the role that acts. It orients and does not remember: the history of the task's meaning is not repeated in it but read from the
/// durable task context (<see cref="TaskContextView"/>), so its size does not grow with that history and a conversation that is compacted, replaced or lost
/// loses no authority. It is not authority itself and is never kept. Which parts a role is given is decided by <see cref="ContextProjection"/>; how a part reads is decided once, by
/// <see cref="ContextRenderer"/>.
/// <para>A part that is null or empty is not part of this packet.</para>
/// </summary>
internal sealed record ContextPacket(ContextIdentity Identity, ContextAssignment Assignment)
{
    /// <summary>The task as it was given, which later changes may have amended; null in a packet that only follows up a message.</summary>
    public string? Intent { get; init; }

    public ApprovedWhatView? What { get; init; }

    public ApprovedHowView? How { get; init; }

    /// <summary>True when the recorded reclassification in force says the workspace holds work done before it.</summary>
    public bool HasProvisionalWork { get; init; }

    public WorkState? Work { get; init; }

    public ProofContract? ProofContract { get; init; }

    /// <summary>For an agent that works, the review whose findings are open; for a judge, the review it is given.</summary>
    public Review? Review { get; init; }

    /// <summary>For an agent that works, the proof whose findings are open; for a judge, the proof it is given.</summary>
    public Proof? Proof { get; init; }

    /// <summary>For a Worker, why an earlier delegation of the same work was handed back.</summary>
    public ExecutionHandback? EarlierHandback { get; init; }
}

/// <summary>Which task, which meaning of it, and who is told.</summary>
/// <param name="Profile">The profile the role is bound to.</param>
/// <param name="Change">The specification change of the task, while it has a specification layout in force.</param>
internal sealed record ContextIdentity(
    TaskId Task,
    AgentSessionPurpose Role,
    ProfileId Profile,
    ExecutionStrategy Strategy,
    SemanticRevision Revision,
    SpecificationChange? Change);

/// <summary>What the reader is there to do now.</summary>
internal enum AssignmentKind
{
    AuthorWhat,
    AuthorHow,
    WriteProofContract,
    Delegate,
    Implement,
    ExecuteDelegation,
    AddressFindings,
    Review,
    Prove,
}

/// <summary>The current assignment, with the controller's write authority for it: the very one its turn is enforced by.</summary>
/// <param name="MaySignal">True when the runtime lets this conversation raise workflow signals.</param>
/// <param name="Delegation">For a Worker, the delegation it executes.</param>
internal sealed record ContextAssignment(AssignmentKind Kind, WriteAuthority Authority, bool MaySignal, ExecutionDelegation? Delegation = null);

/// <summary>Where the work stands.</summary>
/// <param name="ChangedPaths">The workspace paths that differ from the state the current stretch of work began with.</param>
/// <param name="Implementation">The latest recorded implementation revision, whether or not it is still current.</param>
/// <param name="ImplementationOf">The ordinal of the semantic revision that implementation was recorded under.</param>
/// <param name="Verification">The verification of that implementation, only while the implementation is current.</param>
/// <param name="NoChange">The conclusion that nothing should be changed, only while it describes the task.</param>
internal sealed record WorkState(
    ImmutableArray<string> ChangedPaths,
    ImplementationRevision? Implementation,
    int? ImplementationOf,
    VerificationRun? Verification,
    NoChangeDisposition? NoChange);
