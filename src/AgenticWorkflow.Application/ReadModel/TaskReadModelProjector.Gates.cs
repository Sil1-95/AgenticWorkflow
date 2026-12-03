using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Application.ReadModel;

public static partial class TaskReadModelProjector
{
    private static GateView Gate(WorkflowTask task, Gate gate)
    {
        var decision = task.DecisionFor(gate.Id);
        var invalidation = task.InvalidationOf(gate);

        return new GateView
        {
            Id = gate.Id.Value,
            Type = gate.Type,
            Status = task.StatusOf(gate),
            OpenedAt = gate.OpenedAt,
            Binding = new GateBindingView
            {
                SemanticRevisionId = gate.SemanticRevisionId.Value,
                SemanticOrdinal = Ordinal(task, gate.SemanticRevisionId),
                ImplementationRevisionId = gate.ImplementationRevisionId?.Value,
                VerificationRunId = gate.VerificationRunId?.Value,
            },
            IsCurrent = task.IsCurrent(gate),
            StaleReasons = StaleReasons(task, gate),
            Invalidation = invalidation is null
                ? null
                : new GateInvalidationView
                {
                    Cause = invalidation.Cause,
                    Reason = invalidation.Reason,
                    ReclassificationId = invalidation.Reclassification?.Value,
                    SupersededByGateId = invalidation.SupersededBy?.Value,
                },
            Clarification = gate.Clarification is { } asked
                ? new ClarificationView { Question = asked.Question, Reason = asked.Reason, Turn = asked.Turn }
                : null,
            What = gate.What is { } what ? What(what) : null,
            How = gate.How is { } how ? How(task, how) : null,
            Decision = decision is null
                ? null
                : new GateDecisionView { Action = decision.Action, DecidedAt = decision.DecidedAt, Feedback = decision.Feedback, Answer = decision.Answer },
        };
    }

    private static WhatProposalView What(WhatProposal what) => new()
    {
        Root = what.Artifacts.Change.Root,
        Change = what.Artifacts.Change.Change,
        Identity = what.Artifacts.Identity.Value,
        Artifacts = [.. what.Artifacts.Artifacts.Select(a => new WhatArtifactView { Path = a.Path, Role = a.Role, TextDigest = a.TextDigest, BytesDigest = a.BytesDigest })],
        Summary = what.Surface.Summary,
        Decisions = Decisions(what.Surface),
        ContentHash = what.ContentHash,
        Turn = what.Turn,
    };

    private static HowProposalView How(WorkflowTask task, HowProposal how) => new()
    {
        Root = how.Artifacts.Change.Root,
        Change = how.Artifacts.Change.Change,
        Identity = how.Artifacts.Identity.Value,
        IntentSemanticRevisionId = how.Artifacts.Basis.Intent.Value,
        IntentSemanticOrdinal = Ordinal(task, how.Artifacts.Basis.Intent),
        WhatBasis = how.Artifacts.Basis.What is { } basis
            ? new WhatBasisView { GateId = basis.Gate.Value, SemanticRevisionId = basis.Revision.Value, Identity = basis.Set.Value }
            : null,
        Artifacts = [.. how.Artifacts.Artifacts.Select(a => new HowArtifactView { Path = a.Path, Role = a.Role, TextDigest = a.TextDigest, BytesDigest = a.BytesDigest })],
        Summary = how.Surface.Summary,
        Decisions = Decisions(how.Surface),
        ContentHash = how.ContentHash,
        Turn = how.Turn,
    };

    private static IReadOnlyList<SurfaceDecisionView> Decisions(DecisionSurface surface)
        => [.. surface.Decisions.Select(d => new SurfaceDecisionView { Choice = d.Choice, Artifact = d.Artifact, Section = d.Section })];

    /// <summary>
    /// Each reason a gate no longer describes the task, one per clause of <c>WorkflowTask.IsCurrent</c>. <see cref="GateView.IsCurrent"/> is that predicate itself; the list only
    /// explains it, and the two are tested to agree.
    /// </summary>
    private static IReadOnlyList<GateStaleReason> StaleReasons(WorkflowTask task, Gate gate)
    {
        var reasons = new List<GateStaleReason>();

        // An approved WHAT/HOW is bound to the revision it was proposed under and its own approval advances the revision: it is superseded only by a later amendment or a newer proposal.
        var superseded = gate.Type is GateType.What or GateType.How && task.DecisionFor(gate.Id) is { Action: GateAction.Approve }
            ? task.IsApprovalSuperseded(gate)
            : gate.SemanticRevisionId != task.CurrentSemanticRevisionId;

        if (superseded)
            reasons.Add(GateStaleReason.SemanticRevisionSuperseded);

        if (task.InvalidationOf(gate) is not null)
            reasons.Add(GateStaleReason.Invalidated);

        if (gate.Type == GateType.Accept)
        {
            if (gate.ImplementationRevisionId != task.CurrentImplementationRevisionId)
                reasons.Add(GateStaleReason.ImplementationSuperseded);

            if (task.CurrentVerification is not { } verification || !verification.AllowsJudgement(task.EffectiveAcceptance) || verification.Id != gate.VerificationRunId)
                reasons.Add(GateStaleReason.VerificationNotCurrent);

            if (!task.IsReviewSatisfied)
                reasons.Add(GateStaleReason.ReviewNotSatisfied);

            if (!task.IsProveSatisfied)
                reasons.Add(GateStaleReason.ProofNotSatisfied);
        }

        return reasons;
    }

