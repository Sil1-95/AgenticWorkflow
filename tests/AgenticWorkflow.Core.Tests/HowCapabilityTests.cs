using AgenticWorkflow.Core.Specifications;
using AgenticWorkflow.Core.Verification;
using static AgenticWorkflow.Core.Tests.Fixture;

namespace AgenticWorkflow.Core.Tests;

/// <summary>
/// The HOW as capability-scoped designs: which capabilities a set designs is read from the paths of its designs alone (no WHAT needed), a current design is a target's
/// base or a read-only dependency, a set recorded with the earlier generic design stays readable, and a task that finalizes specifications cannot complete without
/// the person's ACCEPT however its acceptance was configured.
/// </summary>
public sealed class HowCapabilityTests
{
    private static readonly SpecificationChange Change = WhatTestData.Change;

    private static HowBasis IntentOnly() => new(new SemanticRevisionId(Guid.NewGuid()));

    private static string Proposed(string capability) => $"{Change.Directory}/specs/{capability}/design.md";

    private static string Current(string capability) => $"{Change.CurrentDirectory}/{capability}/design.md";

    private static HowArtifact Change_(string capability, string content = "design") => HowTestData.Artifact(Proposed(capability), HowArtifactRole.ChangeHow, content);

    private static HowArtifact Base(string capability, string content = "current") => HowTestData.Artifact(Current(capability), HowArtifactRole.CurrentHow, content);

    [Fact]
    public void A_HOW_needs_no_WHAT_and_names_its_capability_by_the_path_of_its_design()
    {
        var set = new HowArtifactSet(Change, IntentOnly(), [Change_("persistence")]);

        Assert.Null(set.Basis.What);
        var target = Assert.Single(set.Targets);
        Assert.Equal("persistence", target.Capability);
        Assert.Null(target.Base);   // no current design: this is a new one, and no WHAT was made up to allow it
        Assert.False(set.IsGeneric);
    }

    [Fact]
    public void A_target_binds_the_current_design_of_its_own_capability_as_its_base()
    {
        var set = new HowArtifactSet(Change, IntentOnly(), [Change_("persistence"), Base("persistence")]);

        Assert.Equal(Current("persistence"), Assert.Single(set.Targets).Base!.Path);
        Assert.Empty(set.Dependencies);
    }

    [Fact]
    public void Several_capabilities_are_each_a_target_in_capability_order()
    {
        var set = new HowArtifactSet(Change, IntentOnly(), [Change_("notifications"), Change_("auth"), Base("auth")]);

        Assert.Equal(["auth", "notifications"], set.Targets.Select(t => t.Capability));
        Assert.NotNull(set.Targets.First().Base);
        Assert.Null(set.Targets.Last().Base);
    }

    [Fact]
    public void A_current_design_of_another_capability_is_a_dependency_and_never_a_target()
    {
        var set = new HowArtifactSet(Change, IntentOnly(), [Change_("auth"), Base("billing")]);

        Assert.Equal(["auth"], set.Targets.Select(t => t.Capability));
        Assert.Equal([Current("billing")], set.Dependencies.Select(a => a.Path));
    }

    [Fact]
    public void A_nested_capability_is_the_directory_path_under_specs()
    {
        var set = new HowArtifactSet(Change, IntentOnly(), [Change_("platform/auth")]);

        Assert.Equal("platform/auth", Assert.Single(set.Targets).Capability);
    }

    [Fact]
    public void A_HOW_without_any_design_of_the_change_is_refused()
        => Assert.Throws<ArgumentException>(() => new HowArtifactSet(Change, IntentOnly(), [Base("auth")]));

