using AgenticWorkflow.Core.Specifications;
using AgenticWorkflow.Core.Verification;
using static AgenticWorkflow.Core.Tests.Fixture;

namespace AgenticWorkflow.Core.Tests;

/// <summary>
/// The HOW gate: a durable proposal naming the design files and what they were made against (the semantic revision's intent and, where the task has a WHAT, that
/// exact approval), bound to the semantic revision, approved or sent back once, replay-safe, ordered after any WHAT, and the stop-before-implementation
/// invariant that keeps a task from producing an implementation while its HOW is unsatisfied.
/// </summary>
public sealed class HowGateTests
{
    private static TaskStream NewStream(bool what = false, bool how = false, AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired)
        => TaskStream.Create(TaskOne, "Add retry to the importer", CompletionBoundary.WorkingTree, T0, new SequentialIdSource(), acceptance, what, how);

    /// <summary>A task that requires both stages and whose WHAT is approved: where its design is first proposed.</summary>
    private static TaskStream Designing(AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired)
    {
        var stream = NewStream(what: true, how: true, acceptance: acceptance);
        HowTestData.ApproveWhat(stream, At(1));
        return stream;
    }

    private static Gate Open(TaskStream stream, int at, string choice = HowTestData.DefaultChoice, int turn = 1)
        => stream.OpenHowGate(new GateId(Guid.NewGuid()), HowTestData.OfferOn(stream, choice, turn), At(at));

    private static TaskStream Proposing()
    {
        var stream = Designing();
        Open(stream, 3);
        return stream;
    }

    private static WhatProposal What() => WhatTestData.Offer();

    private static List<EventEnvelope> Forge(TaskStream stream, params DomainEvent[] more)
    {
        var events = stream.Events.ToList();

        foreach (var payload in more)
            events.Add(new EventEnvelope(new EventId(Guid.NewGuid()), TaskOne, events.Count + 1, At(20 + events.Count), payload));

        return events;
    }

    private static void RecordPassingImplementation(TaskStream stream, int at)
    {
        stream.RecordImplementationRevision(new ImplementationFingerprint("tree:1"), At(at));
        stream.RecordVerification(stream.State.CurrentImplementationRevisionId!.Value, [new VerificationCheckResult(new VerificationCheckId("t"), VerificationOutcome.Passed, "ok", 0)], At(at + 1));
    }

    // ---- the gate ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Opening_a_HOW_gate_awaits_the_human_and_binds_the_semantic_revision_the_design_and_its_approved_WHAT()
    {
        var stream = Designing();
        var what = stream.State.LatestWhatGate!;

        var gate = Open(stream, 3, turn: 2);

        var state = stream.State;
        Assert.Equal(WorkflowState.AwaitingHuman, state.WorkflowState);
        Assert.Equal(gate, state.PendingGate);
        Assert.Equal(GateType.How, gate.Type);
        Assert.Equal(state.CurrentSemanticRevisionId, gate.SemanticRevisionId);
        Assert.Null(gate.ImplementationRevisionId);
        Assert.Null(gate.VerificationRunId);
        Assert.Null(gate.Clarification);
        Assert.Null(gate.What);
        Assert.Equal(2, gate.How!.Turn);
        Assert.Equal(state.CurrentSemanticRevisionId, gate.How.Artifacts.Basis.Intent);
        Assert.Equal(what.Id, gate.How.Artifacts.Basis.What!.Gate);
        Assert.Equal(state.CurrentSemanticRevisionId, gate.How.Artifacts.Basis.What.Revision);
        Assert.Equal(what.What!.Artifacts.Identity, gate.How.Artifacts.Basis.What.Set);
        Assert.True(state.IsCurrent(gate));
        Assert.Empty(state.ImplementationRevisions);
        Assert.Null(state.CurrentVerification);
    }

