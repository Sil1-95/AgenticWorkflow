using System.Text.Json.Serialization;

namespace AgenticWorkflow.Persistence.Sqlite.Serialization;

// Payload shapes. These are the persistence contract, independent of the Core types. Ids are GUID
// strings, instants use Timestamps, enums use explicit stable names. `required` members must be present;
// optional ones are nullable. Unknown members are rejected when reading (see EventCodec).
// A changed shape is a new payload version (the number after a DTO's name).

internal sealed class SemanticRevisionDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("task_id")]
    public required string TaskId { get; init; }

    [JsonPropertyName("ordinal")]
    public required int Ordinal { get; init; }

    [JsonPropertyName("parent_id")]
    public string? ParentId { get; init; }

    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("explanation")]
    public required string Explanation { get; init; }

    [JsonPropertyName("created_at")]
    public required string CreatedAt { get; init; }
}

internal sealed class ImplementationRevisionDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("task_id")]
    public required string TaskId { get; init; }

    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }

    [JsonPropertyName("fingerprint")]
    public required string Fingerprint { get; init; }

    [JsonPropertyName("specification")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Specification { get; init; }

    [JsonPropertyName("parent_id")]
    public string? ParentId { get; init; }

    [JsonPropertyName("created_at")]
    public required string CreatedAt { get; init; }
}

internal sealed class RoleDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("required_capabilities")]
    public required IReadOnlyList<string> RequiredCapabilities { get; init; }
}

internal sealed class ProfileDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("capabilities")]
    public required IReadOnlyList<string> Capabilities { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }
}

internal sealed class RoleBindingDto
{
    [JsonPropertyName("role")]
    public required RoleDto Role { get; init; }

    [JsonPropertyName("profile")]
    public required ProfileDto Profile { get; init; }

    [JsonPropertyName("bound_at")]
    public required string BoundAt { get; init; }

    /// <summary>How the profile is launched.</summary>
    [JsonPropertyName("execution")]
    public required ExecutionConfigurationDto Execution { get; init; }
}

internal sealed class ExecutionConfigurationDto
{
    [JsonPropertyName("harness")]
    public required string Harness { get; init; }

    [JsonPropertyName("model")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; init; }

    [JsonPropertyName("reasoning")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reasoning { get; init; }

    [JsonPropertyName("fingerprint")]
    public required string Fingerprint { get; init; }
}

internal sealed class AuthorityEnvelopeDto
{
    [JsonPropertyName("allowed_without_human")]
    public required IReadOnlyList<string> AllowedWithoutHuman { get; init; }

    [JsonPropertyName("reserved_for_human")]
    public required IReadOnlyList<string> ReservedForHuman { get; init; }
}

internal sealed class PolicyTriggerDto
{
    [JsonPropertyName("description")]
    public required string Description { get; init; }

    [JsonPropertyName("action")]
    public string? Action { get; init; }

    [JsonPropertyName("reference")]
    public string? Reference { get; init; }
}

internal sealed class PolicyDecisionDto
{
    [JsonPropertyName("task_id")]
    public required string TaskId { get; init; }

    [JsonPropertyName("rule")]
    public required string Rule { get; init; }

    [JsonPropertyName("effect")]
    public required string Effect { get; init; }

    [JsonPropertyName("trigger")]
    public required PolicyTriggerDto Trigger { get; init; }

    [JsonPropertyName("explanation")]
    public required string Explanation { get; init; }

    [JsonPropertyName("decided_at")]
    public required string DecidedAt { get; init; }

    [JsonPropertyName("semantic_revision_id")]
    public string? SemanticRevisionId { get; init; }

    [JsonPropertyName("implementation_revision_id")]
    public string? ImplementationRevisionId { get; init; }
}

/// <summary><c>task_created</c>: the task, what the human required of it and its execution strategy. Every member is always written.</summary>
internal sealed class TaskCreatedV8
{
    [JsonPropertyName("intent")]
    public required string Intent { get; init; }

    [JsonPropertyName("completion_boundary")]
    public required string CompletionBoundary { get; init; }

    [JsonPropertyName("initial_semantic_revision")]
    public required SemanticRevisionDto InitialSemanticRevision { get; init; }

    [JsonPropertyName("acceptance")]
    public required string Acceptance { get; init; }

    [JsonPropertyName("what_required")]
    public required bool WhatRequired { get; init; }