    [Fact]
    public void A_design_outside_the_changes_specs_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new HowArtifactSet(Change, IntentOnly(), [HowTestData.Artifact($"{Change.Directory}/sub/design.md", HowArtifactRole.ChangeHow)]));
        Assert.Throws<ArgumentException>(() => new HowArtifactSet(Change, IntentOnly(), [HowTestData.Artifact($"{Change.Directory}/specs/design.md", HowArtifactRole.ChangeHow)]));
    }

    [Fact]
    public void The_earlier_generic_design_stays_readable_but_names_no_target()
    {
        var generic = HowTestData.Artifact($"{Change.Directory}/design.md", HowArtifactRole.ChangeHow);
        var set = new HowArtifactSet(Change, IntentOnly(), [generic, Base("auth")]);

        Assert.True(set.IsGeneric);
        Assert.Empty(set.Targets);
        Assert.Equal([Current("auth")], set.Dependencies.Select(a => a.Path));
        Assert.StartsWith("how-sha256:", set.Identity.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void The_generic_design_and_capability_designs_are_never_mixed()
        => Assert.Throws<ArgumentException>(() => new HowArtifactSet(
            Change, IntentOnly(), [HowTestData.Artifact($"{Change.Directory}/design.md", HowArtifactRole.ChangeHow), Change_("auth")]));

    [Fact]
    public void The_identity_depends_on_every_design_and_on_which_capability_each_is()
    {
        var basis = IntentOnly();
        var one = new HowArtifactSet(Change, basis, [Change_("auth")]);

        Assert.Equal(one.Identity, new HowArtifactSet(Change, basis, [Change_("auth")]).Identity);
        Assert.NotEqual(one.Identity, new HowArtifactSet(Change, basis, [Change_("auth", "other text")]).Identity);
        Assert.NotEqual(one.Identity, new HowArtifactSet(Change, basis, [Change_("notifications")]).Identity);
        Assert.NotEqual(one.Identity, new HowArtifactSet(Change, basis, [Change_("auth"), Change_("notifications")]).Identity);
        Assert.NotEqual(one.Identity, new HowArtifactSet(Change, basis, [Change_("auth"), Base("billing")]).Identity);   // a dependency is bound too
    }

    [Fact]
    public void The_same_capability_is_named_once()
        => Assert.Throws<ArgumentException>(() => new HowArtifactSet(Change, IntentOnly(), [Change_("auth"), Change_("auth")]));

    // ---- acceptance: none escalates where specifications are finalized ------------------------------------------------------------

    private static TaskStream Stream(bool what, bool how, AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired)
        => TaskStream.Create(TaskOne, "Add retry to the importer", CompletionBoundary.WorkingTree, T0, new SequentialIdSource(), acceptance, what, how);

    private static void Implement(TaskStream stream, int at)
    {
        stream.RecordImplementationRevision(new ImplementationFingerprint("tree:1"), At(at));
        stream.RecordVerification(stream.State.CurrentImplementationRevisionId!.Value, [new VerificationCheckResult(new VerificationCheckId("t"), VerificationOutcome.Passed, "ok", 0)], At(at + 1));
    }

    [Fact]
    public void An_artifactless_task_configured_without_acceptance_completes_without_it()
    {
        var stream = Stream(what: false, how: false);
        Implement(stream, 1);

        Assert.False(stream.State.RequiresSpecificationFinalization);
        Assert.False(stream.State.IsAcceptanceEscalated);
        Assert.Equal(AcceptanceRequirement.NotRequired, stream.State.EffectiveAcceptance);

        stream.CompleteVerified(At(4));

        Assert.Equal(WorkflowState.Completed, stream.State.WorkflowState);
    }

    [Fact]
    public void An_approved_WHAT_makes_the_human_ACCEPT_mandatory_though_none_was_configured()
    {
        var stream = Stream(what: true, how: false);
        HowTestData.ApproveWhat(stream, At(1));
        Implement(stream, 3);

        AssertEscalated(stream);
    }

    [Fact]
    public void An_approved_HOW_alone_makes_the_human_ACCEPT_mandatory_though_none_was_configured()
    {
        var stream = Stream(what: false, how: true);
        var gate = stream.OpenHowGate(new GateId(Guid.NewGuid()), HowTestData.OfferOn(stream), At(1));
        stream.ApproveHow(gate.Id, At(2));
        Implement(stream, 3);

        Assert.Null(stream.State.ApprovedWhat);
        AssertEscalated(stream);
    }

    private static void AssertEscalated(TaskStream stream)
    {
        Assert.Equal(AcceptanceRequirement.NotRequired, stream.State.Acceptance);   // what was configured is never rewritten
        Assert.True(stream.State.RequiresSpecificationFinalization);
        Assert.True(stream.State.IsAcceptanceEscalated);
        Assert.Equal(AcceptanceRequirement.HumanRequired, stream.State.EffectiveAcceptance);
        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.CompleteVerified(At(6)));
        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.ChangeWorkflowState(WorkflowState.Completed, "done", At(6)));

        var accept = stream.OpenAcceptGate(At(7));
        stream.AcceptGate(accept.Id, At(8));

        Assert.Equal(WorkflowState.Completed, stream.State.WorkflowState);
    }

    [Fact]
    public void A_task_configured_with_acceptance_is_not_reported_as_escalated()
    {
        var stream = Stream(what: true, how: false, AcceptanceRequirement.HumanRequired);
        HowTestData.ApproveWhat(stream, At(1));

        Assert.False(stream.State.IsAcceptanceEscalated);
        Assert.Equal(AcceptanceRequirement.HumanRequired, stream.State.EffectiveAcceptance);
    }

    // ---- replay enforces the same effective acceptance as the write path ---------------------------------------------------

    /// <summary>The history of <paramref name="stream"/> followed by a plain COMPLETED transition the write path would refuse.</summary>
    private static IReadOnlyList<EventEnvelope> WithForgedCompletion(TaskStream stream)
    {
        var last = stream.Events[^1];
        var forged = new EventEnvelope(
            new EventId(Guid.NewGuid()), last.TaskId, last.Sequence + 1, At(20),
            new WorkflowStateChanged(stream.State.WorkflowState, WorkflowState.Completed, "forged completion"));

        return [.. stream.Events, forged];
    }

    private static TaskStream Escalated(bool what)
    {
        var stream = Stream(what, how: !what);
        if (what)
            HowTestData.ApproveWhat(stream, At(1));
        else
            stream.ApproveHow(stream.OpenHowGate(new GateId(Guid.NewGuid()), HowTestData.OfferOn(stream), At(1)).Id, At(2));

        Implement(stream, 3);

        return stream;
    }

    [Fact]
    public void Replay_accepts_an_artifactless_task_completed_without_acceptance()
    {
        var stream = Stream(what: false, how: false);
        Implement(stream, 1);

        var history = WithForgedCompletion(stream);

        Assert.Equal(WorkflowState.Completed, TaskStream.Replay(history, new SequentialIdSource()).State.WorkflowState);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Replay_rejects_a_finalizing_task_completed_without_its_ACCEPT_though_none_was_configured(bool what)
        => Assert.Throws<InvalidWorkflowTransitionException>(() => TaskStream.Replay(WithForgedCompletion(Escalated(what)), new SequentialIdSource()));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Replay_accepts_a_finalizing_task_completed_through_its_ACCEPT(bool what)
    {
        var stream = Escalated(what);
        stream.AcceptGate(stream.OpenAcceptGate(At(7)).Id, At(8));

        Assert.Equal(WorkflowState.Completed, TaskStream.Replay(stream.Events, new SequentialIdSource()).State.WorkflowState);
    }

    [Fact]
    public void Replay_still_rejects_a_plain_completion_of_a_task_configured_with_acceptance()
    {
        var stream = Stream(what: false, how: false, AcceptanceRequirement.HumanRequired);
        Implement(stream, 1);

        Assert.Throws<InvalidWorkflowTransitionException>(() => TaskStream.Replay(WithForgedCompletion(stream), new SequentialIdSource()));
    }
}
