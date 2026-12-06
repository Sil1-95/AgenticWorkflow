using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Direct;

/// <summary>
/// Projects the durable work context from the task's state and the settings its run works from: the same state, selection and wording a message to an agent is
/// composed from (<see cref="ContextProjection"/>), so nothing a message carries about the work is held by the message alone.
/// </summary>
internal static class WorkContextProjection
{
    /// <summary>The work as it stands, for whoever reads the task, or the part of it <paramref name="role"/> works from.</summary>
    public static TaskWorkContextView Work(WorkflowTask task, DirectTaskDefinition definition, AgentSessionPurpose? role = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(definition);

        var selected = ContextProjection.Select(task, role);

        return new TaskWorkContextView
        {
            Rules = Rules(task, definition),
            ExecutionStrategy = task.ExecutionStrategy,
            ImplementationPermitted = task.ImplementationPermitted,
            ReviewRequired = task.IsReviewRequired,
            ProveRequired = task.IsProveRequired,
            ProofContractMissing = task.IsProofContractMissing,
            Holder = role is null && !task.IsTerminal ? Holder(task, definition) : null,
            Implementation = Implementation(task),
            Verification = task.IsImplementationCurrent && task.CurrentVerification is { } verification
                ? TaskReadModelProjector.VerificationRun(verification, isCurrent: true)
                : null,
            ProofContract = selected.ProofContract is { } contract ? TaskReadModelProjector.ProofContract(task, contract) : null,

            // What a judge ran is its own log, not a state of the work.
            Review = selected.Review is { } review ? TaskReadModelProjector.ReviewRound(task, review) with { ReviewerCommands = [] } : null,
            ReviewFindingsOpen = selected.Review is not null && ReferenceEquals(selected.Review, ContextProjection.OpenReview(task)),
            // A judge's own commands and observations are its log, and no later session can cite them: neither they nor their references are handed on.
            Proof = selected.Proof is { } proof ? WithoutObservations(TaskReadModelProjector.ProofRound(task, proof)) : null,
            ProofFindingsOpen = selected.Proof is not null && ReferenceEquals(selected.Proof, ContextProjection.OpenProof(task)),
            Delegation = selected.Delegation is { } delegation ? TaskReadModelProjector.Delegation(task, delegation) : null,
            HandedBack = selected.HandedBack is { } handedBack ? TaskReadModelProjector.Delegation(task, handedBack) : null,
        };
    }

    private static ProofRoundView WithoutObservations(ProofRoundView round) => round with
    {
        ProverCommands = [],
        Observations = [],
        Claims = [.. round.Claims.Select(c => c with { Evidence = [.. c.Evidence.Where(e => e.Kind is not (ProofEvidenceRefKind.Command or ProofEvidenceRefKind.File))] })],
    };

    /// <summary>What the session <paramref name="reader"/> describes is, as the task stands.</summary>
    public static AgentSessionContextView Session(WorkflowTask task, DirectTaskDefinition definition, ContextReader reader)
    {
        var packet = ContextProjection.Current(task, definition, reader);
        var judge = reader.Role is AgentSessionPurpose.Review or AgentSessionPurpose.Prove;

        return new AgentSessionContextView
        {
            Role = reader.Role,
            Profile = reader.Profile.Value,
            Assignment = ContextRenderer.AssignmentText(packet),
            Authority = Authority(reader.Authority, judge),
            IfBlocked = ContextRenderer.IfBlocked(packet),
            MaySignal = reader.MaySignal,
            Guidance = Guidance(task, definition, reader),
            ChangedPaths = reader.JudgedPaths is { } paths ? [.. paths] : null,
        };
    }

    private static string Guidance(WorkflowTask task, DirectTaskDefinition definition, ContextReader reader)
        => reader.Role switch
        {
            AgentSessionPurpose.Review => ReviewPrompts.Guidance(task, definition),
            AgentSessionPurpose.Prove => ProofPrompts.Guidance(task, definition),
            AgentSessionPurpose.Worker => RolePrompts.WorkerGuidance(task, definition, reader.MaySignal),
            _ => DirectPathPrompts.PrimaryGuidance(task, definition, reader.MaySignal, DirectPathPrompts.AudienceOf(reader.Role, task.ExecutionStrategy.DelegationOrigin())),
        };

    private static WorkRulesView Rules(WorkflowTask task, DirectTaskDefinition definition) => new()
    {
        Workspace = definition.WorkspacePath,
        AllowedPaths = [.. definition.Scope.AllowedPaths],
        ProtectedPaths = [.. definition.Scope.ProtectedPaths],
        Prohibitions = DirectPathPrompts.Prohibitions,
        ReservedForHuman = [.. task.Authority.ReservedForHuman.Select(r => r.Value)],
        SpecificationChange = definition.SpecificationFor(task)?.Change.Directory,
        Checks = [.. definition.Checks.Select(c => new WorkCheckView(c.Id.Value, c.Description))],
        OperatingNotes = string.IsNullOrWhiteSpace(definition.OperatingNotes) ? null : definition.OperatingNotes.Trim(),
    };

    private static WorkHolderView Holder(WorkflowTask task, DirectTaskDefinition definition)
    {
        var holder = DirectPathRunner.CurrentHolder(task, definition);

        return new WorkHolderView(holder.Role, holder.Profile.Value, Authority(holder.Authority, judge: false));
    }

    private static WriteAuthorityView Authority(WriteAuthority authority, bool judge)
        => new(
            authority.IsImplementation ? WriteAuthorityKind.Implementation : authority.Authoring is not null ? WriteAuthorityKind.Specification : WriteAuthorityKind.None,
            ContextRenderer.MayChange(authority, judge));

    /// <summary>The latest implementation revision, with a no-change conclusion only while that conclusion describes the task.</summary>
    private static ImplementationRevisionView? Implementation(WorkflowTask task)
    {
        if (task.CurrentImplementationRevision is not { } latest)
            return null;

        var view = TaskReadModelProjector.ImplementationRevision(task, latest);

        return task.CurrentNoChange is null ? view with { NoChange = null } : view;
    }
}
