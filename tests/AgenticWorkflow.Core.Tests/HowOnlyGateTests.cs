using AgenticWorkflow.Core.Specifications;
using AgenticWorkflow.Core.Verification;
using static AgenticWorkflow.Core.Tests.Fixture;

namespace AgenticWorkflow.Core.Tests;

/// <summary>
/// A HOW without a WHAT: a task whose only stage is the design, made against the intent of the current semantic revision, approved and implemented without any
/// artifact-backed WHAT, and given up for good once a WHAT is called for.
/// </summary>
public sealed class HowOnlyGateTests
{
    private static TaskStream NewStream(bool how = true)
        => TaskStream.Create(TaskOne, "Add retry to the importer", CompletionBoundary.WorkingTree, T0, new SequentialIdSource(), AcceptanceRequirement.NotRequired, false, how);

    private static Gate Open(TaskStream stream, int at, string choice = HowTestData.DefaultChoice, int turn = 1)
        => stream.OpenHowGate(new GateId(Guid.NewGuid()), HowTestData.OfferOn(stream, choice, turn), At(at));

    private static (TaskStream Stream, Gate How) Approved()
    {
        var stream = NewStream();
        var how = Open(stream, 1);
        stream.ApproveHow(how.Id, At(2));

        return (stream, how);
    }

    private static void Reclassify(TaskStream stream, ReclassificationStage stage, int at)
        => stream.Reclassify(new ReclassificationId(Guid.NewGuid()), stage, "503 is also required.", "A person must decide.", 2, "session-1", new ImplementationFingerprint("ws:1"), false, At(at));

    [Fact]
    public void A_HOW_binds_the_current_semantic_revision_and_names_no_WHAT()
    {
        var stream = NewStream();

        var gate = Open(stream, 1);

        var state = stream.State;
        Assert.Equal(state.CurrentSemanticRevisionId, gate.How!.Artifacts.Basis.Intent);
        Assert.Null(gate.How.Artifacts.Basis.What);
        Assert.Null(state.WhatDesignedAgainst(gate.How));
        Assert.False(state.HasWhatStage);
        Assert.Null(state.LatestWhatGate);
        Assert.True(state.IsCurrent(gate));
        Assert.Equal(WorkflowState.AwaitingHuman, state.WorkflowState);
        Assert.Equal(state, TaskStream.Replay(stream.Events, new GuidIdSource()).State);
    }

    [Fact]
    public void A_HOW_that_names_another_intent_or_invents_a_WHAT_fails_closed()
    {
        var stream = NewStream();
        var current = stream.State.CurrentSemanticRevisionId;

        var stale = Assert.Throws<InvalidGateException>(() => stream.OpenHowGate(
            new GateId(Guid.NewGuid()), HowTestData.Offer(new HowBasis(new SemanticRevisionId(Guid.NewGuid()))), At(1)));
        var invented = Assert.Throws<InvalidGateException>(() => stream.OpenHowGate(
            new GateId(Guid.NewGuid()), HowTestData.Offer(new HowBasis(current, HowTestData.Unapproved().What)), At(1)));

        Assert.Contains("not against the current revision", stale.Message);
        Assert.Contains("none is in force", invented.Message);
        Assert.Empty(stream.State.Gates);
    }

    [Fact]
    public void Approving_the_HOW_alone_permits_implementation_and_completion()
    {
        var stream = NewStream();
        var how = Open(stream, 1);

        Assert.False(stream.State.MayImplement);
        Assert.Throws<InvalidGateException>(() => stream.RecordImplementationRevision(new ImplementationFingerprint("tree:1"), At(2)));

        stream.ApproveHow(how.Id, At(3));

        Assert.True(stream.State.MayImplement);
        Assert.False(stream.State.HasWhatStage);
        Assert.Equal(how.How, stream.State.ApprovedHow);

        stream.RecordImplementationRevision(new ImplementationFingerprint("tree:1"), At(4));
        stream.RecordVerification(stream.State.CurrentImplementationRevisionId!.Value, [new VerificationCheckResult(new VerificationCheckId("t"), VerificationOutcome.Passed, "ok", 0)], At(5));
        // the approved specification is finalized only after the person accepts, whatever acceptance was configured
        stream.AcceptGate(stream.OpenAcceptGate(At(6)).Id, At(7));

        Assert.Equal(WorkflowState.Completed, stream.State.WorkflowState);
        Assert.Equal([SemanticChangeKind.Initial, SemanticChangeKind.HumanHowApproval], stream.State.SemanticRevisions.Select(r => r.Kind).ToArray());
    }

