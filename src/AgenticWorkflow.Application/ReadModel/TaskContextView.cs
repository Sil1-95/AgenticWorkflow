using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.ReadModel;

/// <summary>
/// The authoritative meaning of one task as it stands: the task as it was given, every later change of its meaning in order and in the words recorded, and the
/// approved WHAT and HOW by identity. A person and an agent read it for whatever no conversation can be relied on to hold.
/// <para>
/// It is projected from the task's history alone (<see cref="TaskContextProjector"/>) and is no second record: nothing in it is summarized, written by a model or
/// kept as authority, and no event is rewritten for it. The specification files stay in the project; only where they are and what they were is said.
/// </para>
/// </summary>
public sealed record TaskContextView
{
    public const int CurrentSchemaVersion = 1;

    public required int SchemaVersion { get; init; }

    /// <summary>The task's identity. For a run of the <c>aw</c> CLI it is the run id.</summary>
    public required Guid TaskId { get; init; }

    public required WorkflowState State { get; init; }

    /// <summary>The reason recorded with the last state transition (or with creation).</summary>
    public required string StateReason { get; init; }

    /// <summary>The semantic revision the task stands under now.</summary>
    public required SemanticRevisionView SemanticRevision { get; init; }

    /// <summary>The task exactly as it was given. Later entries of <see cref="History"/> may change what it asks.</summary>
    public required string OriginalTask { get; init; }

    /// <summary>One entry for every semantic revision after the first, oldest first. Nothing is left out because something later took it up.</summary>
    public required IReadOnlyList<TaskContextEntry> History { get; init; }

    /// <summary>True when the task has a WHAT stage: it is required, whether or not a WHAT is approved.</summary>
    public required bool WhatRequired { get; init; }

    /// <summary>The approved WHAT in force, or null when none is.</summary>
    public required ApprovedWhatView? What { get; init; }

    /// <summary>True when the task has a HOW stage.</summary>
    public required bool HowRequired { get; init; }

    /// <summary>The approved HOW in force, or null when none is.</summary>
    public required ApprovedHowView? How { get; init; }

    /// <summary>The gate that waits for a person's decision, or null. What it asks about is not in force.</summary>
    public required GateType? AwaitingDecision { get; init; }

    /// <summary>True when the workspace holds work done under assumptions that recorded evidence invalidated.</summary>
    public required bool HasProvisionalWork { get; init; }

    /// <summary>The current work; null only where a reader asked for the task's meaning alone.</summary>
    public required TaskWorkContextView? Work { get; init; }

    /// <summary>The session this copy was made for; null for a person.</summary>
    public AgentSessionContextView? Session { get; init; }
}

/// <summary>What changed the meaning of a task.</summary>
public enum TaskContextEntryKind
{
    /// <summary>A person requested changes to a result offered for acceptance.</summary>
    RequestedChanges,

    /// <summary>A person answered a clarification question.</summary>
    ClarificationAnswer,

    /// <summary>A person approved a WHAT proposal.</summary>
    WhatApproved,

    /// <summary>A person sent a WHAT proposal back with feedback.</summary>
    WhatChangesRequested,

    /// <summary>A person approved a HOW proposal.</summary>
    HowApproved,

    /// <summary>A person sent a HOW proposal back with feedback.</summary>
    HowChangesRequested,

    /// <summary>New evidence invalidated an approval or made a stage required.</summary>
    NewEvidence,

    /// <summary>Any other recorded change, told by its explanation.</summary>
    OtherChange,
}

/// <summary>Where an entry comes from.</summary>
public enum TaskContextSource
{
    Person,

    /// <summary>A working agent's report: its claim, which a person's decision outranks.</summary>
    Agent,

    /// <summary>The controller's own observation.</summary>
    Controller,

    /// <summary>The record names no author beyond the revision itself.</summary>
    Record,
}

/// <summary>One change of a task's meaning, identified by the semantic revision it created.</summary>
public sealed record TaskContextEntry
{
    /// <summary>The ordinal of the semantic revision, unique and increasing within the task: what a history is read from.</summary>
    public required int Ordinal { get; init; }

    public required Guid SemanticRevisionId { get; init; }

    /// <summary>The recorded kind of the semantic revision.</summary>
    public required string RevisionKind { get; init; }

    public required TaskContextEntryKind Kind { get; init; }

    public required TaskContextSource Source { get; init; }

    public required DateTimeOffset RecordedAt { get; init; }

    /// <summary>The gate a person decided; null for what no gate recorded.</summary>
    public required Guid? GateId { get; init; }

    /// <summary>The question a person answered.</summary>
    public string? Question { get; init; }

    /// <summary>Why the answer was said to matter.</summary>
    public string? QuestionReason { get; init; }

    /// <summary>The person's feedback or answer, or the reported evidence, exactly as recorded; null where nothing was said.</summary>
    public string? Text { get; init; }

    /// <summary>The stage new evidence names.</summary>
    public ReclassificationStage? Stage { get; init; }

    /// <summary>Why the evidence was said to matter.</summary>
    public string? Reason { get; init; }

    /// <summary>For new evidence: true when it invalidated an approval of its stage, false when it made the stage required.</summary>
    public bool? InvalidatedApproval { get; init; }

    /// <summary>The change directory of the proposal a person decided.</summary>
    public string? ProposalChange { get; init; }

    /// <summary>The identity of the file set a person decided.</summary>
    public string? ProposalIdentity { get; init; }

    /// <summary>For an approval: true while it is in force. A superseded or invalidated approval is history and no authority.</summary>
    public bool? ApprovalInForce { get; init; }

    /// <summary>The explanation recorded with the semantic revision.</summary>
    public required string Explanation { get; init; }
}

/// <summary>A specification file an approval covers: where it is and what it was, never what it says.</summary>
public sealed record AnchoredFileView(string Path, string Role, string Digest);

/// <summary>The approved WHAT in force.</summary>
public sealed record ApprovedWhatView
{
    /// <summary>The change directory, relative to the workspace.</summary>
    public required string Change { get; init; }

    public required string Identity { get; init; }

    public required Guid GateId { get; init; }

    public required Guid ApprovalSemanticRevisionId { get; init; }

    public required IReadOnlyList<AnchoredFileView> Files { get; init; }
}

/// <summary>The approved HOW in force, with what it was designed against.</summary>
public sealed record ApprovedHowView
{
    /// <summary>The change directory, relative to the workspace.</summary>
    public required string Change { get; init; }

    public required string Identity { get; init; }

    public required Guid IntentSemanticRevisionId { get; init; }

    /// <summary>The approved WHAT the design was made against, or null when no WHAT was in force.</summary>
    public required WhatBasisView? WhatBasis { get; init; }

    public required IReadOnlyList<AnchoredFileView> Files { get; init; }
}

/// <summary>One page of a task context (<see cref="TaskContextPages"/>) for a consumer that loads it piece by piece.</summary>
public sealed record TaskContextPageView
{
    public required int SchemaVersion { get; init; }

    public required Guid TaskId { get; init; }

    /// <summary>The part of the context the page belongs to.</summary>
    public required string View { get; init; }

    /// <summary>The ordinal of the semantic revision the task stood under when the page was read.</summary>
    public required int SemanticRevision { get; init; }

    public required string Text { get; init; }

    /// <summary>The cursor of the next page, or null when this part is complete.</summary>
    public required string? NextCursor { get; init; }
}