    [Fact]
    public void Only_one_gate_is_open_at_a_time_across_every_kind()
    {
        var stream = Proposing();

        Assert.ThrowsAny<DomainException>(() => Open(stream, 4, "Another."));
        Assert.ThrowsAny<DomainException>(() => stream.OpenWhatGate(new GateId(Guid.NewGuid()), What(), At(4)));
        Assert.Equal(2, stream.State.Gates.Length);

        var clarify = Designing();
        clarify.OpenClarifyGate(new GateId(Guid.NewGuid()), new ClarificationRequest("Which?", "Why.", 1), At(3));
        Assert.ThrowsAny<DomainException>(() => Open(clarify, 4));
    }

    [Theory]
    [InlineData(WorkflowState.Blocked)]
    [InlineData(WorkflowState.AwaitingHuman)]
    public void A_HOW_opens_only_on_a_running_task(WorkflowState state)
    {
        var stream = Designing();
        stream.ChangeWorkflowState(state, "waiting", At(3));

        Assert.ThrowsAny<DomainException>(() => Open(stream, 4));
    }

    [Fact]
    public void Approving_closes_the_gate_creates_exactly_one_HOW_approval_revision_and_resumes_in_one_step()
    {
        var stream = Proposing();
        var gate = stream.State.PendingGate!;
        var before = stream.State.CurrentSemanticRevision;
        var eventsBefore = stream.Events.Count;

        var decision = stream.ApproveHow(gate.Id, At(4));

        var state = stream.State;
        Assert.Equal(GateAction.Approve, decision.Action);
        Assert.Equal(GateStatus.Approved, state.StatusOf(gate));
        Assert.Equal(WorkflowState.Running, state.WorkflowState);
        Assert.Equal(before.Ordinal + 1, state.CurrentSemanticRevision.Ordinal);
        Assert.Equal(SemanticChangeKind.HumanHowApproval, state.CurrentSemanticRevision.Kind);
        Assert.Contains(gate.How!.ContentHash, state.CurrentSemanticRevision.Explanation);
        Assert.Contains(gate.How.Artifacts.Identity.Value, state.CurrentSemanticRevision.Explanation);
        Assert.Equal(eventsBefore + 2, stream.Events.Count);
        Assert.Null(state.PendingGate);

        Assert.Empty(state.ImplementationRevisions);
        Assert.Null(state.CurrentVerification);
        Assert.False(state.IsTerminal);
        Assert.True(state.HowApproved);
        Assert.True(state.WhatApproved);
        Assert.Equal(gate, state.LatestHowGate);
        Assert.Equal(gate.How, state.ApprovedHow);
    }

    [Fact]
    public void Requesting_changes_closes_the_gate_creates_exactly_one_HOW_changes_revision_and_keeps_the_stage_unsatisfied()
    {
        var stream = Proposing();
        var gate = stream.State.PendingGate!;
        var eventsBefore = stream.Events.Count;

        var decision = stream.RequestChanges(gate.Id, "Inline it; no policy class.", At(4));

        var state = stream.State;
        Assert.Equal("Inline it; no policy class.", decision.Feedback);
        Assert.Equal(GateStatus.ChangesRequested, state.StatusOf(gate));
        Assert.Equal(SemanticChangeKind.HumanHowChanges, state.CurrentSemanticRevision.Kind);
        Assert.Equal(3, state.CurrentSemanticRevision.Ordinal);
        Assert.Equal(WorkflowState.Running, state.WorkflowState);
        Assert.Equal(eventsBefore + 2, stream.Events.Count);
        Assert.False(state.HowApproved);
        Assert.Null(state.ApprovedHow);
        Assert.True(state.WhatApproved);   // sending the design back leaves the intent approved
        Assert.False(state.MayImplement);
    }

