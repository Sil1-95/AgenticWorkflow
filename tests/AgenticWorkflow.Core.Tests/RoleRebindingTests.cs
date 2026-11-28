using static AgenticWorkflow.Core.Tests.Fixture;

namespace AgenticWorkflow.Core.Tests;

/// <summary>
/// A role's binding may be replaced by a person, and only while the role never materialized. Materialization is a recorded fact (a conversation started as the
/// role's instance, or history showing the role took part), never the selection of a profile. The Primary is materialized from the start. A replacement changes one
/// binding and nothing else, keeps the earlier one in history and replays exactly.
/// </summary>
public sealed class RoleRebindingTests
{
    private static readonly string[] Capabilities = ["code_edit", "repository_tools"];

    private static Role Of(string role) => Role(role, "repository_tools");

    private static Profile Using(string profile) => Profile(profile, Capabilities);

    private static ProfileId Bound(TaskStream stream, string role) => stream.State.GetBinding(new RoleId(role)).Profile.Id;

    /// <summary>All four roles bound, nothing started.</summary>
    private static TaskStream NewStream()
    {
        var stream = NewTask();

        foreach (var role in new[] { "primary", "worker", "reviewer", "prover" })
            stream.BindRole(Of(role), Using($"p-{role}"), At(1), Launch);

        return stream;
    }

    private static void Rebind(TaskStream stream, string role, string profile = "p-other")
        => stream.RebindRole(Of(role), Using(profile), BindingChangeOrigin.Human, At(5), Launch);

    private static void Materialize(TaskStream stream, string role, string session = "conversation-1")
        => stream.RecordRoleMaterialization(new RoleInstance(new RoleId(role), Bound(stream, role), session), At(2));

    private static void Delegate(TaskStream stream)
        => stream.DelegateExecution("Do it.", DelegationReasonCategory.Specialization, "It has the tooling.", 1, "primary-session", At(3));

    private static List<EventEnvelope> Forge(TaskStream stream, DomainEvent payload)
        => [.. stream.Events, new EventEnvelope(new EventId(Guid.NewGuid()), TaskOne, stream.Events.Count + 1, At(90), payload)];

    [Theory]
    [InlineData("worker")]
    [InlineData("reviewer")]
    [InlineData("prover")]
    public void A_role_that_never_materialized_is_rebound_and_nothing_else_changes(string role)
    {
        var stream = NewStream();
        stream.RecordImplementationRevision(new ImplementationFingerprint("tree:1"), At(2));
        var before = stream.State;

        Assert.False(stream.State.HasMaterialized(new RoleId(role)));
        Rebind(stream, role);

        var after = stream.State;
        Assert.Equal(new ProfileId("p-other"), Bound(stream, role));
        Assert.All(before.RoleBindings.Where(b => b.Key.Value != role), b => Assert.Same(b.Value, after.RoleBindings[b.Key]));
        Assert.Equal(before.RoleBindings.Count, after.RoleBindings.Count);
        Assert.Equal(before.ExecutionStrategy, after.ExecutionStrategy);
        Assert.Equal(before.CurrentSemanticRevisionId, after.CurrentSemanticRevisionId);
        Assert.Equal(before.CurrentImplementationRevisionId, after.CurrentImplementationRevisionId);
        Assert.Equal((before.WorkflowState, before.StateReason), (after.WorkflowState, after.StateReason));
    }

    [Fact]
    public void The_earlier_binding_stays_in_the_history_and_replay_reaches_the_same_state()
    {
        var stream = NewStream();
        Rebind(stream, "worker");

        var replayed = TaskStream.Replay(stream.Events, new GuidIdSource());

        Assert.Equal(stream.State, replayed.State);
        Assert.Contains(replayed.Events.Select(e => e.Payload).OfType<RoleBound>(), b => b.Binding.Profile.Id == new ProfileId("p-worker"));
        var change = Assert.Single(replayed.Events.Select(e => e.Payload).OfType<RoleRebound>());
        Assert.Equal((new RoleId("worker"), new ProfileId("p-worker"), new ProfileId("p-other")), (change.Binding.Role.Id, change.PreviousProfile, change.Binding.Profile.Id));
        Assert.Equal(BindingChangeOrigin.Human, change.Origin);
    }

    [Fact]
    public void The_same_profile_with_another_execution_configuration_is_a_replacement()
    {
        var stream = NewStream();

        stream.RebindRole(Of("worker"), Using("p-worker"), BindingChangeOrigin.Human, At(5), new ExecutionConfiguration("pi", "llama/other", null, "fp-2"));

        Assert.Equal("llama/other", stream.State.WorkerBinding!.Execution.Model);
    }

    [Fact]
    public void The_Primary_is_materialized_from_the_start_whether_or_not_it_ran()
    {
        var stream = NewTask();
        stream.BindRole(Of("primary"), Using("p-primary"), At(1), Launch);

        Assert.True(stream.State.HasMaterialized(WellKnownRoles.Primary));
        var refused = Assert.Throws<RoleBindingException>(() => Rebind(stream, "primary"));
        Assert.Equal("Role 'primary' has already materialized for this task and its binding is immutable.", refused.Message);
    }

