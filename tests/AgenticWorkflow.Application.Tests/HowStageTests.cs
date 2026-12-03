using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Events;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// The HOW stage at the controller: a typed signal from the agent, on a task that has the stage, puts a durable HOW gate in front of the person before anything is
/// implemented; approval or a request for changes is recorded once with a new semantic revision; the same native conversation is resumed; the WHAT it is designed
/// against always comes first; and the stop-before-implementation invariant holds whatever the agent does.
/// </summary>
public sealed class HowStageTests
{
    private const string Alias = "Keep a forwarding alias?";
    private const string HardRename = "Hard rename, with no alias?";

    private static AgentWhatSignal What() => WhatFixtures.Signal();

    private static AgentHowSignal How(string choice = HowFixtures.DefaultChoice) => HowFixtures.Signal(choice);

    private sealed class Rig
    {
        public required DirectHarness H { get; init; }

        public required FakeConversationRuntime Conversations { get; init; }

        public required InMemoryConversationStore Store { get; init; }

        public FakeSignals Signals { get; } = new();

        public FakeBaselineSink Baselines { get; } = new();

        public ImplementationState Baseline => Baselines.Saved[^1].Baseline;

        public DirectPathRunner Runner(DirectRunOptions? options = null)
            => new(H.Service, H.Runtime, H.Workspace, H.Verifier, options, evidence: null, new AgentConversationSupport(Conversations, Store), new AgentClarificationSupport(Signals, Baselines, H.Snapshots, H.UnjudgedTurns), guard: H.Runtime, taskContext: H.TaskContext);

        public Task<DirectRunResult> RunAsync(int maxTurns = 3) => Runner().RunAsync(Fixture.TaskOne, H.Definition(maxTurns));

        public Task<DirectRunResult> ContinueAsync(int maxTurns = 3) => Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, H.Definition(maxTurns), Baseline);

        public async Task<DirectRunResult> RetryAsync()
        {
            await new ContinuationRecoveryService(H.Service).ResumeAsync(Fixture.TaskOne);
            return await Runner().RecoverHumanInputAsync(Fixture.TaskOne, H.Definition(), Baseline);
        }

        /// <summary>The WHAT is proposed in the first turn (signal call 1) and approved. The next stretch begins at signal call 2.</summary>
        public async Task<Gate> ApproveWhatAsync()
        {
            Signals.RaiseWhat(1, What());
            H.Runtime.Enqueue(DirectHarness.DoesNothing());
            var proposed = await RunAsync();
            var gate = proposed.Task!.Task.PendingGate!;
            await H.Whats.ApproveAsync(Fixture.TaskOne, gate.Id, DirectHarness.WorkspacePath);

            return gate;
        }

        /// <summary>Approves the HOW gate <paramref name="gate"/> against the project files.</summary>
        public Task<GateOutcome> ApproveHowAsync(GateId gate) => H.Hows.ApproveAsync(Fixture.TaskOne, gate, DirectHarness.WorkspacePath);

        public HowService Hows => H.Hows;

        public AcceptGateService Gates => new(H.Service, H.Workspace);

        public async Task<WorkflowTask> LoadAsync() => (await H.Service.LoadAsync(Fixture.TaskOne)).Task;

        public int Events<T>() where T : DomainEvent => H.Store.History(Fixture.TaskOne).Count(e => e.Payload is T);

