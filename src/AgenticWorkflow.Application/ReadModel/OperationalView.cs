using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Application.ReadModel;

/// <summary>Whether a process currently holds the run, so that an agent session of it can still be answered.</summary>
public enum Liveness
{
    /// <summary>A process holds the run now.</summary>
    Live,

    /// <summary>No process holds the run.</summary>
    NotLive,

    /// <summary>The host could not tell.</summary>
    Unknown,
}

/// <summary>Whether the working tree still is exactly the state the pending ACCEPT gate was verified against (checked at the moment the decision is made, too).</summary>
public enum WorkingTreeState
{
    Unchanged,
    Changed,

    /// <summary>It was not checked (no pending ACCEPT gate, an unknown workspace, or a workspace that could not be read).</summary>
    NotChecked,
}

/// <summary>
/// Facts about a run that are not workflow state. The host of the run supplies them (the CLI reads the run's own files; a controller will know them directly);
/// they annotate the model and never change what the workflow facts say. Everything here is optional: a fact that is unknown is null, never guessed.
/// </summary>
public sealed record OperationalView
{
    public required ProjectView? Project { get; init; }

    public required Liveness Liveness { get; init; }

    /// <summary>Where the agent waits for a person in its own interface, when the host recorded it.</summary>
    public required NativeInteractionView? NativeInteraction { get; init; }

    /// <summary>Whether a native conversation of the agent is recorded for resuming, and under which profile. The identifiers of the sessions that took part are reported with their roles and evidence.</summary>
    public required NativeConversationView? NativeConversation { get; init; }

    /// <summary>How the run's own process ended last, for context; the workflow facts are authoritative where it disagrees.</summary>
    public required LastProcessView? LastProcess { get; init; }

    /// <summary>The state of the working tree against a pending ACCEPT gate.</summary>
    public required WorkingTreeState WorkingTree { get; init; }

    /// <summary>
    /// Whether a workspace baseline is recorded for the pending recoverable continuation; null when none is pending. False alone does not mean a continue is refused: a due
    /// review or proof is also continued while the workspace still is the verified candidate.
    /// </summary>
    public required bool? ContinuationBaselineRecorded { get; init; }

    /// <summary>
    /// Whether the project files still say what the pending WHAT gate offers, or else what was approved. Null when there is neither, when the task is over, or when
    /// the workspace is unknown.
    /// </summary>
    public required SpecificationFilesView? WhatFiles { get; init; }

    /// <summary>
    /// The same for the design files of the pending or approved HOW. A HOW also rests on the files of its WHAT, which <see cref="WhatFiles"/> answers for.
    /// </summary>
    public required SpecificationFilesView? HowFiles { get; init; }

    /// <summary>
    /// What accepting the pending ACCEPT gate will do to the specification workspace (what is promoted, what is archived, and whatever prevents it). Null when no ACCEPT
    /// gate is pending, when the task has no specification change, or when the workspace is unknown.
    /// </summary>
    public FinalizationView? Finalization { get; init; }

    /// <summary>
    /// Set while a finalization of the workspace was interrupted: its specification files are not authoritative, so no finalization preview or proposal review is shown
    /// from them, and recovery runs before any work proceeds. Null otherwise.
    /// </summary>
    public FinalizationRecoveryView? FinalizationRecovery { get; init; }

    /// <summary>
    /// What changed in the pending WHAT or HOW proposal, for the person who decides it: against current truth, or since the revision they last reviewed, with a new artifact
    /// as a concise outline. A decision surface over the exact files; an approval never binds it. Null when no such proposal is pending or its preserved copies cannot be read.
    /// </summary>
    public ProposalReview? Review { get; init; }

    /// <summary>
    /// The decisions of <see cref="HumanRequestView.AllowedActions"/> that the host knows would be refused as things are now, and why. It takes nothing away from what is
    /// legal at the workflow level: a client that shows only what can be done now combines the two. It is not exhaustive (so far it covers <c>answer</c> and <c>approve</c>), so an action
    /// it does not name can still be refused when it is made. Empty when nothing is known to stand in the way.
    /// </summary>
    public IReadOnlyList<UnavailableActionView> UnavailableActions { get; init; } = [];

