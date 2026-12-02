using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.ReadModel;

/// <summary>Why a gate no longer describes the task. A gate is current exactly when it has none of these.</summary>
public enum GateStaleReason
{
    /// <summary>The task moved to a later semantic revision.</summary>
    SemanticRevisionSuperseded,

    /// <summary>An approval that new evidence (a reclassification, or a later WHAT) invalidated; see <see cref="GateView.Invalidation"/>.</summary>
    Invalidated,

    /// <summary>An ACCEPT gate: the task has a newer implementation revision.</summary>
    ImplementationSuperseded,

    /// <summary>An ACCEPT gate: the verification it binds is no longer the current passing verification.</summary>
    VerificationNotCurrent,

    /// <summary>An ACCEPT gate: the independent review is required and no current review passed.</summary>
    ReviewNotSatisfied,

    /// <summary>An ACCEPT gate: formal PROVE is required and no current proof passed.</summary>
    ProofNotSatisfied,
}

/// <summary>One workflow-owned gate: what it binds, whether it still describes the task, what it asks and how it was decided.</summary>
public sealed record GateView
{
    public required Guid Id { get; init; }

    public required GateType Type { get; init; }

    /// <summary>Where the gate is in its life. An approved gate that is no longer current reads <see cref="GateStatus.Invalidated"/>.</summary>
    public required GateStatus Status { get; init; }

    public required DateTimeOffset OpenedAt { get; init; }

    public required GateBindingView Binding { get; init; }

    /// <summary>
    /// True when the gate still describes the task. This is the controller's own predicate, not a recomputation. For an open gate it means the gate may still be decided; for an
    /// approved WHAT or HOW it means the approval still stands (not invalidated, replaced or amended), which the approval's own new semantic revision does not change.
    /// </summary>
    public required bool IsCurrent { get; init; }

    /// <summary>Why <see cref="IsCurrent"/> is false. Empty exactly when it is true for an open gate; a decided gate is history and may list reasons too.</summary>
    public required IReadOnlyList<GateStaleReason> StaleReasons { get; init; }

    /// <summary>Why an approved gate is no longer current; null while it is, and for a gate that was never approved.</summary>
    public required GateInvalidationView? Invalidation { get; init; }

    /// <summary>The question of a CLARIFY gate; null for any other gate.</summary>
    public required ClarificationView? Clarification { get; init; }

    /// <summary>The proposal of a WHAT gate; null for any other gate.</summary>
    public required WhatProposalView? What { get; init; }

    /// <summary>The proposal of a HOW gate; null for any other gate.</summary>
    public required HowProposalView? How { get; init; }

    /// <summary>The decision that closed the gate; null while it is open.</summary>
    public required GateDecisionView? Decision { get; init; }
}

/// <summary>What a gate binds. The binding never changes; a gate whose binding is not the task's current state is stale.</summary>
public sealed record GateBindingView
{
    public required Guid SemanticRevisionId { get; init; }

    public required int SemanticOrdinal { get; init; }

    /// <summary>The implementation an ACCEPT gate asks the human to review; null for a gate that precedes implementation.</summary>
    public required Guid? ImplementationRevisionId { get; init; }

    /// <summary>The passing verification of that implementation; null for a gate that precedes implementation.</summary>
    public required Guid? VerificationRunId { get; init; }
}

public sealed record GateInvalidationView
{
    public required GateInvalidationCause Cause { get; init; }

    public required string Reason { get; init; }

    public required Guid? ReclassificationId { get; init; }

    /// <summary>The later approved WHAT gate that superseded the WHAT a HOW was derived from; null for the other causes.</summary>
    public required Guid? SupersededByGateId { get; init; }
}

public sealed record GateDecisionView
{
    public required GateAction Action { get; init; }

    public required DateTimeOffset DecidedAt { get; init; }

    /// <summary>The human's feedback of a request for changes; null for any other action.</summary>
    public required string? Feedback { get; init; }

    /// <summary>The human's answer to a CLARIFY question, exactly as given: task context, never an approval. Null for any other action.</summary>
    public required string? Answer { get; init; }
}

public sealed record ClarificationView
{
    public required string Question { get; init; }

    /// <summary>Why the answer materially affects the task.</summary>
    public required string Reason { get; init; }