    [Fact]
    public void A_stale_HOW_cannot_be_approved_because_the_meaning_moved_on()
    {
        var moved = Proposing();
        var movedGate = moved.State.PendingGate!;
        moved.CreateSemanticRevision(SemanticChangeKind.RequirementChange, "scope moved", At(4));

        Assert.False(moved.State.IsCurrent(movedGate));
        Assert.ThrowsAny<DomainException>(() => moved.ApproveHow(movedGate.Id, At(5)));
        Assert.Equal(3, moved.State.CurrentSemanticRevision.Ordinal);
        Assert.False(moved.State.HowApproved);
    }

    [Fact]
    public void A_decision_is_made_once_and_a_second_approval_or_change_request_records_nothing()
    {
        var stream = Proposing();
        var gate = stream.State.PendingGate!;
        stream.ApproveHow(gate.Id, At(4));
        var eventsAfter = stream.Events.Count;

        Assert.ThrowsAny<DomainException>(() => stream.ApproveHow(gate.Id, At(5)));
        Assert.ThrowsAny<DomainException>(() => stream.RequestChanges(gate.Id, "no", At(5)));
        Assert.Equal(eventsAfter, stream.Events.Count);
        Assert.Equal(3, stream.State.CurrentSemanticRevision.Ordinal);
    }

    [Fact]
    public void Forged_histories_that_approve_without_the_revision_or_the_right_gate_fail_replay()
    {
        var stream = Proposing();
        var gate = stream.State.PendingGate!;

        Assert.ThrowsAny<DomainException>(() => TaskStream.Replay(
            Forge(stream, new GateDecided(new GateDecision(new GateId(Guid.NewGuid()), GateAction.Approve, null, At(30)))), new GuidIdSource()));

        // the decision alone must not satisfy the stage
        Assert.ThrowsAny<DomainException>(() => TaskStream.Replay(
            Forge(stream, new GateDecided(new GateDecision(gate.Id, GateAction.Approve, null, At(30)))), new GuidIdSource()));

        // an approval whose revision is of another kind, and one whose revision is the WHAT's
        foreach (var kind in new[] { SemanticChangeKind.RequirementChange, SemanticChangeKind.HumanWhatApproval })
        {
            Assert.ThrowsAny<DomainException>(() => TaskStream.Replay(
                Forge(
                    stream,
                    new GateDecided(new GateDecision(gate.Id, GateAction.Approve, null, At(30))),
                    new SemanticRevisionCreated(new SemanticRevision(new SemanticRevisionId(Guid.NewGuid()), TaskOne, 3, stream.State.CurrentSemanticRevisionId, kind, "sneaky", At(31)))),
                new GuidIdSource()));
        }

        // an ACCEPT of a HOW gate
        Assert.ThrowsAny<DomainException>(() => TaskStream.Replay(
            Forge(stream, new GateDecided(new GateDecision(gate.Id, GateAction.Accept, null, At(30)))), new GuidIdSource()));

        // an approval recorded after the meaning already moved on
        var moved = Proposing();
        var movedGate = moved.State.PendingGate!;
        moved.CreateSemanticRevision(SemanticChangeKind.RequirementChange, "scope moved", At(4));
        Assert.ThrowsAny<DomainException>(() => TaskStream.Replay(
            Forge(moved, new GateDecided(new GateDecision(movedGate.Id, GateAction.Approve, null, At(30)))), new GuidIdSource()));
    }