    [JsonPropertyName("how_required")]
    public required bool HowRequired { get; init; }

    [JsonPropertyName("review_required")]
    public required bool ReviewRequired { get; init; }

    [JsonPropertyName("prove_required")]
    public required bool ProveRequired { get; init; }

    /// <summary>"adaptive", "primary_only" or "delegate_execution".</summary>
    [JsonPropertyName("execution_strategy")]
    public required string ExecutionStrategy { get; init; }
}

internal sealed class WorkflowStateChangedV1
{
    [JsonPropertyName("from")]
    public required string From { get; init; }

    [JsonPropertyName("to")]
    public required string To { get; init; }

    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
}

internal sealed class SemanticRevisionCreatedV1
{
    [JsonPropertyName("revision")]
    public required SemanticRevisionDto Revision { get; init; }
}

internal sealed class ImplementationRevisionRecordedV2
{
    [JsonPropertyName("revision")]
    public required ImplementationRevisionDto Revision { get; init; }
}

// ---- no_change_reported, payload version 2 ----------------------------------------------------------------------------

internal sealed class NoChangeDispositionDto
{
    /// <summary>"already_satisfied" or "no_project_change_required".</summary>
    [JsonPropertyName("category")]
    public required string Category { get; init; }

    [JsonPropertyName("rationale")]
    public required string Rationale { get; init; }

    [JsonPropertyName("evidence")]
    public required string Evidence { get; init; }

    [JsonPropertyName("turn")]
    public required int Turn { get; init; }

    [JsonPropertyName("primary_profile")]
    public required string PrimaryProfile { get; init; }

    [JsonPropertyName("primary_session")]
    public required string PrimarySession { get; init; }

    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }

    [JsonPropertyName("implementation_revision_id")]
    public required string ImplementationRevisionId { get; init; }
}

internal sealed class NoChangeReportedV2
{
    [JsonPropertyName("disposition")]
    public required NoChangeDispositionDto Disposition { get; init; }

    [JsonPropertyName("revision")]
    public required ImplementationRevisionDto Revision { get; init; }
}

internal sealed class RoleBoundV1
{
    [JsonPropertyName("binding")]
    public required RoleBindingDto Binding { get; init; }
}

internal sealed class RoleReboundV1
{
    [JsonPropertyName("binding")]
    public required RoleBindingDto Binding { get; init; }

    [JsonPropertyName("previous_profile")]
    public required string PreviousProfile { get; init; }

    [JsonPropertyName("origin")]
    public required string Origin { get; init; }
}

internal sealed class RoleMaterializedV1
{
    [JsonPropertyName("role")]
    public required string Role { get; init; }

    [JsonPropertyName("profile")]
    public required string Profile { get; init; }

    [JsonPropertyName("session")]
    public required string Session { get; init; }
}

internal sealed class AuthorityEnvelopeChangedV1
{
    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }

    [JsonPropertyName("envelope")]
    public required AuthorityEnvelopeDto Envelope { get; init; }

    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
}

internal sealed class PolicyDecisionRecordedV1
{
    [JsonPropertyName("decision")]
    public required PolicyDecisionDto Decision { get; init; }
}

// ---- verification_recorded, payload version 3 ------------------------------------------------------------------

internal sealed class AgentObservationDto
{
    [JsonPropertyName("runtime")]
    public required string Runtime { get; init; }

    [JsonPropertyName("tool_use_id")]
    public required string ToolUseId { get; init; }

    [JsonPropertyName("command_identity")]
    public required string CommandIdentity { get; init; }

    [JsonPropertyName("duration_ms")]
    public long? DurationMs { get; init; }

    [JsonPropertyName("state_fingerprint")]
    public required string StateFingerprint { get; init; }
}

internal sealed class VerificationCheckResultV3Dto
{
    [JsonPropertyName("check_id")]
    public required string CheckId { get; init; }

    [JsonPropertyName("outcome")]
    public required string Outcome { get; init; }

    [JsonPropertyName("summary")]
    public required string Summary { get; init; }

    [JsonPropertyName("exit_code")]
    public int? ExitCode { get; init; }

    /// <summary><c>controller_executed</c> or <c>agent_observed</c>; required so that provenance is never implicit.</summary>
    [JsonPropertyName("source")]
    public required string Source { get; init; }