    [Fact]
    public void A_later_semantic_revision_alone_leaves_the_approved_HOW_in_force()
    {
        var (stream, how) = Approved();

        stream.CreateSemanticRevision(SemanticChangeKind.HumanRequestChanges, "Rename the setting.", At(3));

        Assert.Equal(GateStatus.Approved, stream.State.StatusOf(how));
        Assert.True(stream.State.MayImplement);
    }

    [Fact]
    public void A_HOW_reclassification_on_a_task_without_stages_adds_the_HOW_alone()
    {
        var stream = NewStream(how: false);

        Reclassify(stream, ReclassificationStage.How, 1);

        Assert.True(stream.State.HasHowStage);
        Assert.False(stream.State.HasWhatStage);
        Assert.True(stream.State.WhatSatisfied);
        Assert.False(stream.State.MayImplement);

        var gate = Open(stream, 2);
        stream.ApproveHow(gate.Id, At(3));

        Assert.True(stream.State.MayImplement);
        Assert.Null(stream.State.LatestWhatGate);
    }

    [Fact]
    public void A_WHAT_reclassification_ends_the_design_made_without_a_WHAT_and_the_approved_WHAT_does_not_bring_it_back()
    {
        var (stream, how) = Approved();

        Reclassify(stream, ReclassificationStage.What, 3);

        var state = stream.State;
        Assert.Equal([how.Id], state.Reclassifications[^1].InvalidatedGates.ToArray());
        Assert.Equal(GateStatus.Invalidated, state.StatusOf(how));
        Assert.Equal(GateInvalidationCause.DependsOnInvalidatedWhat, state.InvalidationOf(how)!.Cause);
        Assert.Contains("without an approved WHAT", state.InvalidationOf(how)!.Reason);
        Assert.True(state.HasWhatStage);
        Assert.True(state.HasHowStage);
        Assert.Null(state.ApprovedHow);
        Assert.Null(state.CurrentHowBasis);

        var what = HowTestData.ApproveWhat(stream, At(4));

        Assert.True(stream.State.WhatApproved);
        Assert.Equal(GateStatus.Invalidated, stream.State.StatusOf(how));
        Assert.False(stream.State.HowSatisfied);
        Assert.False(stream.State.MayImplement);

        var fresh = Open(stream, 6);

        Assert.Equal(what.Id, fresh.How!.Artifacts.Basis.What!.Gate);
    }

    [Fact]
    public void A_WHAT_proposed_after_a_design_made_without_one_ends_it()
    {
        var (stream, how) = Approved();

        stream.OpenWhatGate(new GateId(Guid.NewGuid()), WhatTestData.Offer(), At(3));

        var invalidation = stream.State.InvalidationOf(how)!;
        Assert.Equal(GateInvalidationCause.DependsOnSupersededWhat, invalidation.Cause);
        Assert.Contains("designed without a WHAT", invalidation.Reason);
        Assert.Null(stream.State.ApprovedHow);
        Assert.False(stream.State.MayImplement);
    }

    [Fact]
    public void A_HOW_reclassification_reopens_the_HOW_alone()
    {
        var (stream, how) = Approved();

        Reclassify(stream, ReclassificationStage.How, 3);

        Assert.Equal(GateStatus.Invalidated, stream.State.StatusOf(how));
        Assert.Equal(GateInvalidationCause.Reclassification, stream.State.InvalidationOf(how)!.Cause);
        Assert.False(stream.State.HasWhatStage);

        var fresh = Open(stream, 4);

        Assert.Equal(stream.State.CurrentSemanticRevisionId, fresh.How!.Artifacts.Basis.Intent);
        Assert.NotEqual(how.How!.Artifacts.Identity, fresh.How.Artifacts.Identity);   // the same file under another intent is another design
    }
}