    [Fact]
    public void Other_gates_are_unchanged_and_cannot_be_approved_as_a_HOW_while_a_HOW_cannot_be_accepted_or_answered()
    {
        var accept = NewTask();
        RecordPassingImplementation(accept, 1);
        var acceptGate = accept.OpenAcceptGate(At(3));
        Assert.ThrowsAny<DomainException>(() => accept.ApproveHow(acceptGate.Id, At(4)));
        accept.AcceptGate(acceptGate.Id, At(5));
        Assert.Equal(WorkflowState.Completed, accept.State.WorkflowState);

        var what = NewStream();
        what.OpenWhatGate(new GateId(Guid.NewGuid()), What(), At(1));
        Assert.ThrowsAny<DomainException>(() => what.ApproveHow(what.State.PendingGate!.Id, At(2)));

        var how = Proposing();
        Assert.ThrowsAny<DomainException>(() => how.ApproveWhat(how.State.PendingGate!.Id, At(4)));
        Assert.ThrowsAny<DomainException>(() => how.AcceptGate(how.State.PendingGate!.Id, At(4)));
        Assert.ThrowsAny<DomainException>(() => how.AnswerClarification(how.State.PendingGate!.Id, "x", At(4)));
        Assert.Equal(WorkflowState.AwaitingHuman, how.State.WorkflowState);
    }