    /// <summary>Present exactly when <see cref="Source"/> is <c>agent_observed</c>.</summary>
    [JsonPropertyName("observation")]
    public AgentObservationDto? Observation { get; init; }

    /// <summary>Why the check was reused or executed (a stable code with bounded detail); absent for checks that are not subject to reuse.</summary>
    [JsonPropertyName("evidence_reason")]
    public string? EvidenceReason { get; init; }
}

internal sealed class VerificationRunV3Dto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("task_id")]
    public required string TaskId { get; init; }

    [JsonPropertyName("implementation_revision_id")]
    public required string ImplementationRevisionId { get; init; }

    [JsonPropertyName("outcome")]
    public required string Outcome { get; init; }

    [JsonPropertyName("checks")]
    public required IReadOnlyList<VerificationCheckResultV3Dto> Checks { get; init; }

    [JsonPropertyName("timestamp")]
    public required string Timestamp { get; init; }
}

internal sealed class VerificationRecordedV3
{
    [JsonPropertyName("run")]
    public required VerificationRunV3Dto Run { get; init; }
}

// ---- gate_opened, payload version 2, or 3 for a HOW gate / gate_decided, payload version 1 ---------------------------------------------

internal sealed class GateDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("task_id")]
    public required string TaskId { get; init; }

    /// <summary>Stable name of the gate type (<c>accept</c>, <c>clarify</c>, <c>what</c> or <c>how</c>).</summary>
    [JsonPropertyName("type")]
    public required string Type { get; init; }

    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }

    /// <summary>Present for an <c>accept</c> gate; absent (null) for a <c>clarify</c> gate, which binds no implementation.</summary>
    [JsonPropertyName("implementation_revision_id")]
    public string? ImplementationRevisionId { get; init; }

    /// <summary>Present for an <c>accept</c> gate; absent (null) for a <c>clarify</c> gate.</summary>
    [JsonPropertyName("verification_run_id")]
    public string? VerificationRunId { get; init; }

    [JsonPropertyName("opened_at")]
    public required string OpenedAt { get; init; }

    /// <summary>Present exactly for a <c>clarify</c> gate.</summary>
    [JsonPropertyName("clarification")]
    public ClarificationDto? Clarification { get; init; }

    /// <summary>Present exactly for a <c>what</c> gate.</summary>
    [JsonPropertyName("what")]
    public WhatDto? What { get; init; }

    /// <summary>Present exactly for a <c>how</c> gate.</summary>
    [JsonPropertyName("how")]
    public HowDto? How { get; init; }
}

/// <summary>
/// The subject of a <c>how</c> gate: which design files were offered, by identity, the intent they were designed against and the decision surface. Never their
/// text.
/// </summary>
internal sealed class HowDto
{
    [JsonPropertyName("root")]
    public required string Root { get; init; }

    [JsonPropertyName("change")]
    public required string Change { get; init; }

    /// <summary>The set's identity as it was recorded; it must be the one the recorded basis and files compute to.</summary>
    [JsonPropertyName("identity")]
    public required string Identity { get; init; }

    /// <summary>The semantic revision whose intent the design answers.</summary>
    [JsonPropertyName("intent_revision_id")]
    public required string IntentRevisionId { get; init; }

    /// <summary>The approved WHAT the design was made against; written as null when no WHAT was in force.</summary>
    [JsonPropertyName("what_basis")]
    public required WhatBasisDto? WhatBasis { get; init; }

    /// <summary>Each with role <c>current_how</c> or <c>change_how</c>.</summary>
    [JsonPropertyName("artifacts")]
    public required List<ArtifactDto> Artifacts { get; init; }

    [JsonPropertyName("summary")]
    public string? Summary { get; init; }

    [JsonPropertyName("decisions")]
    public required List<SurfaceDecisionDto> Decisions { get; init; }

    [JsonPropertyName("turn")]
    public required int Turn { get; init; }
}

internal sealed class WhatBasisDto
{
    [JsonPropertyName("gate_id")]
    public required string GateId { get; init; }

    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }

    [JsonPropertyName("set_identity")]
    public required string SetIdentity { get; init; }
}

/// <summary>The subject of a <c>what</c> gate: which specification files were offered, by identity, and the decision surface. Never their text.</summary>
internal sealed class WhatDto
{
    [JsonPropertyName("root")]
    public required string Root { get; init; }

