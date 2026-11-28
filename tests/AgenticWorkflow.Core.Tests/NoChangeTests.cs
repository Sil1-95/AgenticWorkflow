using AgenticWorkflow.Core.Proofs;
using static AgenticWorkflow.Core.Tests.Fixture;

namespace AgenticWorkflow.Core.Tests;

/// <summary>
/// An explicit no-change conclusion is the bound Primary's, reached on a task whose work is its own, over the one implementation revision that names the unchanged
/// state. It stands for no changed work, goes through verification and the gates like any state, is current only while that revision and its semantics are, and a
/// history that claims it otherwise does not replay.
/// </summary>
public sealed class NoChangeTests
{
    private const string Session = "primary-conversation";

    private static TaskStream NewStream(bool prove = false, bool what = false, AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired, ExecutionStrategy strategy = ExecutionStrategy.Adaptive)
    {
        var stream = TaskStream.Create(TaskOne, "Add retry to the importer", CompletionBoundary.WorkingTree, T0, new SequentialIdSource(), acceptance, what, false, false, prove, strategy: strategy);
        stream.BindRole(Role("primary", "code_edit"), Profile("p-impl", "code_edit"), At(1), Launch);
        stream.RecordRoleMaterialization(new RoleInstance(new RoleId("primary"), new ProfileId("p-impl"), Session), At(1));
        return stream;
    }

    private static NoChangeDisposition Conclude(TaskStream stream, int at = 2, string fingerprint = "tree:1", string session = Session, string evidence = "Importer.cs already retries.")
        => stream.ReportNoChange(NoChangeCategory.AlreadySatisfied, "Retry is already there.", evidence, 1, session, new ImplementationFingerprint(fingerprint), At(at));

    private static void Verify(TaskStream stream, int at, VerificationOutcome outcome = VerificationOutcome.Passed)
        => stream.RecordVerification(stream.State.CurrentImplementationRevisionId!.Value, [new VerificationCheckResult(new VerificationCheckId("t"), outcome, "ok", 0)], At(at));

    [Fact]
    public void A_conclusion_names_the_unchanged_state_is_current_and_stands_for_no_changed_work()
    {
        var stream = NewStream();

        var disposition = Conclude(stream);

        Assert.Same(disposition, stream.State.CurrentNoChange);
        Assert.Equal(stream.State.CurrentImplementationRevisionId, disposition.ImplementationRevisionId);
        Assert.Equal(stream.State.CurrentSemanticRevisionId, disposition.SemanticRevisionId);
        Assert.False(stream.State.HasMaterialImplementation);
        Assert.True(stream.State.IsImplementationCurrent);
        Assert.Null(stream.State.CurrentVerification);
    }

    [Fact]
    public void Ordinary_implementation_is_material_and_carries_no_conclusion()
    {
        var stream = NewStream();

        stream.RecordImplementationRevision(new ImplementationFingerprint("tree:2"), At(2));

        Assert.True(stream.State.HasMaterialImplementation);
        Assert.Null(stream.State.CurrentNoChange);
        Assert.Empty(stream.State.NoChanges);
    }

    [Fact]
    public void It_verifies_nothing_a_task_completes_only_over_a_passing_verification_of_the_concluded_state()
    {
        var stream = NewStream();
        Conclude(stream);

        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.CompleteVerified(At(3)));

