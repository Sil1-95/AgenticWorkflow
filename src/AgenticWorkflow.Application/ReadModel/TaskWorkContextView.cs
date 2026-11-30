using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Application.ReadModel;

/// <summary>
/// The current work of one task: what it is held to, the implementation and the evidence about it, what is open, and who holds it. A person and an agent read it
/// for whatever no conversation can be relied on to hold about the work, beside the task's meaning (<see cref="TaskContextView"/>).
/// <para>
/// It is projected from the task's history and the settings the run works from, and is no second record: nothing in it is summarized or kept as authority. What a
/// session is given is the part of it that its role works from. Nothing that describes an earlier state is called current. Specification files and project files
/// stay in the project.
/// </para>
/// </summary>
public sealed record TaskWorkContextView
{
    public required WorkRulesView Rules { get; init; }

    public required ExecutionStrategy ExecutionStrategy { get; init; }

    /// <summary>True when every approval and contract that must precede implementation exists.</summary>
    public required bool ImplementationPermitted { get; init; }

    public required bool ReviewRequired { get; init; }

    public required bool ProveRequired { get; init; }

    /// <summary>True when formal PROVE is required and no Proof Contract exists for the current semantics.</summary>
    public required bool ProofContractMissing { get; init; }

    /// <summary>Who the work is with and what that role may change; null when the task has ended, and in a session's view, which says what the session itself is.</summary>
    public required WorkHolderView? Holder { get; init; }

    /// <summary>The latest recorded implementation revision; <see cref="ImplementationRevisionView.TargetsCurrentSemantics"/> says whether it is current.</summary>
    public required ImplementationRevisionView? Implementation { get; init; }

    /// <summary>The verification of the latest implementation, only while that implementation is current.</summary>
    public required VerificationRunView? Verification { get; init; }

    /// <summary>The Proof Contract in force; null when none is, or when it is not part of what this role works from.</summary>
    public required ProofContractView? ProofContract { get; init; }

    /// <summary>The review this view is about; <see cref="ReviewRoundView.IsCurrent"/> says whether it describes the current state.</summary>
    public required ReviewRoundView? Review { get; init; }

    /// <summary>True when <see cref="Review"/> requires changes of the current semantics and no later review has replaced it.</summary>
    public required bool ReviewFindingsOpen { get; init; }

    /// <summary>The proof this view is about; <see cref="ProofRoundView.IsCurrent"/> says whether it describes the current state.</summary>
    public required ProofRoundView? Proof { get; init; }

    /// <summary>True when <see cref="Proof"/> did not pass for the current semantics and no later proof has replaced it.</summary>
    public required bool ProofFindingsOpen { get; init; }

    /// <summary>The delegation in force, or null.</summary>
    public required DelegationView? Delegation { get; init; }

    /// <summary>The delegation of the current semantics that was handed back and that the work now answers, or null.</summary>
    public required DelegationView? HandedBack { get; init; }
}

/// <summary>What every part of the work is held to, as the run's recorded settings and the task's authority state it.</summary>
public sealed record WorkRulesView
{
    public required string Workspace { get; init; }

    /// <summary>The only paths the work may change; empty when it is not narrowed.</summary>
    public required IReadOnlyList<string> AllowedPaths { get; init; }

    public required IReadOnlyList<string> ProtectedPaths { get; init; }

    /// <summary>What no agent of a task may do, whatever its role.</summary>
    public required string Prohibitions { get; init; }

    public required IReadOnlyList<string> ReservedForHuman { get; init; }

    /// <summary>The change directory of the task's specification files, while the task has a layout in force.</summary>
    public required string? SpecificationChange { get; init; }

    /// <summary>The checks the controller verifies the work with; empty when the project defines none.</summary>
    public required IReadOnlyList<WorkCheckView> Checks { get; init; }

    /// <summary>The operating notes of the run's toolchain, or null.</summary>
    public required string? OperatingNotes { get; init; }
}

public sealed record WorkCheckView(string Id, string Description);

public enum WriteAuthorityKind
{
    /// <summary>No change at all.</summary>
    None,

    /// <summary>Only the specification files of the task's active change that are not approved.</summary>
    Specification,

    /// <summary>The project files the work needs, within its rules.</summary>
    Implementation,
}

/// <summary>What a role may change, as the controller enforces it.</summary>
/// <param name="MayChange">The same, in words.</param>
public sealed record WriteAuthorityView(WriteAuthorityKind Kind, string MayChange);

/// <summary>Who the work is with.</summary>
public sealed record WorkHolderView(AgentSessionPurpose Role, string Profile, WriteAuthorityView Authority);

/// <summary>
/// What one agent session is, projected from the same state for that session alone: its role, what it is there to do, what it may change and how it does it. It is
/// never kept and grants nothing: the controller enforces the write authority it states.
/// </summary>
public sealed record AgentSessionContextView
{
    public required AgentSessionPurpose Role { get; init; }

    public required string Profile { get; init; }

    public required string Assignment { get; init; }

    public required WriteAuthorityView Authority { get; init; }

    /// <summary>What to do when the assignment cannot be carried out as it stands; null for a judge.</summary>
    public required string? IfBlocked { get; init; }

    /// <summary>True when the session can raise workflow signals through its tools.</summary>
    public required bool MaySignal { get; init; }

    /// <summary>What the role is and how it carries out the assignment, as every message of it that takes up the task says.</summary>
    public required string Guidance { get; init; }

    /// <summary>For a judge, the paths that differ from the state the current stretch of work began with; null for a role that changes the workspace itself.</summary>
    public required IReadOnlyList<string>? ChangedPaths { get; init; }
}