    [JsonPropertyName("change")]
    public required string Change { get; init; }

    /// <summary>The set's identity as it was recorded; it must be the one the recorded files compute to.</summary>
    [JsonPropertyName("identity")]
    public required string Identity { get; init; }

    /// <summary>Each with role <c>current_what</c>, <c>change_proposal</c>, <c>change_what</c> or <c>change_metadata</c>.</summary>
    [JsonPropertyName("artifacts")]
    public required List<ArtifactDto> Artifacts { get; init; }

    [JsonPropertyName("summary")]
    public string? Summary { get; init; }

    [JsonPropertyName("decisions")]
    public required List<SurfaceDecisionDto> Decisions { get; init; }

    [JsonPropertyName("turn")]
    public required int Turn { get; init; }
}

/// <summary>One file of a WHAT or HOW set by identity.</summary>
internal sealed class ArtifactDto
{
    [JsonPropertyName("path")]
    public required string Path { get; init; }

    [JsonPropertyName("role")]
    public required string Role { get; init; }

    [JsonPropertyName("bytes_digest")]
    public required string BytesDigest { get; init; }

    [JsonPropertyName("text_digest")]
    public required string TextDigest { get; init; }
}

internal sealed class SurfaceDecisionDto
{
    [JsonPropertyName("choice")]
    public required string Choice { get; init; }

    [JsonPropertyName("artifact")]
    public required string Artifact { get; init; }

    [JsonPropertyName("section")]
    public string? Section { get; init; }
}

internal sealed class ClarificationDto
{
    [JsonPropertyName("question")]
    public required string Question { get; init; }

    [JsonPropertyName("reason")]
    public required string Reason { get; init; }

    [JsonPropertyName("turn")]
    public required int Turn { get; init; }
}

/// <summary>The <c>gate_opened</c> payload of both its versions: only a HOW gate carries <c>how</c>, and only version 3 holds one.</summary>
internal sealed class GateOpenedPayload
{
    [JsonPropertyName("gate")]
    public required GateDto Gate { get; init; }
}

internal sealed class GateDecisionDto
{
    [JsonPropertyName("gate_id")]
    public required string GateId { get; init; }

    /// <summary>Stable name of the action: <c>accept</c>, <c>request_changes</c>, <c>cancel</c>, <c>answer</c> or <c>approve</c>.</summary>
    [JsonPropertyName("action")]
    public required string Action { get; init; }

    /// <summary>Present exactly for <c>request_changes</c>; bounded by Core.</summary>
    [JsonPropertyName("feedback")]
    public string? Feedback { get; init; }

    /// <summary>Present exactly for <c>answer</c>; bounded by Core.</summary>
    [JsonPropertyName("answer")]
    public string? Answer { get; init; }

    [JsonPropertyName("decided_at")]
    public required string DecidedAt { get; init; }
}

internal sealed class GateDecidedV1
{
    [JsonPropertyName("decision")]
    public required GateDecisionDto Decision { get; init; }
}

// ---- reclassification_recorded, payload version 2 -------------------------------------------------------------------

internal sealed class ReclassificationDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("stage")]
    public required string Stage { get; init; }

    [JsonPropertyName("evidence")]
    public required string Evidence { get; init; }

    [JsonPropertyName("reason")]
    public required string Reason { get; init; }

    [JsonPropertyName("turn")]
    public required int Turn { get; init; }

    [JsonPropertyName("session")]
    public string? Session { get; init; }

    [JsonPropertyName("prior_semantic_revision_id")]
    public required string PriorSemanticRevisionId { get; init; }

    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }

    [JsonPropertyName("workspace")]
    public required string Workspace { get; init; }

    [JsonPropertyName("specification")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Specification { get; init; }

    [JsonPropertyName("provisional_work")]
    public required bool ProvisionalWork { get; init; }

    [JsonPropertyName("invalidated_gates")]
    public required List<string> InvalidatedGates { get; init; }

    /// <summary><c>agent</c> (reported by the working agent) or <c>controller</c> (the approved WHAT no longer matched the project files).</summary>
    [JsonPropertyName("origin")]
    public required string Origin { get; init; }
}

internal sealed class ReclassificationRecordedV2
{
    [JsonPropertyName("reclassification")]
    public required ReclassificationDto Reclassification { get; init; }