    [Fact]
    public void The_proposal_is_hashed_over_its_design_set_and_surface_immutable_and_replayable()
    {
        var basis = HowTestData.Unapproved();
        var one = HowTestData.Offer(basis);

        Assert.Equal(one.ContentHash, HowTestData.Offer(basis).ContentHash);
        Assert.Equal(one.ContentHash, HowTestData.Offer(basis, turn: 5).ContentHash);   // the turn is provenance, not content
        Assert.NotEqual(one.ContentHash, HowTestData.Offer(basis, "A different decision?").ContentHash);
        Assert.NotEqual(one.ContentHash, HowTestData.Offer(basis, content: "another design").ContentHash);
        Assert.NotEqual(one.ContentHash, HowTestData.Offer(HowTestData.Unapproved()).ContentHash);   // another basis altogether
        Assert.NotEqual(one.ContentHash, HowTestData.Offer(new HowBasis(new SemanticRevisionId(Guid.NewGuid()), basis.What)).ContentHash);   // another intent
        Assert.NotEqual(one.ContentHash, HowTestData.Offer(new HowBasis(basis.Intent)).ContentHash);   // no WHAT
        Assert.Equal(64, one.ContentHash.Length);

        Assert.ThrowsAny<ArgumentException>(() => new HowProposal(
            HowTestData.Set(basis), new DecisionSurface(null, [new SurfaceDecision("Choose.", "openspec/specs/other/design.md")]), 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => HowTestData.Offer(basis, turn: 0));

        var stream = Proposing();
        var replayed = TaskStream.Replay(stream.Events, new GuidIdSource()).State;
        Assert.Equal(stream.State, replayed);
        Assert.Equal(stream.State.PendingGate!.How!.ContentHash, replayed.Gates[^1].How!.ContentHash);
    }

    [Fact]
    public void A_gate_shape_that_mixes_the_HOW_with_an_implementation_a_question_or_a_WHAT_is_invalid()
    {
        var id = new GateId(Guid.NewGuid());
        var semantic = NewTask().State.CurrentSemanticRevisionId;
        var proposal = HowTestData.Offer(HowTestData.Unapproved());

        Assert.Throws<InvalidGateException>(() => new Gate(id, TaskOne, GateType.How, semantic, new ImplementationRevisionId(Guid.NewGuid()), null, At(1), how: proposal));
        Assert.Throws<InvalidGateException>(() => new Gate(id, TaskOne, GateType.How, semantic, null, null, At(1)));
        Assert.Throws<InvalidGateException>(() => new Gate(id, TaskOne, GateType.How, semantic, null, null, At(1), what: What(), how: proposal));
        Assert.Throws<InvalidGateException>(() => new Gate(id, TaskOne, GateType.What, semantic, null, null, At(1), what: What(), how: proposal));
        Assert.Throws<InvalidGateException>(() => new Gate(id, TaskOne, GateType.How, semantic, null, null, At(1), what: What()));
        Assert.Throws<InvalidGateException>(() => new Gate(id, TaskOne, GateType.Clarify, semantic, null, null, At(1), new ClarificationRequest("q", "r", 1), how: proposal));
        Assert.Throws<InvalidGateException>(() => new Gate(id, TaskOne, GateType.Accept, semantic, new ImplementationRevisionId(Guid.NewGuid()), new VerificationRunId(Guid.NewGuid()), At(1), how: proposal));
    }

    // ---- the stage a person can require ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_required_HOW_is_recorded_in_the_first_event_brings_no_WHAT_stage_and_survives_replay_and_every_later_change()
    {
        var stream = NewStream(how: true);

        var created = (TaskCreated)stream.Events[0].Payload;
        Assert.True(created.HowRequired);
        Assert.False(created.WhatRequired);
        Assert.True(stream.State.HowRequired);
        Assert.True(stream.State.HasHowStage);
        Assert.False(stream.State.HasWhatStage);   // HOW does not imply WHAT
        Assert.True(stream.State.WhatSatisfied);
        Assert.False(stream.State.HowSatisfied);
        Assert.False(stream.State.MayImplement);

        stream.CreateSemanticRevision(SemanticChangeKind.RequirementChange, "moved", At(1));
        stream.ChangeWorkflowState(WorkflowState.Blocked, "x", At(2));

        Assert.True(stream.State.HowRequired);
        Assert.True(TaskStream.Replay(stream.Events, new GuidIdSource()).State.HowRequired);
        Assert.False(NewTask().State.HowRequired);

        var whatOnly = NewStream(what: true);
        Assert.True(whatOnly.State.WhatRequired);
        Assert.False(whatOnly.State.HowRequired);   // WHAT does not imply HOW
        Assert.False(whatOnly.State.HasHowStage);
        Assert.True(whatOnly.State.HowSatisfied);
    }

    [Fact]
    public void A_required_stage_refuses_any_implementation_before_the_HOW_is_approved()
    {
        var stream = Designing();

        Assert.False(stream.State.MayImplement);
        Assert.Throws<InvalidGateException>(() => stream.RecordImplementationRevision(new ImplementationFingerprint("tree:1"), At(3)));

        var gate = Open(stream, 4);
        stream.RequestChanges(gate.Id, "Narrower.", At(5));
        Assert.Throws<InvalidGateException>(() => stream.RecordImplementationRevision(new ImplementationFingerprint("tree:1"), At(6)));
        Assert.Empty(stream.State.ImplementationRevisions);
    }

    [Fact]
    public void A_required_stage_cannot_complete_until_a_HOW_is_approved_and_then_completes_as_before()
    {
        var stream = Designing();

        Assert.ThrowsAny<DomainException>(() => stream.ChangeWorkflowState(WorkflowState.Completed, "controller completes", At(3)));

        var gate = Open(stream, 4);
        stream.ApproveHow(gate.Id, At(5));

        RecordPassingImplementation(stream, 6);
        // the approved specification is finalized only after the person accepts, whatever acceptance was configured
        stream.AcceptGate(stream.OpenAcceptGate(At(8)).Id, At(9));

        Assert.Equal(WorkflowState.Completed, stream.State.WorkflowState);
        Assert.Single(stream.State.ImplementationRevisions);
    }

    [Fact]
    public void A_task_with_an_approved_WHAT_and_no_HOW_stage_proceeds_and_refuses_a_HOW_nothing_opened()
    {
        var stream = NewStream(what: true);
        HowTestData.ApproveWhat(stream, At(1));

        Assert.False(stream.State.HasHowStage);
        Assert.True(stream.State.MayImplement);
        Assert.ThrowsAny<DomainException>(() => Open(stream, 3));
        Assert.Null(stream.State.LatestHowGate);

        RecordPassingImplementation(stream, 4);
        // the approved specification is finalized only after the person accepts, whatever acceptance was configured
        stream.AcceptGate(stream.OpenAcceptGate(At(6)).Id, At(7));

        var untouched = NewTask();
        Assert.False(untouched.State.HasWhatStage);
        Assert.False(untouched.State.HasHowStage);
        Assert.True(untouched.State.MayImplement);
    }

    // ---- the approved WHAT a design depends on ----------------------------------------------------------------------------------------

    [Fact]
    public void A_HOW_cannot_open_without_an_approved_current_WHAT()
    {
        var none = NewStream(what: true, how: true);
        Assert.Null(none.State.CurrentHowBasis);
        Assert.ThrowsAny<DomainException>(() => Open(none, 1));
        Assert.ThrowsAny<DomainException>(() => none.OpenHowGate(new GateId(Guid.NewGuid()), HowTestData.Offer(new HowBasis(none.State.CurrentSemanticRevisionId)), At(1)));
        Assert.Empty(none.State.Gates);

        var sentBack = NewStream(what: true, how: true);
        var proposed = sentBack.OpenWhatGate(new GateId(Guid.NewGuid()), What(), At(1));
        sentBack.RequestChanges(proposed.Id, "Also 503.", At(2));
        Assert.ThrowsAny<DomainException>(() => Open(sentBack, 3));

        var moved = Designing();
        var earlier = moved.State.CurrentHowBasis!;
        moved.CreateSemanticRevision(SemanticChangeKind.RequirementChange, "scope moved", At(3));
        var now = moved.State.CurrentHowBasis!;

        // The approved WHAT stands as part of the intent in force; the intent moved on, and a design answers the intent that is current.
        Assert.Equal(earlier.What, now.What);
        Assert.NotEqual(earlier.Intent, now.Intent);
        Assert.ThrowsAny<DomainException>(() => moved.OpenHowGate(new GateId(Guid.NewGuid()), HowTestData.Offer(earlier), At(4)));

        moved.OpenHowGate(new GateId(Guid.NewGuid()), HowTestData.Offer(now), At(4));
    }

    [Fact]
    public void A_HOW_must_name_the_current_intent_and_exactly_the_approved_WHAT_gate_revision_set_and_change()
    {
        var stream = Designing();
        var basis = stream.State.CurrentHowBasis!;
        var what = basis.What!;
        var otherSet = WhatTestData.Set("another requirement").Identity;

        HowBasis[] wrong =
        [
            new(new SemanticRevisionId(Guid.NewGuid()), what),
            new(basis.Intent),
            new(basis.Intent, new WhatBasis(new GateId(Guid.NewGuid()), what.Revision, what.Set)),
            new(basis.Intent, new WhatBasis(what.Gate, new SemanticRevisionId(Guid.NewGuid()), what.Set)),
            new(basis.Intent, new WhatBasis(what.Gate, what.Revision, otherSet)),
        ];

        foreach (var named in wrong)
            Assert.ThrowsAny<DomainException>(() => stream.OpenHowGate(new GateId(Guid.NewGuid()), HowTestData.Offer(named), At(3)));

        var elsewhere = new SpecificationChange("openspec", "aw-other");
        var design = $"{elsewhere.Directory}/design.md";
        var set = new HowArtifactSet(elsewhere, basis, [HowTestData.Artifact(design, HowArtifactRole.ChangeHow)]);
        var surface = new DecisionSurface(null, [new SurfaceDecision("Choose.", design)]);

        Assert.ThrowsAny<DomainException>(() => stream.OpenHowGate(new GateId(Guid.NewGuid()), new HowProposal(set, surface, 1), At(3)));
        Assert.Single(stream.State.Gates);
    }

    [Fact]
    public void A_reopened_WHAT_invalidates_the_approved_HOW_and_a_new_approval_does_not_bring_it_back()
    {
        var stream = Proposing();
        var how = stream.State.PendingGate!;
        stream.ApproveHow(how.Id, At(4));

        stream.Reclassify(new ReclassificationId(Guid.NewGuid()), ReclassificationStage.What, "503 is also required.", "The intent changed.", 2, "session-1", new ImplementationFingerprint("ws:1"), false, At(5));

        Assert.Equal(GateStatus.Invalidated, stream.State.StatusOf(how));
        Assert.Null(stream.State.ApprovedWhatBasis);
        Assert.Null(stream.State.ApprovedHow);

        HowTestData.ApproveWhat(stream, At(6), "Retries on 429 and 503?");

        Assert.True(stream.State.WhatApproved);
        Assert.False(stream.State.HowSatisfied);
        Assert.Equal(GateStatus.Invalidated, stream.State.StatusOf(how));
        Assert.False(stream.State.MayImplement);
    }

    [Fact]
    public void A_later_WHAT_proposal_supersedes_the_design_made_against_the_earlier_one_even_before_it_is_approved()
    {
        var stream = Proposing();
        var how = stream.State.PendingGate!;
        stream.ApproveHow(how.Id, At(4));
        stream.CreateSemanticRevision(SemanticChangeKind.RequirementChange, "scope moved", At(5));

        stream.OpenWhatGate(new GateId(Guid.NewGuid()), WhatTestData.Offer("Retries on 503?", content: "503"), At(6));

        Assert.Equal(GateStatus.Invalidated, stream.State.StatusOf(how));
        Assert.Equal(GateInvalidationCause.DependsOnSupersededWhat, stream.State.InvalidationOf(how)!.Cause);
        Assert.Null(stream.State.ApprovedHow);
        Assert.False(stream.State.HowSatisfied);
    }

    // ---- WHAT before HOW ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void With_both_required_implementation_needs_both_approvals_in_order()
    {
        var stream = NewStream(what: true, how: true);

        Assert.False(stream.State.WhatSatisfied);
        Assert.ThrowsAny<DomainException>(() => Open(stream, 1));

        HowTestData.ApproveWhat(stream, At(2));

        Assert.True(stream.State.WhatSatisfied);
        Assert.False(stream.State.MayImplement);   // the WHAT is approved; the HOW still stands in the way
        Assert.Throws<InvalidGateException>(() => stream.RecordImplementationRevision(new ImplementationFingerprint("tree:1"), At(4)));

        var how = Open(stream, 5);
        Assert.Equal(stream.State.CurrentSemanticRevisionId, how.SemanticRevisionId);   // bound to the revision that carries the approved WHAT

        stream.ApproveHow(how.Id, At(6));

        Assert.True(stream.State.MayImplement);
        RecordPassingImplementation(stream, 7);
        Assert.Equal(
            [SemanticChangeKind.Initial, SemanticChangeKind.HumanWhatApproval, SemanticChangeKind.HumanHowApproval],
            stream.State.SemanticRevisions.Select(r => r.Kind).ToArray());
    }

    [Fact]
    public void Feedback_history_is_kept_in_order_across_rounds_and_each_proposal_stays_historical()
    {
        var stream = Designing();
        var first = Open(stream, 3, "v1");
        stream.RequestChanges(first.Id, "First feedback.", At(4));
        var second = Open(stream, 5, "v2", turn: 2);

        var state = stream.State;
        Assert.False(state.IsCurrent(first));
        Assert.True(state.IsCurrent(second));
        Assert.Equal(second.Id, state.LatestHowGate!.Id);
        Assert.Equal("First feedback.", state.DecisionFor(first.Id)!.Feedback);

        stream.ApproveHow(second.Id, At(6));

        Assert.Equal(
            [SemanticChangeKind.Initial, SemanticChangeKind.HumanWhatApproval, SemanticChangeKind.HumanHowChanges, SemanticChangeKind.HumanHowApproval],
            stream.State.SemanticRevisions.Select(r => r.Kind).ToArray());
        Assert.Equal("v1", stream.State.Gates[1].How!.Surface.Decisions[0].Choice);
        Assert.Equal("v2", stream.State.Gates[2].How!.Surface.Decisions[0].Choice);
    }
}