        Verify(stream, 4, VerificationOutcome.Failed);
        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.CompleteVerified(At(5)));

        Verify(stream, 6);
        stream.CompleteVerified(At(7));
        Assert.Equal(WorkflowState.Completed, stream.State.WorkflowState);
    }

    [Fact]
    public void New_semantics_or_a_new_state_make_it_history()
    {
        var superseded = NewStream();
        Conclude(superseded);
        superseded.CreateSemanticRevision(SemanticChangeKind.RequirementChange, "Also retry on 429.", At(3));

        Assert.Null(superseded.State.CurrentNoChange);
        Assert.Single(superseded.State.NoChanges);

        var changed = NewStream();
        Conclude(changed);
        changed.RecordImplementationRevision(new ImplementationFingerprint("tree:2"), At(3));

        Assert.Null(changed.State.CurrentNoChange);
        Assert.Single(changed.State.NoChanges);
    }

    [Fact]
    public void Under_new_semantics_only_the_state_the_earlier_work_left_may_be_concluded_unchanged()
    {
        var stream = NewStream();
        stream.RecordImplementationRevision(new ImplementationFingerprint("tree:2"), At(2));
        stream.CreateSemanticRevision(SemanticChangeKind.RequirementChange, "Also retry on 429.", At(3));

        var refused = Assert.Throws<InvalidNoChangeException>(() => Conclude(stream, 4, "tree:3"));
        Assert.Contains("implementation, not a no-change conclusion", refused.Message);

        Conclude(stream, 4, "tree:2");
        Assert.NotNull(stream.State.CurrentNoChange);
        Assert.True(stream.State.HasMaterialImplementation);
    }

    [Theory]
    [InlineData("what")]
    [InlineData("contract")]
    [InlineData("delegated")]
    [InlineData("forced")]
    [InlineData("conversation")]
    [InlineData("blocked")]
    public void It_is_refused_wherever_the_work_is_not_the_Primarys_to_conclude(string obstacle)
    {
        var stream = NewStream(
            prove: obstacle == "contract",
            what: obstacle == "what",
            strategy: obstacle == "forced" ? ExecutionStrategy.DelegateExecution : ExecutionStrategy.Adaptive);

        if (obstacle == "delegated")
        {
            stream.BindRole(Role("worker", "code_edit"), Profile("p-worker", "code_edit"), At(1), Launch);
            stream.DelegateExecution("Do the work.", DelegationReasonCategory.Specialization, "The Worker has the tooling.", 1, Session, At(1));
        }

        if (obstacle == "blocked")
            stream.ChangeWorkflowState(WorkflowState.Blocked, "Waiting.", At(1));

        Assert.ThrowsAny<DomainException>(() => Conclude(stream, session: obstacle == "conversation" ? "an-unrecorded-conversation" : Session));
        Assert.Empty(stream.State.NoChanges);
        Assert.Empty(stream.State.ImplementationRevisions);
    }

    [Fact]
    public void Under_forced_delegation_the_Primary_may_conclude_once_a_Worker_handed_the_work_back()
    {
        var stream = NewStream(strategy: ExecutionStrategy.DelegateExecution);
        stream.BindRole(Role("worker", "code_edit"), Profile("p-worker", "code_edit"), At(1), Launch);
        stream.DelegateExecution("Do the work.", DelegationReasonCategory.UserForced, "The task requires delegated execution.", 1, Session, At(1));
        stream.ReturnExecution("Nothing to change.", 1, "worker-conversation", At(2));

        Conclude(stream, 3);

        Assert.NotNull(stream.State.CurrentNoChange);
    }

    [Fact]
    public void Where_PROVE_is_required_the_contract_comes_first_and_the_concluded_state_is_what_is_proved()
    {
        var stream = NewStream(prove: true);
        stream.RecordProofContract(new ProofContractId(Guid.NewGuid()), "The claim matters.", [new ProofClaim("c1", "Retry holds.", [ProofEvidenceRequirement.Verification("t")], "The test passes.")], 1, Session, At(2));

        Conclude(stream, 3);
        Verify(stream, 4);

        Assert.True(stream.State.IsProveDue);
        Assert.False(stream.State.IsProveSatisfied);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_evidence_is_refused(string evidence)
    {
        var stream = NewStream();

        Assert.ThrowsAny<ArgumentException>(() => Conclude(stream, evidence: evidence));
        Assert.Empty(stream.State.ImplementationRevisions);
    }

    [Fact]
    public void Oversized_text_is_refused_by_the_same_bounds_a_runtime_can_ask_about()
    {
        var evidence = new string('x', NoChangeDisposition.MaxEvidenceLength + 1);

        Assert.NotNull(NoChangeDisposition.TextProblem("Because.", evidence));
        Assert.Null(NoChangeDisposition.TextProblem("Because.", "Seen."));
        Assert.ThrowsAny<ArgumentException>(() => Conclude(NewStream(), evidence: evidence));
    }

    [Fact]
    public void A_concluded_history_replays_to_exactly_the_live_state_and_a_second_use_of_its_revision_does_not()
    {
        var stream = NewStream();
        Conclude(stream);
        Verify(stream, 3);

        Assert.Equal(stream.State, TaskStream.Replay(stream.Events, new GuidIdSource()).State);

        var reported = stream.Events.Single(e => e.Payload is NoChangeReported);
        List<EventEnvelope> twice = [.. stream.Events, Retarget(reported, sequence: stream.Events.Count + 1, id: new EventId(Guid.NewGuid()))];
        Assert.ThrowsAny<DomainException>(() => TaskStream.Replay(twice, new GuidIdSource()));
    }
}