    [Fact]
    public void Only_the_role_named_primary_is_the_Primary()
    {
        var stream = NewTask();
        stream.BindRole(Of("root"), Using("p-root"), At(1), Launch);

        Assert.Null(stream.State.PrimaryBinding);
        Assert.False(stream.State.HasMaterialized(new RoleId("root")));
    }

    [Fact]
    public void A_binding_cannot_exist_without_its_launch_settings()
    {
        var revision = NewTask().State.CurrentSemanticRevisionId;

        Assert.Throws<ArgumentNullException>(() => new RoleBinding(Of("primary"), Using("p-primary"), revision, null!));
    }

    [Theory]
    [InlineData("worker")]
    [InlineData("reviewer")]
    [InlineData("prover")]
    public void Once_a_conversation_started_as_the_role_its_binding_is_immutable(string role)
    {
        var stream = NewStream();
        Materialize(stream, role);
        var events = stream.Events.Count;

        Assert.True(stream.State.HasMaterialized(new RoleId(role)));
        var refused = Assert.Throws<RoleBindingException>(() => Rebind(stream, role));

        Assert.Contains("has already materialized", refused.Message);
        Assert.Equal(events, stream.Events.Count);
        Assert.Equal(new ProfileId($"p-{role}"), Bound(stream, role));
        Assert.All(new[] { "worker", "reviewer", "prover" }.Where(r => r != role), other => Assert.False(stream.State.HasMaterialized(new RoleId(other))));
    }

    [Fact]
    public void A_history_that_shows_a_delegation_shows_a_materialized_Worker_without_a_recorded_instance()
    {
        var stream = NewStream();
        Delegate(stream);

        Assert.Empty(stream.State.RoleInstances);
        Assert.True(stream.State.HasMaterialized(new RoleId("worker")));
        Assert.Throws<RoleBindingException>(() => Rebind(stream, "worker"));
    }

    [Fact]
    public void A_materialization_changes_nothing_but_the_roles_instances()
    {
        var stream = NewStream();
        var before = stream.State;

        Materialize(stream, "worker", "first");
        Materialize(stream, "worker", "second");

        Assert.Equal(["first", "second"], stream.State.RoleInstances.Select(i => i.Session));
        Assert.Equal("second", stream.State.LatestInstanceOf(new RoleId("worker"))!.Session);
        Assert.Equal(before.CurrentSemanticRevisionId, stream.State.CurrentSemanticRevisionId);
        Assert.Equal((before.WorkflowState, before.StateReason), (stream.State.WorkflowState, stream.State.StateReason));
        Assert.Equal(stream.State, TaskStream.Replay(stream.Events, new GuidIdSource()).State);
    }

    [Fact]
    public void A_materialization_that_does_not_match_the_binding_or_is_repeated_is_refused()
    {
        var stream = NewStream();
        Materialize(stream, "worker");

        Assert.Throws<RoleBindingException>(() => Materialize(stream, "worker"));
        Assert.Throws<RoleBindingException>(() => stream.RecordRoleMaterialization(new RoleInstance(new RoleId("reviewer"), new ProfileId("p-ghost"), "s"), At(3)));
        Assert.Throws<RoleBindingException>(() => stream.RecordRoleMaterialization(new RoleInstance(new RoleId("observer"), new ProfileId("p-ghost"), "s"), At(3)));
        Assert.Throws<ArgumentException>(() => new RoleInstance(new RoleId("worker"), new ProfileId("p-worker"), " "));
    }

    [Fact]
    public void Nothing_is_replaced_for_an_unbound_role_by_an_unchanged_binding_or_by_binding_it_again()
    {
        var stream = NewTask();
        stream.BindRole(Of("worker"), Using("p-worker"), At(1), Launch);

        Assert.Throws<UnboundRoleException>(() => Rebind(stream, "reviewer"));
        Assert.Throws<RoleBindingException>(() => Rebind(stream, "worker", "p-worker"));
        Assert.Throws<RoleBindingException>(() => stream.BindRole(Of("worker"), Using("p-other"), At(2), Launch));
        Assert.Equal(new ProfileId("p-worker"), Bound(stream, "worker"));
    }

    [Fact]
    public void Replay_refuses_a_replacement_nothing_allowed()
    {
        var stream = NewStream();
        var replacement = new RoleBinding(Of("worker"), Using("p-other"), stream.State.CurrentSemanticRevisionId, Launch);
        var origin = BindingChangeOrigin.Human;

        // a plain binding over an existing one, an unknown origin, a wrong account of what is replaced
        Assert.Throws<RoleBindingException>(() => TaskStream.Replay(Forge(stream, new RoleBound(replacement)), new GuidIdSource()));
        Assert.Throws<RoleBindingException>(() => TaskStream.Replay(Forge(stream, new RoleRebound(replacement, new ProfileId("p-worker"), (BindingChangeOrigin)7)), new GuidIdSource()));
        Assert.Throws<RoleBindingException>(() => TaskStream.Replay(Forge(stream, new RoleRebound(replacement, new ProfileId("p-ghost"), origin)), new GuidIdSource()));

        // and one made after the role materialized
        Materialize(stream, "worker");
        Assert.Throws<RoleBindingException>(() => TaskStream.Replay(Forge(stream, new RoleRebound(replacement, new ProfileId("p-worker"), origin)), new GuidIdSource()));
    }
}