    [JsonPropertyName("revision")]
    public required SemanticRevisionDto Revision { get; init; }
}

// ---- review_requested / review_recorded, payload version 1 ------------------------------------------------------------

internal sealed class ReviewRequestDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("reason")]
    public required string Reason { get; init; }

    [JsonPropertyName("turn")]
    public required int Turn { get; init; }

    [JsonPropertyName("session")]
    public string? Session { get; init; }

    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }
}

internal sealed class ReviewRequestedV1
{
    [JsonPropertyName("request")]
    public required ReviewRequestDto Request { get; init; }
}

// ---- execution_delegated, payload version 1 ---------------------------------------------------------------------------

internal sealed class ExecutionDelegationDto
{
    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }

    [JsonPropertyName("primary_profile")]
    public required string PrimaryProfile { get; init; }

    [JsonPropertyName("worker_profile")]
    public required string WorkerProfile { get; init; }

    /// <summary>"adaptive" or "user_forced".</summary>
    [JsonPropertyName("origin")]
    public required string Origin { get; init; }

    [JsonPropertyName("reason_category")]
    public required string ReasonCategory { get; init; }

    [JsonPropertyName("rationale")]
    public required string Rationale { get; init; }

    [JsonPropertyName("brief")]
    public required string Brief { get; init; }

    [JsonPropertyName("turn")]
    public required int Turn { get; init; }

    [JsonPropertyName("primary_session")]
    public string? PrimarySession { get; init; }
}

internal sealed class ExecutionDelegatedV1
{
    [JsonPropertyName("delegation")]
    public required ExecutionDelegationDto Delegation { get; init; }
}

// ---- execution_returned, payload version 1 ----------------------------------------------------------------------------

internal sealed class ExecutionHandbackDto
{
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }

    [JsonPropertyName("turn")]
    public required int Turn { get; init; }

    [JsonPropertyName("worker_session")]
    public string? WorkerSession { get; init; }
}

internal sealed class ExecutionReturnedV1
{
    [JsonPropertyName("handback")]
    public required ExecutionHandbackDto Handback { get; init; }
}

internal sealed class ReviewFindingDto
{
    [JsonPropertyName("title")]
    public required string Title { get; init; }

    [JsonPropertyName("evidence")]
    public required string Evidence { get; init; }

    [JsonPropertyName("impact")]
    public required string Impact { get; init; }

    [JsonPropertyName("recommendation")]
    public required string Recommendation { get; init; }

    [JsonPropertyName("location")]
    public string? Location { get; init; }
}

internal sealed class ReviewDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("round")]
    public required int Round { get; init; }

    /// <summary>"pass" or "changes_required".</summary>
    [JsonPropertyName("verdict")]
    public required string Verdict { get; init; }

    [JsonPropertyName("summary")]
    public required string Summary { get; init; }

    [JsonPropertyName("findings")]
    public required List<ReviewFindingDto> Findings { get; init; }

    [JsonPropertyName("notes")]
    public string? Notes { get; init; }

    [JsonPropertyName("report_hash")]
    public required string ReportHash { get; init; }

    [JsonPropertyName("reviewer_profile")]
    public required string ReviewerProfile { get; init; }

    [JsonPropertyName("reviewer_session")]
    public required string ReviewerSession { get; init; }

    [JsonPropertyName("working_agent_session")]
    public required string WorkingAgentSession { get; init; }

    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }

    [JsonPropertyName("implementation_revision_id")]
    public required string ImplementationRevisionId { get; init; }

    [JsonPropertyName("verification_run_id")]
    public required string VerificationRunId { get; init; }

    [JsonPropertyName("recorded_at")]
    public required string RecordedAt { get; init; }

    [JsonPropertyName("reviewer_milliseconds")]
    public required long ReviewerMilliseconds { get; init; }

    [JsonPropertyName("reviewer_command_count")]
    public required int ReviewerCommandCount { get; init; }

    [JsonPropertyName("reviewer_commands")]
    public required List<string> ReviewerCommands { get; init; }

    [JsonPropertyName("configured_check_rerun")]
    public required bool ConfiguredCheckRerun { get; init; }
}

internal sealed class ReviewRecordedV1
{
    [JsonPropertyName("review")]
    public required ReviewDto Review { get; init; }
}

// ---- proof_contract_recorded (payload version 1) / proof_recorded (payload version 2) ----------------------------------

