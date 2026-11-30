using System.Collections.Immutable;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Reviews;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Direct;

/// <summary>Who a packet is for, and what the controller allows and offers that conversation.</summary>
/// <param name="Profile">The profile the role is bound to.</param>
/// <param name="Authority">The write authority its turn is enforced by.</param>
/// <param name="MaySignal">True when the runtime lets this conversation raise workflow signals.</param>
/// <param name="MustDelegate">True for a Primary whose task requires delegated execution.</param>
/// <param name="JudgedPaths">For a judge, the paths that differ from the state the current stretch of work began with, which stay so while it judges; otherwise null.</param>
internal sealed record ContextReader(
    AgentSessionPurpose Role,
    ProfileId Profile,
    WriteAuthority Authority,
    bool MaySignal = false,
    bool MustDelegate = false,
    IReadOnlyList<string>? JudgedPaths = null);

/// <summary>What of a task's contract, judgments and delegations a role works from; what is null is not part of it.</summary>
/// <param name="Review">For a role that works, the review whose findings are open; for a judge, the review it is given.</param>
/// <param name="Proof">The same for the proof.</param>
/// <param name="Delegation">The delegation in force.</param>
/// <param name="HandedBack">The delegation of the current semantics that was handed back and that the work now answers.</param>
internal sealed record WorkSelection(ProofContract? ProofContract, Review? Review, Proof? Proof, ExecutionDelegation? Delegation, ExecutionDelegation? HandedBack);

/// <summary>
/// The one place that decides what each role is told of a task. Every role is a projection of the same state: <see cref="WorkflowTask"/>, the specification
/// layout of the run and the workspace paths observed to have changed. No transcript, reasoning narrative or earlier message is read, because none is state, and
/// nothing a conversation was or was not sent before is assumed.
/// </summary>
internal static class ContextProjection
{
    /// <summary>
    /// What <paramref name="reader"/> is given to take up the task without relying on anything said before: what a new conversation, an independent judge and a
    /// conversation that may not have received an earlier message are given. What changed the task since it was given is not repeated; it is read from the durable
    /// task context.
    /// </summary>
    /// <param name="changedPaths">The workspace paths that differ from the state the current stretch of work began with.</param>
    public static ContextPacket Complete(WorkflowTask task, DirectTaskDefinition definition, ContextReader reader, IReadOnlyList<string> changedPaths)
    {
        ArgumentNullException.ThrowIfNull(changedPaths);

        var current = Current(task, definition, reader);
        var selected = Select(task, reader.Role);

        return current with
        {
            Intent = task.Intent,
            Work = WorkOf(task, changedPaths),
            ProofContract = selected.ProofContract,
            Review = selected.Review,
            Proof = selected.Proof,
            EarlierHandback = reader.Role == AgentSessionPurpose.Worker ? selected.HandedBack?.Handback : null,
        };
    }

    /// <summary>
    /// What <paramref name="role"/> works from, which a message that takes up the task carries and the durable work context holds; without a role, what stands for
    /// whoever reads the task. A reviewer is given no contract and neither judge is given a delegation: what a judge concludes rests on neither.
    /// </summary>
    public static WorkSelection Select(WorkflowTask task, AgentSessionPurpose? role)
    {
        ArgumentNullException.ThrowIfNull(task);

        return role switch
        {
            AgentSessionPurpose.Review => new WorkSelection(null, task.LatestReview, OpenProof(task), null, null),
            AgentSessionPurpose.Prove => new WorkSelection(task.CurrentProofContract, PassingReview(task), task.LatestProof, null, null),
            null => new WorkSelection(task.CurrentProofContract, task.LatestReview, task.LatestProof, task.ActiveDelegation, HandedBack(task)),
            _ => new WorkSelection(task.CurrentProofContract, OpenReview(task), OpenProof(task), task.ActiveDelegation, HandedBack(task)),
        };
    }

    /// <summary>
    /// Where the task stands, what is in force and what the reader is there to do: the orientation that accompanies every message beside what is new.
    /// </summary>
    public static ContextPacket Current(WorkflowTask task, DirectTaskDefinition definition, ContextReader reader)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(reader);

        var identity = new ContextIdentity(
            task.Id,
            reader.Role,
            reader.Profile,
            task.ExecutionStrategy,
            task.CurrentSemanticRevision,
            definition.SpecificationFor(task)?.Change);

        var delegation = reader.Role == AgentSessionPurpose.Worker ? task.ActiveDelegation : null;

        return new ContextPacket(identity, new ContextAssignment(Assigned(task, reader), reader.Authority, reader.MaySignal, delegation))
        {
            What = TaskContextProjector.ApprovedWhat(task),
            How = TaskContextProjector.ApprovedHow(task),
            HasProvisionalWork = task.HasProvisionalWork,
        };
    }

    private static AssignmentKind Assigned(WorkflowTask task, ContextReader reader)
    {
        var findings = OpenReview(task) is not null || OpenProof(task) is not null;

        return reader.Role switch
        {
            AgentSessionPurpose.Review => AssignmentKind.Review,
            AgentSessionPurpose.Prove => AssignmentKind.Prove,
            AgentSessionPurpose.Worker => findings ? AssignmentKind.AddressFindings : AssignmentKind.ExecuteDelegation,
            _ when !task.WhatSatisfied => AssignmentKind.AuthorWhat,
            _ when !task.HowSatisfied => AssignmentKind.AuthorHow,
            _ when task.IsProofContractMissing => AssignmentKind.WriteProofContract,
            _ when reader.MustDelegate => AssignmentKind.Delegate,
            _ => findings ? AssignmentKind.AddressFindings : AssignmentKind.Implement,
        };
    }

    private static WorkState WorkOf(WorkflowTask task, IReadOnlyList<string> changedPaths)
    {
        var implementation = task.CurrentImplementationRevision;

        return new WorkState(
            changedPaths.ToImmutableArray(),
            implementation,
            implementation is null ? null : task.SemanticRevisions.First(r => r.Id == implementation.SemanticRevisionId).Ordinal,
            task.IsImplementationCurrent ? task.CurrentVerification : null,
            task.CurrentNoChange);
    }

    /// <summary>The review that still requires changes of the current semantics: the latest one, until a later review replaces it.</summary>
    public static Review? OpenReview(WorkflowTask task)
        => task.LatestReview is { Verdict: ReviewVerdict.ChangesRequired } review && review.SemanticRevisionId == task.CurrentSemanticRevisionId ? review : null;

    /// <summary>The proof of the current semantics that did not pass: the latest one, until a later proof replaces it.</summary>
    public static Proof? OpenProof(WorkflowTask task)
        => task.LatestProof is { Verdict: not ProofVerdict.Pass } proof && proof.SemanticRevisionId == task.CurrentSemanticRevisionId ? proof : null;

    /// <summary>The passing review of exactly what is to be proved, where one is required.</summary>
    private static Review? PassingReview(WorkflowTask task)
        => task.IsReviewRequired && task.CurrentReview is { Verdict: ReviewVerdict.Pass } pass ? pass : null;

    /// <summary>The handback the work now answers: that of the latest delegation, or of the one before the delegation in force, while the semantics are the same.</summary>
    private static ExecutionDelegation? HandedBack(WorkflowTask task)
    {
        var handedBack = task.Delegations switch
        {
            [.., { Handback: not null } latest] => latest,
            [.., { Handback: not null } earlier, _] => earlier,
            _ => null,
        };

        return handedBack?.SemanticRevisionId == task.CurrentSemanticRevisionId ? handedBack : null;
    }
}