    /// <summary>
    /// What a person is asked for now, with the decisions that are legal at the workflow level: a current gate offers its own decisions and the abort, a stale one only the
    /// abort. A task that waits in the agent's own interface (AWAITING_HUMAN with no gate) owns no decision of the workflow; it can only be aborted.
    /// </summary>
    private static HumanRequestView? PendingRequest(WorkflowTask task)
    {
        if (task.PendingGate is { } gate)
        {
            var current = task.IsCurrent(gate);

            IReadOnlyList<HumanAction> actions = gate.Type switch
            {
                GateType.Clarify => current ? [HumanAction.Answer, HumanAction.Abort] : [HumanAction.Abort],
                GateType.Accept => current ? [HumanAction.Accept, HumanAction.RequestChanges, HumanAction.Abort] : [HumanAction.RequestChanges, HumanAction.Abort],
                _ => current ? [HumanAction.Approve, HumanAction.RequestChanges, HumanAction.Abort] : [HumanAction.Abort],
            };

            return new HumanRequestView
            {
                Kind = gate.Type switch
                {
                    GateType.Clarify => HumanRequestKind.ClarifyAnswer,
                    GateType.What => HumanRequestKind.WhatApproval,
                    GateType.How => HumanRequestKind.HowApproval,
                    _ => HumanRequestKind.AcceptDecision,
                },
                GateId = gate.Id.Value,
                GateType = gate.Type,
                IsCurrent = current,
                AllowedActions = actions,
            };
        }

        return task.WorkflowState == WorkflowState.AwaitingHuman
            ? new HumanRequestView { Kind = HumanRequestKind.NativeAgentInteraction, GateId = null, GateType = null, IsCurrent = null, AllowedActions = [HumanAction.Abort] }
            : null;
    }

    private static CompletionView Completion(WorkflowTask task)
    {
        var gate = task.PendingGate is { Type: GateType.Accept } pending ? pending : null;

        var accept = task.EffectiveAcceptance == AcceptanceRequirement.NotRequired
            ? AcceptState.NotApplicable
            : task.WorkflowState == WorkflowState.Completed || task.AcceptedPendingCompletion is not null
                ? AcceptState.Accepted
                : task.IsTerminal
                    ? AcceptState.NotAccepted
                    : gate is null ? AcceptState.NotReady : task.IsCurrent(gate) ? AcceptState.AwaitingDecision : AcceptState.AwaitingDecisionStale;

        var eligibility = task.IsTerminal || task.AcceptedPendingCompletion is not null ? null : DirectPathCompletion.Evaluate(task);

        return new CompletionView
        {
            Accept = accept,
            AcceptGateId = gate?.Id.Value,
            IsEligible = eligibility?.IsEligible,
            BlockingReasons = eligibility is null ? [] : [.. eligibility.Reasons],
        };
    }

    private static BlockView? Block(WorkflowTask task)
    {
        if (task.WorkflowState != WorkflowState.Blocked)
            return null;

        var kind = ProofInconclusiveBlock.AwaitsEvidence(task) ? BlockKind.ProofInconclusive
            : ProofInconclusiveBlock.IsBlockedBy(task) ? BlockKind.ProofInconclusivePending
            : RecoverableContinuation.Find(task) is not null ? BlockKind.RecoverableContinuation
            : RuntimeFailureBlock.IsBlockedBy(task) ? BlockKind.RuntimeFailure
            : UnresolvedVerificationBlock.IsBlockedBy(task) ? BlockKind.UnresolvedVerification
            : WhatStageBlock.IsBlockedBy(task) ? BlockKind.WhatStageViolated
            : HowStageBlock.IsBlockedBy(task) ? BlockKind.HowStageViolated
            : ExecutionStrategyBlock.IsBlockedBy(task) ? BlockKind.ExecutionStrategyViolated
            : SpecificationBlock.IsBlockedBy(task) ? BlockKind.SpecificationViolated
            : ReviewerWorkspaceBlock.IsBlockedBy(task) ? BlockKind.ReviewerModifiedWorkspace
            : ReviewUnresolvedBlock.IsBlockedBy(task) ? BlockKind.ReviewUnresolved
            : ProverWorkspaceBlock.IsBlockedBy(task) ? BlockKind.ProverModifiedWorkspace
            : ProofUnresolvedBlock.IsBlockedBy(task) ? BlockKind.ProofUnresolved
            : NativeInteractionBlock.IsBlockedBy(task) ? BlockKind.NativeInteractionUnavailable
            : UnchangedWorkspaceBlock.IsBlockedBy(task) ? BlockKind.NoProjectChangeObserved
            : BlockKind.Other;

        return new BlockView { Kind = kind, Reason = task.StateReason };
    }

    private static RecoveryView? Recovery(WorkflowTask task)
    {
        if (task.WorkflowState != WorkflowState.Blocked)
            return null;

        var pending = RecoverableContinuation.Find(task);

        return new RecoveryView
        {
            Actions = pending is null ? [RecoveryAction.Abort] : [RecoveryAction.Continue, RecoveryAction.Abort],
            PendingWork = pending is null
                ? null
                : new PendingWorkView
                {
                    Kind = pending.Kind.ToString(),
                    SemanticOrdinal = pending.Revision.Ordinal,
                    DecisionGateId = pending.Decision?.GateId.Value,
                    ReclassificationId = pending.Reclassification?.Id.Value,
                    ReviewId = pending.Review?.Id.Value,
                    ProofId = pending.Proof?.Id.Value,
                },
        };
    }
}