    /// <summary>The 1-based agent turn that raised it. Operational correlation.</summary>
    public required int Turn { get; init; }
}

/// <summary>
/// The WHAT a gate offers: which specification files of the project state it, and the bounded decision surface a person reads first. The text of the files is not
/// part of the model; <c>aw spec show</c> reads it.
/// </summary>
public sealed record WhatProposalView
{
    /// <summary>The specification root, relative to the workspace.</summary>
    public required string Root { get; init; }

    /// <summary>The active change the proposal was written in.</summary>
    public required string Change { get; init; }

    /// <summary>The identity of the file set: its paths, roles and normalized text.</summary>
    public required string Identity { get; init; }

    /// <summary>Every file the WHAT is made of, the current specifications it declares included.</summary>
    public required IReadOnlyList<WhatArtifactView> Artifacts { get; init; }

    public required string? Summary { get; init; }

    /// <summary>The choices the agent says are the person's to make.</summary>
    public required IReadOnlyList<SurfaceDecisionView> Decisions { get; init; }

    /// <summary>SHA-256 over the file set's identity and the decision surface: it identifies exactly what an approval binds.</summary>
    public required string ContentHash { get; init; }

    public required int Turn { get; init; }
}

public sealed record WhatArtifactView
{
    /// <summary>Relative to the workspace.</summary>
    public required string Path { get; init; }

    public required WhatArtifactRole Role { get; init; }

    /// <summary>The digest of the normalized text, which decides whether the file still says what was offered.</summary>
    public required string TextDigest { get; init; }

    /// <summary>The digest of the exact bytes that were preserved.</summary>
    public required string BytesDigest { get; init; }
}

/// <summary>One decision of a WHAT or HOW decision surface.</summary>
public sealed record SurfaceDecisionView
{
    public required string Choice { get; init; }

    /// <summary>The file of the set that states it.</summary>
    public required string Artifact { get; init; }

    public required string? Section { get; init; }
}

/// <summary>
/// The HOW a gate offers: the design files of the project that state it, what it was designed against, and the bounded decision surface a person reads first. The text of the files is not part of the model; <c>aw spec show</c> reads it.
/// </summary>
public sealed record HowProposalView
{
    /// <summary>The specification root, relative to the workspace.</summary>
    public required string Root { get; init; }

    /// <summary>The active change the design was written in.</summary>
    public required string Change { get; init; }

    /// <summary>The identity of the design: its files, roles and normalized text, and what it was designed against.</summary>
    public required string Identity { get; init; }

    /// <summary>The semantic revision whose intent the design answers.</summary>
    public required Guid IntentSemanticRevisionId { get; init; }

    /// <summary>The ordinal of that semantic revision.</summary>
    public required int IntentSemanticOrdinal { get; init; }

    /// <summary>The approved WHAT the design was made against, or null when no WHAT was in force.</summary>
    public required WhatBasisView? WhatBasis { get; init; }

    /// <summary>The change's design and every current design it was made with.</summary>
    public required IReadOnlyList<HowArtifactView> Artifacts { get; init; }

    public required string? Summary { get; init; }

    /// <summary>The technical decisions the agent says are the person's to make.</summary>
    public required IReadOnlyList<SurfaceDecisionView> Decisions { get; init; }

    /// <summary>SHA-256 over the design's identity and the decision surface: it identifies exactly what an approval binds.</summary>
    public required string ContentHash { get; init; }

    public required int Turn { get; init; }
}

/// <summary>One approved WHAT, as a HOW depends on it.</summary>
public sealed record WhatBasisView
{
    /// <summary>The WHAT gate that was approved.</summary>
    public required Guid GateId { get; init; }

    /// <summary>The semantic revision its approval created.</summary>
    public required Guid SemanticRevisionId { get; init; }

    /// <summary>The identity of the approved WHAT file set.</summary>
    public required string Identity { get; init; }
}

public sealed record HowArtifactView
{
    /// <summary>Relative to the workspace.</summary>
    public required string Path { get; init; }

    public required HowArtifactRole Role { get; init; }

    /// <summary>The digest of the normalized text, which decides whether the file still says what was offered.</summary>
    public required string TextDigest { get; init; }

    /// <summary>The digest of the exact bytes that were preserved.</summary>
    public required string BytesDigest { get; init; }
}