        public string PromptOf(DirectRunResult result) => Assert.Single(H.Runtime.Sends, s => s.Session == result.Session!.Value).Prompt;
    }

    private static async Task<Rig> NewRigAsync(AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired, bool howRequired = false, bool whatRequired = false)
    {
        var h = await DirectHarness.CreateAsync(acceptance: acceptance, whatRequired: whatRequired, howRequired: howRequired);
        WhatFixtures.Seed(h.Workspace);
        HowFixtures.Write(h.Workspace);
        var rig = new Rig { H = h, Conversations = new FakeConversationRuntime(h.Runtime), Store = new InMemoryConversationStore() };
        rig.Baselines.Observe(h);
        return rig;
    }

    /// <summary>The WHAT approved, then the agent proposes the HOW in its next turn (changing no implementation) and stops. The next stretch begins at signal call 3.</summary>
    private static async Task<(Rig Rig, DirectRunResult Proposed, Gate Gate)> ProposedAsync(AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired)
    {
        var rig = await NewRigAsync(acceptance, whatRequired: true, howRequired: true);
        await rig.ApproveWhatAsync();
        rig.Signals.RaiseHow(2, How());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var proposed = await rig.ContinueAsync();

        return (rig, proposed, proposed.Task!.Task.PendingGate!);
    }

    // ---- the signal ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_valid_proposal_opens_a_durable_HOW_gate_bound_to_the_approved_WHAT_and_records_nothing_as_implemented()
    {
        var (rig, proposed, gate) = await ProposedAsync(AcceptanceRequirement.HumanRequired);

        Assert.Equal(DirectRunStatus.AwaitingHow, proposed.Status);

        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.AwaitingHuman, task.WorkflowState);
        Assert.Equal(GateType.How, gate.Type);
        Assert.Equal(task.ApprovedWhatBasis, gate.How!.Artifacts.Basis.What);
        Assert.Equal(gate.SemanticRevisionId, gate.How.Artifacts.Basis.Intent);
        Assert.Equal(HowFixtures.Design, gate.How.Artifacts.Designs.Single().Path);
        Assert.Equal(HowFixtures.DefaultChoice, Assert.Single(gate.How.Surface.Decisions).Choice);
        Assert.Equal(1, gate.How.Turn);
        Assert.Equal(task.CurrentSemanticRevisionId, gate.SemanticRevisionId);   // the revision that includes the approved WHAT
        Assert.Null(gate.What);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Null(task.CurrentVerification);
        Assert.Equal([GateType.What, GateType.How], task.Gates.Select(g => g.Type));   // no ACCEPT gate, even though acceptance is required
        Assert.Empty(rig.H.Verifier.Ran);
        Assert.Equal(2, rig.Events<GateOpened>());
    }

    [Fact]
    public async Task A_task_that_requires_both_asks_for_the_WHAT_first_and_leaves_the_design_until_it_is_approved()
    {
        var rig = await NewRigAsync(whatRequired: true, howRequired: true);
        rig.Signals.RaiseHow(1, How());      // proposed before the WHAT: not recorded
        rig.Signals.RaiseWhat(2, What());    // proposed after the reminder
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingWhat, result.Status);
        var task = await rig.LoadAsync();
        Assert.True(task.HowRequired);
        Assert.True(task.WhatRequired);
        Assert.False(task.WhatSatisfied);
        Assert.Equal(GateType.What, Assert.Single(task.Gates).Type);
        Assert.Null(task.LatestHowGate);
        var first = rig.H.Runtime.Sends[0].Prompt;
        Assert.Contains(AgentWhatSignal.ToolName, first, StringComparison.Ordinal);
        Assert.Contains("Do not write or propose it yet", first, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_baseline_is_kept_before_the_gate_exists_for_exactly_the_session_and_turn_that_finished()
    {
        var (rig, proposed, gate) = await ProposedAsync();

        var call = rig.Signals.HowCalls[^1];
        Assert.Equal(proposed.Session, call.Session);
        Assert.Equal(1, call.Turn.Value);

        var saved = rig.Baselines.Saved[^1];
        Assert.Equal(gate.Id, saved.Gate);
        Assert.Equal(1, saved.GatesAtSave);       // only the WHAT gate existed
        Assert.Contains(rig.H.Runtime.Stops, s => s == proposed.Session);
        Assert.Equal(2, rig.H.Runtime.Sends.Count);
    }

    [Fact]
    public async Task Two_proposals_and_an_unkeepable_baseline_record_nothing()
    {
        var two = await NewRigAsync(whatRequired: true, howRequired: true);
        await two.ApproveWhatAsync();
        two.Signals.RaiseHow(2, How(Alias), How(HardRename));
        two.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var conflict = await two.ContinueAsync();
        Assert.Equal(DirectRunStatus.ExecutionFailure, conflict.Status);
        Assert.StartsWith("how_conflict", conflict.Reason, StringComparison.Ordinal);
        Assert.Null((await two.LoadAsync()).LatestHowGate);

        var unkept = await NewRigAsync(whatRequired: true, howRequired: true);
        await unkept.ApproveWhatAsync();
        unkept.Baselines.Fail = new IOException("disk full");
        unkept.Signals.RaiseHow(2, How());
        unkept.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var failed = await unkept.ContinueAsync();
        Assert.Equal(DirectRunStatus.ExecutionFailure, failed.Status);
        Assert.StartsWith("how_baseline_unavailable", failed.Reason, StringComparison.Ordinal);
        Assert.Null((await unkept.LoadAsync()).LatestHowGate);
    }

    public static TheoryData<AgentHowSignal> InvalidProposals() => new()
    {
        How(" "),
        How(new string('x', DecisionSurface.MaxChoiceLength + 1)),
        new AgentHowSignal([], new string('s', DecisionSurface.MaxSummaryLength + 1), [new AgentSurfaceDecision(Alias, HowFixtures.Design)]),
        new AgentHowSignal([], null, []),
        new AgentHowSignal([], null, [new AgentSurfaceDecision(Alias, $"{WhatFixtures.Change}/tasks.md")]),
        new AgentHowSignal([], null, [new AgentSurfaceDecision(Alias, WhatFixtures.Delta)]),
        HowFixtures.Signal(baseDesigns: HowFixtures.CurrentDesign),   // no such file
        HowFixtures.Signal(baseDesigns: WhatFixtures.CurrentSpec),    // not a design
        HowFixtures.Signal(baseDesigns: "src/Greeting.cs"),
    };

    [Theory]
    [MemberData(nameof(InvalidProposals))]
    public async Task A_proposal_that_cannot_be_offered_records_nothing(AgentHowSignal invalid)
    {
        var rig = await NewRigAsync(whatRequired: true, howRequired: true);
        await rig.ApproveWhatAsync();
        rig.Signals.RaiseHow(2, invalid);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var saved = rig.Baselines.Saved.Count;

        var result = await rig.ContinueAsync(maxTurns: 1);

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("how_invalid", result.Reason, StringComparison.Ordinal);
        Assert.Null((await rig.LoadAsync()).LatestHowGate);
        Assert.Equal(saved, rig.Baselines.Saved.Count);
    }

    [Fact]
    public async Task A_proposal_that_could_not_be_offered_is_repaired_in_a_later_turn_of_the_same_conversation()
    {
        var rig = await NewRigAsync(whatRequired: true, howRequired: true);
        await rig.ApproveWhatAsync();
        rig.H.Workspace.Files.Remove(HowFixtures.Design);
        rig.Signals.RaiseHow(2, How());
        rig.Signals.RaiseHow(3, How());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), new TurnScript(() => HowFixtures.Write(rig.H.Workspace)));

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.AwaitingHow, result.Status);
        var repair = rig.H.Runtime.Sends[^1].Prompt;
        Assert.Contains("Your HOW proposal was not recorded", repair, StringComparison.Ordinal);
        Assert.Contains("design.md", repair, StringComparison.Ordinal);
        Assert.Equal(2, result.Task!.Task.PendingGate!.How!.Turn);
    }

    [Fact]
    public async Task Signals_of_different_kinds_in_one_turn_fail_safely_and_record_nothing()
    {
        var questionAndHow = await NewRigAsync(whatRequired: true, howRequired: true);
        await questionAndHow.ApproveWhatAsync();
        questionAndHow.Signals.Raise(2, new AgentClarificationSignal("Which dessert?", "Not in the repo."));
        questionAndHow.Signals.RaiseHow(2, How());
        questionAndHow.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var failedQuestion = await questionAndHow.ContinueAsync();

        var whatAndHow = await NewRigAsync(whatRequired: true, howRequired: true);
        whatAndHow.Signals.RaiseWhat(1, What());
        whatAndHow.Signals.RaiseHow(1, How());
        whatAndHow.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var failedWhat = await whatAndHow.RunAsync();

        foreach (var (rig, result, gates) in new[] { (questionAndHow, failedQuestion, 1), (whatAndHow, failedWhat, 0) })
        {
            Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
            Assert.StartsWith("signal_conflict", result.Reason, StringComparison.Ordinal);
            Assert.Equal(gates, (await rig.LoadAsync()).Gates.Length);
        }
    }

    // ---- the stage cannot be skipped ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_proposal_made_after_the_implementation_changed_is_a_HOW_stage_violation_and_is_not_recorded()
    {
        var rig = await NewRigAsync(whatRequired: true, howRequired: true);
        await rig.ApproveWhatAsync();
        rig.Signals.RaiseHow(2, How());
        rig.H.Runtime.Enqueue(new TurnScript(() => rig.H.Workspace.Files["src/Notes.cs"] = "// started anyway"));

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.HowStageViolation, result.Status);
        Assert.StartsWith("work_before_how_approval", result.Reason, StringComparison.Ordinal);
        var task = await rig.LoadAsync();
        Assert.Null(task.LatestHowGate);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.True(HowStageBlock.IsBlockedBy(task));
        Assert.False(WhatStageBlock.IsBlockedBy(task));   // a distinct violation
        Assert.Empty(rig.H.Verifier.Ran);
    }

    [Fact]
    public async Task Work_done_between_the_WHAT_approval_and_the_HOW_proposal_is_a_HOW_stage_violation()
    {
        var rig = await NewRigAsync(whatRequired: true, howRequired: true);
        await rig.ApproveWhatAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames());   // implements instead of proposing the HOW

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.HowStageViolation, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.True(HowStageBlock.IsBlockedBy(task));
        Assert.Empty(task.ImplementationRevisions);
        Assert.Null(task.CurrentVerification);
        Assert.Empty(rig.H.Verifier.Ran);
    }

    [Fact]
    public async Task A_required_stage_reminds_an_agent_that_finished_without_proposing_and_a_stage_never_proposed_is_a_violation()
    {
        var reminded = await NewRigAsync(whatRequired: true, howRequired: true);
        await reminded.ApproveWhatAsync();
        reminded.Signals.RaiseHow(3, How());   // nothing in the first turn of the design; proposed after the reminder
        reminded.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var result = await reminded.ContinueAsync();

        Assert.Equal(DirectRunStatus.AwaitingHow, result.Status);
        var reminder = reminded.H.Runtime.Sends[^1].Prompt;
        Assert.Contains("You finished without proposing the HOW", reminder, StringComparison.Ordinal);
        Assert.Contains(AgentHowSignal.ToolName, reminder, StringComparison.Ordinal);
        Assert.Contains($"Change no file outside `{WhatFixtures.Change}/`", reminder, StringComparison.Ordinal);

        var never = await NewRigAsync(whatRequired: true, howRequired: true);
        await never.ApproveWhatAsync();
        never.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var violated = await never.ContinueAsync(maxTurns: 2);

        Assert.Equal(DirectRunStatus.HowStageViolation, violated.Status);
        Assert.StartsWith("how_not_proposed", violated.Reason, StringComparison.Ordinal);
        Assert.True(HowStageBlock.IsBlockedBy(await never.LoadAsync()));
    }

    [Fact]
    public async Task A_required_stage_is_rejected_up_front_when_the_runtime_cannot_receive_a_proposal()
    {
        var fresh = await NewRigAsync(whatRequired: true, howRequired: true);
        fresh.Signals.Supported = false;

        var atStart = await fresh.RunAsync();

        Assert.Equal(DirectRunStatus.Rejected, atStart.Status);
        Assert.StartsWith("what_unavailable", atStart.Reason, StringComparison.Ordinal);   // the first approval it would need
        Assert.Empty(fresh.H.Runtime.Starts);

        var later = await NewRigAsync(whatRequired: true, howRequired: true);
        await later.ApproveWhatAsync();
        later.Signals.Supported = false;
        var sessions = later.H.Runtime.Starts.Count;

        var atDesign = await later.ContinueAsync();

        Assert.Equal(DirectRunStatus.Rejected, atDesign.Status);
        Assert.StartsWith("how_unavailable", atDesign.Reason, StringComparison.Ordinal);
        Assert.Equal(sessions, later.H.Runtime.Starts.Count);
    }

    [Fact]
    public async Task A_stage_is_written_as_a_design_file_when_the_task_has_it_and_otherwise_only_offered_as_a_report()
    {
        var required = await NewRigAsync(whatRequired: true, howRequired: true);
        await required.ApproveWhatAsync();
        required.Signals.RaiseHow(2, How());
        required.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await required.ContinueAsync();

        var optional = await NewRigAsync();
        optional.H.Runtime.Enqueue(optional.H.Renames());
        await optional.RunAsync();

        var withheld = await NewRigAsync();
        withheld.Signals.Supported = false;
        withheld.H.Runtime.Enqueue(withheld.H.Renames());
        await withheld.RunAsync();

        var requiredPrompt = required.H.Runtime.Sends[^1].Prompt;
        Assert.Contains($"{WhatFixtures.Change}/specs/<capability>/design.md", requiredPrompt, StringComparison.Ordinal);
        Assert.Contains(AgentHowSignal.ToolName, requiredPrompt, StringComparison.Ordinal);

        var optionalPrompt = optional.H.Runtime.Sends[0].Prompt;
        Assert.Contains("stage \"how\"", optionalPrompt, StringComparison.Ordinal);
        Assert.Contains("materially different approaches", optionalPrompt, StringComparison.Ordinal);
        Assert.Contains("Do not use it merely because the task is difficult", optionalPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain(AgentHowSignal.ToolName, optionalPrompt, StringComparison.Ordinal);

        Assert.DoesNotContain("stage \"how\"", withheld.H.Runtime.Sends[0].Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(AgentHowSignal.ToolName, withheld.H.Runtime.Sends[0].Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_HOW_instruction_says_a_proposal_is_not_a_question_and_an_open_human_decision_is_clarified_first()
    {
        var required = await NewRigAsync(whatRequired: true, howRequired: true);
        await required.ApproveWhatAsync();
        required.Signals.RaiseHow(2, How());
        required.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await required.ContinueAsync();

        var optional = await NewRigAsync();
        optional.H.Runtime.Enqueue(optional.H.Renames());
        await optional.RunAsync();

        foreach (var prompt in new[] { required.H.Runtime.Sends[^1].Prompt, optional.H.Runtime.Sends[0].Prompt })
        {
            Assert.Contains("A HOW proposal is a contract a person approves, not a question", prompt, StringComparison.Ordinal);
            Assert.Contains(AgentClarificationSignal.ToolName, prompt, StringComparison.Ordinal);
        }
    }

    // ---- deciding ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Approving_records_one_decision_and_one_HOW_revision_returns_to_RUNNING_and_implements_nothing()
    {
        var (rig, _, gate) = await ProposedAsync();

        var outcome = await rig.ApproveHowAsync(gate.Id);

        var task = outcome.Change.Task;
        Assert.Equal(WorkflowState.Running, task.WorkflowState);
        Assert.Equal(SemanticChangeKind.HumanHowApproval, task.CurrentSemanticRevision.Kind);
        Assert.Equal(GateStatus.Approved, task.StatusOf(gate));
        Assert.Equal(2, rig.Events<GateDecided>());
        Assert.Equal(2, rig.Events<SemanticRevisionCreated>());
        Assert.Equal(gate.How, task.ApprovedHow);
        Assert.True(task.HowSatisfied);
        Assert.True(task.MayImplement);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Null(task.CurrentVerification);
        Assert.NotEqual(WorkflowState.Completed, task.WorkflowState);
        Assert.Empty(rig.H.Verifier.Ran);
    }

    [Fact]
    public async Task A_second_approval_an_unknown_gate_and_the_wrong_kind_of_gate_are_refused_and_record_nothing()
    {
        var (rig, _, gate) = await ProposedAsync();

        var unknown = await Assert.ThrowsAsync<GateRefusedException>(() => rig.ApproveHowAsync(new GateId(Guid.NewGuid())));
        Assert.Equal(GateRefusal.UnknownGate, unknown.Reason);

        await rig.ApproveHowAsync(gate.Id);

        var again = await Assert.ThrowsAsync<GateRefusedException>(() => rig.ApproveHowAsync(gate.Id));
        Assert.Equal(GateRefusal.AlreadyDecided, again.Reason);
        Assert.Equal(2, rig.Events<GateDecided>());
        Assert.Equal(2, rig.Events<SemanticRevisionCreated>());

        // a HOW gate is neither a WHAT nor answerable nor acceptable
        var (other, _, howGate) = await ProposedAsync();
        var asWhat = await Assert.ThrowsAsync<GateRefusedException>(() => other.H.Whats.ApproveAsync(Fixture.TaskOne, howGate.Id, DirectHarness.WorkspacePath));
        Assert.Equal(GateRefusal.WrongGateKind, asWhat.Reason);
        var answered = await Assert.ThrowsAsync<GateRefusedException>(() => other.H.Questions.AnswerAsync(Fixture.TaskOne, howGate.Id, "x", DirectHarness.WorkspacePath));
        Assert.Equal(GateRefusal.WrongGateKind, answered.Reason);
        var accepted = await Assert.ThrowsAsync<GateRefusedException>(() => other.Gates.AcceptAsync(Fixture.TaskOne, howGate.Id, "ws"));
        Assert.Equal(GateRefusal.WrongGateKind, accepted.Reason);
        Assert.Equal(1, other.Events<GateDecided>());

        // and an ACCEPT gate is not approvable as a HOW
        var accept = await NewRigAsync(AcceptanceRequirement.HumanRequired);
        accept.H.Runtime.Enqueue(accept.H.Renames());
        var awaiting = await accept.RunAsync();
        var wrong = await Assert.ThrowsAsync<GateRefusedException>(() => accept.ApproveHowAsync(awaiting.Task!.Task.PendingGate!.Id));
        Assert.Equal(GateRefusal.WrongGateKind, wrong.Reason);
    }

    [Fact]
    public async Task Approval_resumes_the_same_conversation_pointed_at_the_approved_design_and_nothing_else_restated()
    {
        var (rig, proposed, gate) = await ProposedAsync();
        var recorded = rig.Store.Records[Fixture.TaskOne].Conversation;
        await rig.ApproveHowAsync(gate.Id);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.ContinueAsync();

        Assert.Equal(AgentContinuationKind.ResumedNative, result.Continuation!.Kind);
        Assert.Equal(recorded, rig.Conversations.Resumes[^1].Conversation);
        Assert.Single(rig.H.Runtime.Starts);
        Assert.NotEqual(proposed.Session, result.Session);

        var prompt = rig.PromptOf(result);
        Assert.StartsWith("The HOW proposal was approved.", prompt, StringComparison.Ordinal);
        Assert.Contains("The approved HOW in force:", prompt, StringComparison.Ordinal);
        Assert.Contains(gate.How!.Artifacts.Identity.Value, prompt, StringComparison.Ordinal);
        Assert.Contains(HowFixtures.Design, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(HowFixtures.DefaultApproach, prompt, StringComparison.Ordinal);   // the design is read from its file, never sent
        Assert.Contains("Continue from the current workspace, implementing that design.", prompt, StringComparison.Ordinal);
        Assert.Contains("The approved WHAT in force:", prompt, StringComparison.Ordinal);       // what the design was made against
        Assert.DoesNotContain("Rename the public method", prompt, StringComparison.Ordinal);     // the task is not restated
        Assert.DoesNotContain(AgentHowSignal.ToolName, prompt, StringComparison.Ordinal);        // nothing more to propose
    }

    [Fact]
    public async Task Requesting_changes_sends_the_feedback_into_the_same_conversation_and_the_stage_stays_unsatisfied()
    {
        var (rig, _, gate) = await ProposedAsync();
        var recorded = rig.Store.Records[Fixture.TaskOne].Conversation;

        var outcome = await rig.Gates.RequestChangesAsync(Fixture.TaskOne, gate.Id, "  Prefer a hard rename; no alias.  ");

        var task = outcome.Change.Task;
        Assert.Equal(GateStatus.ChangesRequested, task.StatusOf(gate));
        Assert.Equal(SemanticChangeKind.HumanHowChanges, task.CurrentSemanticRevision.Kind);
        Assert.Equal("Prefer a hard rename; no alias.", task.DecisionFor(gate.Id)!.Feedback);
        Assert.Equal(2, rig.Events<GateDecided>());
        Assert.False(task.MayImplement);

        rig.Signals.RaiseHow(3, How(HardRename));
        rig.H.Runtime.Enqueue(new TurnScript(() => HowFixtures.Write(rig.H.Workspace, "Hard rename, no alias.")));

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.AwaitingHow, result.Status);   // revised, not implemented
        Assert.Equal(recorded, rig.Conversations.Resumes[^1].Conversation);
        var prompt = rig.PromptOf(result);
        Assert.StartsWith("The human requested changes to the HOW proposal:", prompt, StringComparison.Ordinal);
        Assert.Contains("Prefer a hard rename; no alias.", prompt, StringComparison.Ordinal);
        Assert.Contains($"Revise the capability designs under `{WhatFixtures.Change}/specs/<capability>/design.md`", prompt, StringComparison.Ordinal);
        Assert.Contains("Do not implement yet.", prompt, StringComparison.Ordinal);
        Assert.Contains("The approved WHAT in force:", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Rename the public method", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_round_of_changes_then_approval_keeps_v1_historical_v2_current_and_implements_only_after_approval()
    {
        var (rig, _, v1) = await ProposedAsync();
        await rig.Gates.RequestChangesAsync(Fixture.TaskOne, v1.Id, "Hard rename only.");

        rig.Signals.RaiseHow(3, How(HardRename));
        rig.H.Runtime.Enqueue(new TurnScript(() => HowFixtures.Write(rig.H.Workspace, "Hard rename, no alias.")));
        var second = await rig.ContinueAsync();
        Assert.Equal(DirectRunStatus.AwaitingHow, second.Status);

        var v2 = second.Task!.Task.PendingGate!;
        var atV2 = await rig.LoadAsync();
        Assert.NotEqual(v1.Id, v2.Id);
        Assert.NotEqual(v1.How!.Artifacts.Identity, v2.How!.Artifacts.Identity);
        Assert.Equal(v1.How.Artifacts.Basis.What, v2.How.Artifacts.Basis.What);   // the same approved WHAT
        Assert.NotEqual(v1.How.Artifacts.Basis.Intent, v2.How.Artifacts.Basis.Intent);
        Assert.False(atV2.IsCurrent(v1));
        Assert.True(atV2.IsCurrent(v2));
        Assert.Empty(atV2.ImplementationRevisions);

        await Assert.ThrowsAsync<GateRefusedException>(() => rig.ApproveHowAsync(v1.Id));
        await rig.ApproveHowAsync(v2.Id);

        rig.H.Runtime.Enqueue(rig.H.Renames());
        var done = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, done.Status);
        var final = await rig.LoadAsync();
        Assert.Equal(
            [SemanticChangeKind.Initial, SemanticChangeKind.HumanWhatApproval, SemanticChangeKind.HumanHowChanges, SemanticChangeKind.HumanHowApproval],
            final.SemanticRevisions.Select(r => r.Kind).ToArray());
        Assert.Equal(final.CurrentSemanticRevisionId, final.CurrentImplementationRevision!.SemanticRevisionId);
        Assert.Equal(3, rig.Events<GateDecided>());
        Assert.Equal(4, rig.Events<GateOpened>());   // the ACCEPT gate too: finalizing the approved specifications needs the person's ACCEPT
    }

    // ---- WHAT before HOW ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task After_the_WHAT_is_approved_the_HOW_is_still_required_so_the_agent_may_not_implement_yet()
    {
        var rig = await NewRigAsync(whatRequired: true, howRequired: true);
        await rig.ApproveWhatAsync();
        var approved = await rig.LoadAsync();

        Assert.True(approved.WhatSatisfied);
        Assert.False(approved.HowSatisfied);
        Assert.False(approved.MayImplement);

        rig.Signals.RaiseHow(2, How());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var next = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.AwaitingHow, next.Status);
        var prompt = rig.PromptOf(next);
        Assert.Contains("The WHAT is approved. HOW approval is still required: do not implement yet.", prompt, StringComparison.Ordinal);
        Assert.Contains($"{WhatFixtures.Change}/specs/<capability>/design.md", prompt, StringComparison.Ordinal);
        Assert.Empty((await rig.LoadAsync()).ImplementationRevisions);
    }

    [Fact]
    public async Task Both_stages_approved_in_order_the_work_is_implemented_and_completed_with_the_ordered_revisions()
    {
        var (rig, _, gate) = await ProposedAsync();
        await rig.ApproveHowAsync(gate.Id);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var done = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, done.Status);
        var final = await rig.LoadAsync();
        Assert.Equal(
            [SemanticChangeKind.Initial, SemanticChangeKind.HumanWhatApproval, SemanticChangeKind.HumanHowApproval],
            final.SemanticRevisions.Select(r => r.Kind).ToArray());
        Assert.True(final.MayImplement);
        Assert.Equal(final.CurrentSemanticRevisionId, final.CurrentImplementationRevision!.SemanticRevisionId);
    }

    // ---- a task without the stage ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AcceptanceRequirement.NotRequired, DirectRunStatus.AwaitingAcceptance)]
    [InlineData(AcceptanceRequirement.HumanRequired, DirectRunStatus.AwaitingAcceptance)]
    public async Task After_approval_verified_work_ends_as_conditional_acceptance_says(AcceptanceRequirement acceptance, DirectRunStatus expected)
    {
        var (rig, _, gate) = await ProposedAsync(acceptance);
        await rig.ApproveHowAsync(gate.Id);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.ContinueAsync();

        Assert.Equal(expected, result.Status);
        var task = await rig.LoadAsync();
        Assert.True(task.PendingGate is { Type: GateType.Accept });   // an approved design is finalized into the specifications, which only a person's ACCEPT authorizes
        Assert.Equal(acceptance == AcceptanceRequirement.NotRequired, task.IsAcceptanceEscalated);
        Assert.Equal(acceptance, task.Acceptance);   // the configured acceptance is never rewritten
        Assert.NotEqual(WorkflowState.Completed, task.WorkflowState);
    }

    [Fact]
    public async Task A_task_that_never_asks_for_a_design_pays_nothing_no_gate_and_no_extra_turn()
    {
        var rig = await NewRigAsync();   // not required: the agent chooses, and does not
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Empty((await rig.LoadAsync()).Gates);
        Assert.Single(rig.H.Runtime.Sends);
        Assert.Empty(rig.H.Snapshots.Kept);
        Assert.DoesNotContain("HOW set:", rig.H.Runtime.Sends[0].Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_design_file_and_a_proposal_do_not_give_a_task_a_HOW_stage_it_does_not_have()
    {
        var rig = await NewRigAsync();
        rig.Signals.RaiseHow(1, How());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.False(task.HasHowStage);
        Assert.Empty(task.Gates);
        Assert.Null(task.ApprovedHow);
        Assert.Empty(rig.H.Snapshots.Kept);
        Assert.Contains("this task has no HOW stage", rig.H.Runtime.Sends[1].Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_design_the_agent_reports_as_consequential_gets_a_HOW_stage_alone_and_then_its_own_gate()
    {
        var rig = await NewRigAsync();
        rig.Signals.RaiseReclassification(1, new AgentReclassificationSignal("Old callers are outside this repository.", ReclassificationStage.How, "Compatibility needs a decision."));
        rig.Signals.RaiseHow(2, How());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var proposed = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingHow, proposed.Status);
        var task = await rig.LoadAsync();
        Assert.True(task.HowEscalated);
        Assert.False(task.HasWhatStage);
        Assert.Equal(GateType.How, Assert.Single(task.Gates).Type);
        Assert.Null(task.PendingGate!.How!.Artifacts.Basis.What);
        Assert.Empty(task.ImplementationRevisions);
    }

    [Fact]
    public async Task A_CLARIFY_question_still_works_beside_the_HOW_stage()
    {
        var rig = await NewRigAsync(whatRequired: true, howRequired: true);
        await rig.ApproveWhatAsync();
        rig.Signals.Raise(2, new AgentClarificationSignal("Which dessert?", "Not in the repo."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var asked = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.AwaitingClarification, asked.Status);
        var task = await rig.LoadAsync();
        await rig.H.Questions.AnswerAsync(Fixture.TaskOne, task.PendingGate!.Id, "Tiramisu.", DirectHarness.WorkspacePath);
        var after = await rig.LoadAsync();
        Assert.False(after.MayImplement);   // answering a question does not satisfy a required HOW
    }

    // ---- history and the fresh fallback ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_conversation_that_cannot_be_resumed_falls_back_explicitly_with_pointers_to_the_approved_design_and_a_readable_history()
    {
        var (rig, _, v1) = await ProposedAsync();
        await rig.Gates.RequestChangesAsync(Fixture.TaskOne, v1.Id, "Hard rename only.");
        rig.Signals.RaiseHow(3, How(HardRename));
        rig.H.Runtime.Enqueue(new TurnScript(() => HowFixtures.Write(rig.H.Workspace, "Hard rename, no alias.")));
        var second = await rig.ContinueAsync();
        var v2 = second.Task!.Task.PendingGate!;
        await rig.ApproveHowAsync(v2.Id);

        var context = TaskContextProjector.Project(await rig.LoadAsync());
        Assert.Equal([TaskContextEntryKind.WhatApproved, TaskContextEntryKind.HowChangesRequested, TaskContextEntryKind.HowApproved], context.History.Select(e => e.Kind).ToArray());
        Assert.DoesNotContain("no alias.", TaskContextText.History(context), StringComparison.Ordinal);

        rig.Store.Records.Clear();   // nothing recorded to resume
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.ContinueAsync();

        Assert.Equal(new AgentContinuation(AgentContinuationKind.FreshSession, AgentContinuationReasons.NoConversationRecorded), result.Continuation);
        var prompt = rig.H.Runtime.Sends[^1].Prompt;
        Assert.Contains("Rename the public method", prompt, StringComparison.Ordinal);   // the fresh session is told the task
        Assert.DoesNotContain("Hard rename only.", prompt, StringComparison.Ordinal);   // an earlier change is read, not replayed
        Assert.Contains("Hard rename only.", TaskContextText.History(rig.H.TaskContext.Published[^1].Context), StringComparison.Ordinal);
        Assert.Contains("The approved HOW in force:", prompt, StringComparison.Ordinal);
        Assert.Contains(v2.How!.Artifacts.Identity.Value, prompt, StringComparison.Ordinal);
        Assert.Contains(HowFixtures.Design, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Hard rename, no alias.", prompt, StringComparison.Ordinal);   // the design is read from its file
        Assert.DoesNotContain("Human approved", prompt, StringComparison.Ordinal);
    }

    // ---- recovery ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_failure_after_approval_leaves_the_run_BLOCKED_and_continue_retries_without_a_second_decision_revision_or_artifact()
    {
        var (rig, _, gate) = await ProposedAsync();
        await rig.ApproveHowAsync(gate.Id);
        rig.Conversations.FailResume = new AgentRuntimeException("the core is unreachable");

        var failed = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, failed.Status);
        var blocked = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, blocked.WorkflowState);
        Assert.StartsWith(RecoverableContinuation.BlockedReasonPrefix, blocked.StateReason, StringComparison.Ordinal);
        var pending = RecoverableContinuation.Find(blocked)!;
        Assert.Equal(HumanInputKind.HowApproved, pending.Kind);
        Assert.Equal(gate.How!.ContentHash, pending.How!.ContentHash);
        Assert.Empty(blocked.ImplementationRevisions);

        rig.Conversations.FailResume = null;
        rig.H.Runtime.Enqueue(rig.H.Renames());
        var retried = await rig.RetryAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, retried.Status);
        Assert.Equal(AgentContinuationKind.ResumedNative, retried.Continuation!.Kind);
        Assert.Equal(2, rig.Events<GateDecided>());
        Assert.Equal(2, rig.Events<SemanticRevisionCreated>());
        Assert.Equal(3, rig.Events<GateOpened>());   // WHAT, HOW and the ACCEPT gate
        var prompt = rig.H.Runtime.Sends[^1].Prompt;
        Assert.Contains("The HOW proposal was approved.", prompt, StringComparison.Ordinal);
        Assert.Contains(gate.How.Artifacts.Identity.Value, prompt, StringComparison.Ordinal);
        Assert.Contains("Inspect the current workspace", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_after_a_request_for_changes_is_recoverable_the_same_way()
    {
        var (rig, _, gate) = await ProposedAsync();
        await rig.Gates.RequestChangesAsync(Fixture.TaskOne, gate.Id, "Narrower.");
        rig.Conversations.FailResume = new AgentRuntimeException("the core is unreachable");

        await rig.ContinueAsync();

        var blocked = await rig.LoadAsync();
        var pending = RecoverableContinuation.Find(blocked)!;
        Assert.Equal(HumanInputKind.HowChangesRequested, pending.Kind);
        Assert.Equal("Narrower.", pending.Text);

        rig.Conversations.FailResume = null;
        rig.Signals.RaiseHow(3, How("Narrower?"));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var retried = await rig.RetryAsync();

        Assert.Equal(DirectRunStatus.AwaitingHow, retried.Status);
        Assert.Equal(2, rig.Events<SemanticRevisionCreated>());
        Assert.Contains("Do not implement yet.", rig.H.Runtime.Sends[^1].Prompt, StringComparison.Ordinal);
    }
}
