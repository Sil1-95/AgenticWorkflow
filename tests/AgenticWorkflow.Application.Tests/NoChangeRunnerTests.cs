using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Events;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// An unchanged project is a task's result only when the Primary says so explicitly. A turn that simply ends without changing anything is reminded once and then
/// blocks; an explicit conclusion is recorded against the exact state it is about, and that state goes through the same verification, REVIEW, PROVE and ACCEPT as
/// changed work, going stale with the semantics or the project.
/// </summary>
public sealed class NoChangeRunnerTests
{
    private const string Rationale = "Every caller already uses GetFood().";
    private const string Evidence = "Searched src/ and tests/: no occurrence of GetMeal().";

    private static AgentNoChangeSignal Conclusion(NoChangeCategory category = NoChangeCategory.AlreadySatisfied, string rationale = Rationale, string evidence = Evidence)
        => new(category, rationale, evidence);

    private sealed class Rig
    {
        public required DirectHarness H { get; init; }

        public required FakeConversationRuntime Conversations { get; init; }

        public InMemoryConversationStore Store { get; } = new();

        public FakeSignals Signals { get; } = new();

        public FakeBaselineSink Baselines { get; } = new();

        public DirectPathRunner Runner()
            => new(H.Service, H.Runtime, H.Workspace, H.Verifier, options: null, evidence: null, new AgentConversationSupport(Conversations, Store), new AgentClarificationSupport(Signals, Baselines, H.Snapshots, H.UnjudgedTurns), guard: H.Runtime, taskContext: H.TaskContext);

        public Task<DirectRunResult> RunAsync(DirectTaskDefinition? definition = null)
            => Runner().RunAsync(Fixture.TaskOne, definition ?? H.Definition());

        public Task<DirectRunResult> ContinueAsync()
            => Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, H.Definition());

        public async Task<WorkflowTask> LoadAsync() => (await H.Service.LoadAsync(Fixture.TaskOne)).Task;

        public int Events<T>() where T : DomainEvent => H.Store.History(Fixture.TaskOne).Count(e => e.Payload is T);