    /// <summary>What the host could not read, one short line each (a missing metadata file, an unreadable record). Nothing was repaired or guessed.</summary>
    public required IReadOnlyList<string> Unavailable { get; init; }
}

/// <summary>What stands in the way of a decision that is legal at the workflow level.</summary>
public enum UnavailableActionReason
{
    /// <summary>An approved WHAT or HOW no longer matches the project files.</summary>
    ApprovedSpecificationsChanged,

    /// <summary>An approved WHAT or HOW cannot be compared with the project files, and no unfinished finalization that recovers by itself explains it.</summary>
    ApprovedSpecificationsUnavailable,

    /// <summary>A specification recovery of the project stopped and waits for a person.</summary>
    SpecificationRecoveryBlocked,

    /// <summary>The files an open, unapproved WHAT or HOW proposal offered no longer match the project files.</summary>
    OfferedSpecificationsChanged,

    /// <summary>The files an open, unapproved WHAT or HOW proposal offered cannot be compared with the project files.</summary>
    OfferedSpecificationsUnavailable,

    /// <summary>The preserved copy of what an open WHAT or HOW proposal offered is missing or damaged.</summary>
    OfferedSpecificationCopyUnavailable,
}

/// <summary>A decision that is legal at the workflow level and would be refused now.</summary>
public sealed record UnavailableActionView
{
    public required HumanAction Action { get; init; }

    public required UnavailableActionReason Reason { get; init; }

    /// <summary>The same in words, for a person.</summary>
    public required string Explanation { get; init; }
}

/// <summary>The files of one WHAT or HOW gate as the workspace holds them now.</summary>
public sealed record SpecificationFilesView
{
    /// <summary>The gate whose file set was compared.</summary>
    public required Guid GateId { get; init; }

    public required SpecificationCurrencyStatus Status { get; init; }

    /// <summary>The files that differ (path and how), or why they could not be read. Empty while they are current.</summary>
    public required IReadOnlyList<string> Differences { get; init; }
}

/// <summary>The project the run belongs to, as the host recorded it when the run was created. The workflow stream itself records no project identity.</summary>
public sealed record ProjectView
{
    public required string Workspace { get; init; }

    public required string ConfigPath { get; init; }

    public required string ConfigSha256 { get; init; }

    public required DateTimeOffset RunCreatedAt { get; init; }
}

public sealed record NativeInteractionView
{
    /// <summary>The kind of interaction (for example <c>permission</c>).</summary>
    public required string Kind { get; init; }

    public required string? Description { get; init; }

    /// <summary>The Herdr session (core) the agent runs in, when the runtime said where the person answers.</summary>
    public required string? HostSession { get; init; }

    /// <summary>The agent's terminal inside that session.</summary>
    public required string? Terminal { get; init; }

    public required DateTimeOffset ObservedAt { get; init; }
}

public sealed record NativeConversationView
{
    public required bool Recorded { get; init; }

    /// <summary>The workflow profile the conversation was started under; null when none is recorded.</summary>
    public required string? Profile { get; init; }

    /// <summary>The kind of runtime that issued it (for example <c>claude-code</c>); null when none is recorded.</summary>
    public required string? Runtime { get; init; }
}

public sealed record LastProcessView
{
    public required string Outcome { get; init; }

    public required int ExitCode { get; init; }

    public required string Reason { get; init; }

    public required DateTimeOffset EndedAt { get; init; }

    /// <summary>How the agent's conversation was obtained in that process, when it was a continuation.</summary>
    public required string? Continuation { get; init; }

    /// <summary>False when the recorded result contradicts the workflow state; the workflow state is what counts.</summary>
    public required bool AgreesWithWorkflow { get; init; }
}