internal sealed class ProofEvidenceRequirementDto
{
    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("subject")]
    public string? Subject { get; init; }
}

internal sealed class ProofClaimDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("statement")]
    public required string Statement { get; init; }

    [JsonPropertyName("evidence")]
    public required List<ProofEvidenceRequirementDto> Evidence { get; init; }

    [JsonPropertyName("acceptance_criterion")]
    public required string AcceptanceCriterion { get; init; }
}

internal sealed class ProofContractDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }

    [JsonPropertyName("turn")]
    public required int Turn { get; init; }

    [JsonPropertyName("session")]
    public string? Session { get; init; }

    [JsonPropertyName("rationale")]
    public required string Rationale { get; init; }

    [JsonPropertyName("claims")]
    public required List<ProofClaimDto> Claims { get; init; }

    [JsonPropertyName("content_hash")]
    public required string ContentHash { get; init; }
}

internal sealed class ProofContractRecordedV1
{
    [JsonPropertyName("contract")]
    public required ProofContractDto Contract { get; init; }
}

internal sealed class ProofClaimResultDto
{
    [JsonPropertyName("claim_id")]
    public required string ClaimId { get; init; }

    /// <summary>"pass", "fail" or "inconclusive".</summary>
    [JsonPropertyName("verdict")]
    public required string Verdict { get; init; }

    [JsonPropertyName("evidence")]
    public required List<string> Evidence { get; init; }

    [JsonPropertyName("summary")]
    public required string Summary { get; init; }
}

internal sealed class ProofDto
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("round")]
    public required int Round { get; init; }

    [JsonPropertyName("contract_id")]
    public required string ContractId { get; init; }

    [JsonPropertyName("contract_hash")]
    public required string ContractHash { get; init; }

    [JsonPropertyName("summary")]
    public required string Summary { get; init; }

    [JsonPropertyName("claims")]
    public required List<ProofClaimResultDto> Claims { get; init; }

    [JsonPropertyName("report_hash")]
    public required string ReportHash { get; init; }

    [JsonPropertyName("prover_profile")]
    public required string ProverProfile { get; init; }

    [JsonPropertyName("prover_session")]
    public required string ProverSession { get; init; }

    [JsonPropertyName("working_agent_session")]
    public required string WorkingAgentSession { get; init; }

    [JsonPropertyName("semantic_revision_id")]
    public required string SemanticRevisionId { get; init; }

    [JsonPropertyName("implementation_revision_id")]
    public required string ImplementationRevisionId { get; init; }

    [JsonPropertyName("verification_run_id")]
    public required string VerificationRunId { get; init; }

    [JsonPropertyName("review_id")]
    public string? ReviewId { get; init; }

    [JsonPropertyName("recorded_at")]
    public required string RecordedAt { get; init; }

    [JsonPropertyName("prover_milliseconds")]
    public required long ProverMilliseconds { get; init; }

    [JsonPropertyName("prover_command_count")]
    public required int ProverCommandCount { get; init; }

    [JsonPropertyName("prover_commands")]
    public required List<string> ProverCommands { get; init; }

    [JsonPropertyName("configured_check_rerun")]
    public required bool ConfiguredCheckRerun { get; init; }

    [JsonPropertyName("duplicated_verification_milliseconds")]
    public required long DuplicatedVerificationMilliseconds { get; init; }

    [JsonPropertyName("observations")]
    public required List<ProofObservationDto> Observations { get; init; }
}

internal sealed class ProofObservationDto
{
    /// <summary>"command" or "file".</summary>
    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("implementation_revision_id")]
    public required string ImplementationRevisionId { get; init; }

    [JsonPropertyName("observed_at")]
    public required string ObservedAt { get; init; }

    [JsonPropertyName("subject")]
    public required string Subject { get; init; }

    [JsonPropertyName("content")]
    public required string Content { get; init; }

    [JsonPropertyName("sha256")]
    public required string Digest { get; init; }

    [JsonPropertyName("length")]
    public required long Length { get; init; }

    [JsonPropertyName("reported_failure")]
    public required bool ReportedFailure { get; init; }

    [JsonPropertyName("duration_milliseconds")]
    public long? DurationMilliseconds { get; init; }
}

internal sealed class ProofRecordedV2
{
    [JsonPropertyName("proof")]
    public required ProofDto Proof { get; init; }
}