        public string Prompt(int send) => H.Runtime.Sends[send - 1].Prompt;
    }

    /// <param name="satisfied">Whether the project already is in the state the task asks for before the agent starts.</param>
    private static async Task<Rig> NewRigAsync(
        bool satisfied = true,
        AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired,
        bool review = false,
        bool prove = false)
    {
        var h = await DirectHarness.CreateAsync(
            acceptance: acceptance,
            reviewRequired: review,
            reviewerProfile: review ? "claude-reviewer" : null,
            proveRequired: prove,
            proverProfile: prove ? "claude-prover" : null);

        if (satisfied)
            h.Workspace.RenameToGetFood();

        var rig = new Rig { H = h, Conversations = new FakeConversationRuntime(h.Runtime) };
        rig.Baselines.Observe(h);
        return rig;
    }

    private static DirectTaskDefinition WithoutChecks(DirectHarness h)
    {
        var good = h.Definition();
        return new DirectTaskDefinition(good.WorkspacePath, good.PrimaryProfile, good.Scope, [], good.MaxAgentTurns) { Specification = good.Specification };
    }

    private static void AssertNeverSucceeded(Rig rig, WorkflowTask task)
    {
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Empty(task.Gates);
        Assert.Empty(task.NoChanges);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Empty(rig.H.Verifier.Ran);
        Assert.DoesNotContain(rig.H.Store.History(Fixture.TaskOne), e => e.Payload is WorkflowStateChanged { To: WorkflowState.Completed });
    }

    // ---- silence ---------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AcceptanceRequirement.NotRequired)]
    [InlineData(AcceptanceRequirement.HumanRequired)]
    public async Task Silence_over_an_unchanged_project_is_reminded_once_and_never_completes_or_reaches_ACCEPT_although_every_check_would_pass(AcceptanceRequirement acceptance)
    {
        var rig = await NewRigAsync(acceptance: acceptance);

        var result = await rig.RunAsync(rig.H.Definition(maxTurns: 5));

        Assert.Equal(DirectRunStatus.UnchangedWithoutConclusion, result.Status);
        Assert.StartsWith("no_project_change_observed", result.Reason, StringComparison.Ordinal);
        Assert.Equal(2, rig.H.Runtime.Sends.Count);
        Assert.StartsWith("No project change was observed.", rig.Prompt(2), StringComparison.Ordinal);
        Assert.Contains("report_no_change", rig.Prompt(2), StringComparison.Ordinal);
        Assert.Equal(rig.H.Runtime.Sends[0].Session, rig.H.Runtime.Sends[1].Session);

        var task = await rig.LoadAsync();
        AssertNeverSucceeded(rig, task);
        Assert.True(UnchangedWorkspaceBlock.IsBlockedBy(task));
        Assert.Null(RecoverableContinuation.Find(task));
        Assert.Equal(BlockKind.NoProjectChangeObserved, TaskReadModelProjector.Project(task).Block!.Kind);
    }

    [Fact]
    public async Task An_agent_that_changes_the_project_after_the_reminder_is_judged_on_that_change()
    {
        var rig = await NewRigAsync(satisfied: false);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.Empty(task.NoChanges);
        Assert.Null(task.CurrentNoChange);
        Assert.Single(task.ImplementationRevisions);
        Assert.True(task.HasMaterialImplementation);
    }

    // ---- the explicit conclusion ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(NoChangeCategory.AlreadySatisfied)]
    [InlineData(NoChangeCategory.NoProjectChangeRequired)]
    public async Task An_explicit_conclusion_is_recorded_over_the_exact_state_verified_and_may_complete_a_task_without_acceptance(NoChangeCategory category)
    {
        var rig = await NewRigAsync();
        rig.Signals.RaiseNoChange(1, Conclusion(category));
        var before = await rig.H.CurrentFingerprintAsync();

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Contains("no project change required", result.Reason, StringComparison.Ordinal);
        var task = await rig.LoadAsync();
        var disposition = Assert.Single(task.NoChanges);
        Assert.Same(disposition, task.CurrentNoChange);
        Assert.Equal(category, disposition.Category);
        Assert.Equal(Rationale, disposition.Rationale);
        Assert.Equal(Evidence, disposition.Evidence);
        Assert.Equal(new ProfileId(DirectHarness.ProfileName), disposition.PrimaryProfile);
        Assert.Equal(task.CurrentSemanticRevisionId, disposition.SemanticRevisionId);
        Assert.Equal(task.CurrentImplementationRevisionId, disposition.ImplementationRevisionId);
        Assert.Equal(before, task.CurrentImplementationRevision!.Fingerprint);
        Assert.False(task.HasMaterialImplementation);
        Assert.Equal(1, rig.Events<NoChangeReported>());
        Assert.Equal(0, rig.Events<ImplementationRevisionRecorded>());
        Assert.Equal(["tests"], rig.H.Verifier.Ran);                       // the configured checks ran over that state
        Assert.Equal(VerificationOutcome.Passed, task.CurrentVerification!.Outcome);
    }

    [Fact]
    public async Task The_conclusion_given_in_answer_to_the_reminder_counts_and_human_ACCEPT_says_what_it_is_accepting()
    {
        var rig = await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired);
        rig.Signals.RaiseNoChange(2, Conclusion());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(task.CurrentImplementationRevisionId, task.PendingGate!.ImplementationRevisionId);

        var view = TaskReadModelProjector.Project(task).Implementation.Latest!.NoChange!;
        Assert.Equal(NoChangeCategory.AlreadySatisfied, view.Category);
        Assert.Equal(Rationale, view.Rationale);
        Assert.Equal(Evidence, view.Evidence);
        Assert.Contains("\"already_satisfied\"", TaskReadModelJson.Serialize(TaskReadModelProjector.Project(task)), StringComparison.Ordinal);

        await new AcceptGateService(rig.H.Service, rig.H.Workspace).AcceptAsync(Fixture.TaskOne, task.PendingGate.Id, @"C:\fixture");
        Assert.Equal(WorkflowState.Completed, (await rig.LoadAsync()).WorkflowState);
    }

    [Theory]
    [InlineData("", Evidence)]
    [InlineData(Rationale, "   ")]
    [InlineData(Rationale, null)]
    public async Task A_conclusion_without_a_rationale_or_evidence_is_not_recorded_and_the_reminder_says_why(string rationale, string? evidence)
    {
        var rig = await NewRigAsync();
        rig.Signals.RaiseNoChange(1, Conclusion(rationale: rationale, evidence: evidence!));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.UnchangedWithoutConclusion, result.Status);
        Assert.Contains("was not recorded", rig.Prompt(2), StringComparison.Ordinal);
        AssertNeverSucceeded(rig, await rig.LoadAsync());
    }

    [Fact]
    public async Task Oversized_evidence_and_an_unknown_category_are_refused()
    {
        var rig = await NewRigAsync();
        rig.Signals.RaiseNoChange(1, Conclusion(evidence: new string('x', NoChangeDisposition.MaxEvidenceLength + 1)));
        rig.Signals.RaiseNoChange(2, Conclusion((NoChangeCategory)99));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.UnchangedWithoutConclusion, result.Status);
        AssertNeverSucceeded(rig, await rig.LoadAsync());
    }

    [Fact]
    public async Task Two_conclusions_in_one_turn_record_nothing()
    {
        var rig = await NewRigAsync();
        rig.Signals.RaiseNoChange(1, Conclusion(), Conclusion(NoChangeCategory.NoProjectChangeRequired));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("no_change_conflict", result.Reason, StringComparison.Ordinal);
        Assert.Empty((await rig.LoadAsync()).NoChanges);
    }

    [Fact]
    public async Task A_conclusion_over_a_changed_project_is_refused_and_the_change_is_judged_as_work()
    {
        var rig = await NewRigAsync(satisfied: false);
        rig.H.Runtime.Enqueue(rig.H.Renames());
        rig.Signals.RaiseNoChange(1, Conclusion());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Contains(result.Notes, n => n.Contains("no-change conclusion was not recorded", StringComparison.Ordinal));
        var task = await rig.LoadAsync();
        Assert.Empty(task.NoChanges);
        Assert.True(task.HasMaterialImplementation);
    }

    [Fact]
    public async Task A_project_returned_to_where_the_task_began_may_be_concluded_unchanged()
    {
        var rig = await NewRigAsync();
        var original = rig.H.Workspace.Files["tests/GreetingTests.cs"];
        rig.H.Runtime.Enqueue(
            new TurnScript(() => rig.H.Workspace.Files["tests/GreetingTests.cs"] = original + "\n// an experiment"),
            new TurnScript(() => rig.H.Workspace.Files["tests/GreetingTests.cs"] = original));
        rig.H.Verifier.Override = _ => rig.H.Workspace.Files["tests/GreetingTests.cs"] == original
            ? new CheckExecution(0, false, TimeSpan.FromMilliseconds(1), "ok", string.Empty)
            : new CheckExecution(1, false, TimeSpan.FromMilliseconds(1), "broken", string.Empty);
        rig.Signals.RaiseNoChange(2, Conclusion());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.NotNull(task.CurrentNoChange);
        Assert.True(task.HasMaterialImplementation);                      // the earlier attempt stays in the history
        Assert.Equal(2, task.ImplementationRevisions.Length);
    }

    [Fact]
    public async Task Failing_verification_applies_to_the_concluded_state_and_nothing_completes()
    {
        var rig = await NewRigAsync(satisfied: false);
        rig.Signals.RaiseNoChange(1, Conclusion());                       // wrong: the rename is not there

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.VerificationUnresolved, result.Status);
        Assert.StartsWith("Controller verification failed", rig.Prompt(2), StringComparison.Ordinal);
        var task = await rig.LoadAsync();
        Assert.NotNull(task.CurrentNoChange);
        Assert.Equal(VerificationOutcome.Failed, task.CurrentVerification!.Outcome);
        Assert.NotEqual(WorkflowState.Completed, task.WorkflowState);
    }

    [Fact]
    public async Task With_no_configured_check_verification_stays_unavailable_and_only_the_human_can_accept_the_conclusion()
    {
        var rig = await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired);
        rig.Signals.RaiseNoChange(1, Conclusion());

        var result = await rig.RunAsync(WithoutChecks(rig.H));

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(VerificationOutcome.Unavailable, task.CurrentVerification!.Outcome);
        Assert.NotEqual(WorkflowState.Completed, task.WorkflowState);
    }

    // ---- currentness --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task New_semantics_make_the_conclusion_history_and_unchanged_silence_under_them_does_not_count()
    {
        var rig = await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired);
        rig.Signals.RaiseNoChange(1, Conclusion());
        var first = await rig.RunAsync();
        await rig.H.Service.RequestChangesAsync(first.Task!, first.Task!.Task.PendingGate!.Id, "Also document GetFood().");

        Assert.Null((await rig.LoadAsync()).CurrentNoChange);

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.UnchangedWithoutConclusion, result.Status);
        var task = await rig.LoadAsync();
        Assert.Single(task.NoChanges);
        Assert.Null(task.CurrentNoChange);
        Assert.Single(task.Gates);
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
    }

    [Fact]
    public async Task A_changed_project_makes_the_conclusion_stale_and_its_ACCEPT_gate_cannot_be_accepted()
    {
        var rig = await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired);
        rig.Signals.RaiseNoChange(1, Conclusion());
        var first = await rig.RunAsync();
        rig.H.Rework();

        var refused = await Assert.ThrowsAsync<GateRefusedException>(
            () => new AcceptGateService(rig.H.Service, rig.H.Workspace).AcceptAsync(Fixture.TaskOne, first.Task!.Task.PendingGate!.Id, @"C:\fixture"));

        Assert.Equal(GateRefusal.WorkspaceChanged, refused.Reason);

        // and once a changed state is recorded, the conclusion is no longer the current one
        await rig.H.Service.RequestChangesAsync(first.Task!, first.Task!.Task.PendingGate!.Id, "Keep the change.");
        rig.H.Runtime.Enqueue(rig.H.Reworks());
        await rig.ContinueAsync();

        var task = await rig.LoadAsync();
        Assert.Null(task.CurrentNoChange);
        Assert.False(TaskReadModelProjector.Project(task).Implementation.Revisions[0].IsLatest);
        Assert.Null(TaskReadModelProjector.Project(task).Implementation.Latest!.NoChange);
    }

    [Fact]
    public async Task A_restarted_controller_replays_the_same_conclusion_and_currentness()
    {
        var rig = await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired);
        rig.Signals.RaiseNoChange(1, Conclusion());
        await rig.RunAsync();
        var live = await rig.LoadAsync();

        var replayed = (await Fixture.NewService(rig.H.Store).LoadAsync(Fixture.TaskOne)).Task;

        Assert.Equal(live.CurrentNoChange, replayed.CurrentNoChange);
        Assert.NotNull(replayed.CurrentNoChange);
        Assert.Equal(live, replayed);
    }

    // ---- REVIEW and PROVE ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_reviewer_is_given_the_conclusion_and_may_challenge_it()
    {
        var rig = await NewRigAsync(review: true);
        rig.Signals.RaiseNoChange(1, Conclusion());
        rig.Signals.RaiseReview(1, new AgentReviewSubmission("CHANGES_REQUIRED", "The documentation still names GetMeal().", [new AgentReviewFinding("Stale documentation", "The outcome does not hold.", "Readers are misled.", "Update it.", null)], null));
        rig.Signals.RaiseReview(2, new AgentReviewSubmission("PASS", "Done.", [], null));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Reworks(), DirectHarness.DoesNothing());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Contains("No project change required", rig.Prompt(2), StringComparison.Ordinal);
        Assert.Contains(Evidence, rig.Prompt(2), StringComparison.Ordinal);
        var task = await rig.LoadAsync();
        Assert.Equal(2, task.Reviews.Length);
        Assert.Null(task.CurrentNoChange);
        Assert.Single(task.NoChanges);
    }

    [Fact]
    public async Task A_conclusion_does_not_suppress_a_required_proof_and_the_prover_judges_the_unchanged_state()
    {
        var rig = await NewRigAsync(prove: true);
        rig.Signals.RaiseProveRequest(1, new AgentProveRequestSignal(
            "Callers must compile.",
            [new AgentProofClaim("c1", "No caller of GetMeal() is left.", [new AgentProofEvidenceRequirement("verification", DirectHarness.TestsCheck.Value)], "The suite passes.")]));
        rig.Signals.RaiseNoChange(2, Conclusion());
        rig.Signals.RaiseProof(1, new AgentProofSubmission("Holds.", [new AgentProofClaimResult("c1", "pass", [$"verification:{DirectHarness.TestsCheck.Value}"], "Established.")]));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Equal([true, false, false], rig.H.Runtime.LockedSends);
        Assert.Contains(Evidence, rig.Prompt(3), StringComparison.Ordinal);
        var task = await rig.LoadAsync();
        Assert.True(task.HasCurrentProofPass);
        Assert.Equal(task.CurrentNoChange!.ImplementationRevisionId, task.Proofs[0].ImplementationRevisionId);
    }

    [Fact]
    public async Task A_conclusion_cannot_precede_the_Proof_Contract()
    {
        var rig = await NewRigAsync(prove: true);
        rig.Signals.RaiseNoChange(1, Conclusion());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ProofContractMissing, result.Status);
        Assert.Empty((await rig.LoadAsync()).NoChanges);
    }
}
