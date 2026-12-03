using System.Text;
using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// A HOW on a task that has no WHAT: the design is written and approved against the task's current intent, it is protected, checked and pointed at exactly as a
/// design made against a WHAT is, no agent is told of a WHAT there is not, and it ends for good once a WHAT is called for.
/// </summary>
public sealed class HowOnlyRunnerTests
{
    private const string WorkerProfile = "local-worker";
    private const string Workspace = @"C:\fixture";
    private const string OtherDesign = "openspec/specs/farewell/design.md";
    private const string Source = "src/Greeting.cs";
    private const string Body = "keep a forwarding alias for one release";

    private static readonly string Design = HowFixtures.Design;
    private static readonly string Tasks = $"{WhatFixtures.Change}/tasks.md";

    private sealed class Rig
    {
        public required DirectHarness H { get; init; }

        public required TurnSignals Signals { get; init; }

        public required FakeConversationRuntime Conversations { get; init; }

        public InMemoryConversationStore Store { get; } = new();

        public FakeBaselineSink Baselines { get; } = new();

        public DirectPathRunner Runner()
            => new(H.Service, H.Runtime, H.Workspace, H.Verifier, options: null, evidence: null, new AgentConversationSupport(Conversations, Store), new AgentClarificationSupport(Signals, Baselines, H.Snapshots, H.UnjudgedTurns), guard: H.Runtime, taskContext: H.TaskContext);

        public DirectTaskDefinition Definition(int maxTurns = 5)
            => H.Definition(maxTurns) with
            {
                Reviewer = Fixture.Configured(Fixture.Profile("claude-reviewer", "repository_tools")),
                Prover = Fixture.Configured(Fixture.Profile("claude-prover", "repository_tools")),
                WorkerProfile = new ProfileId(WorkerProfile),
            };

        public Task<DirectRunResult> RunAsync(int maxTurns = 5) => Runner().RunAsync(Fixture.TaskOne, Definition(maxTurns));

        public Task<DirectRunResult> ContinueAsync(int maxTurns = 5)
            => Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, Definition(maxTurns), Baselines.Saved[^1].Baseline);

        public Task<DirectRunResult> RecoverAsync()
            => Runner().RecoverHumanInputAsync(Fixture.TaskOne, Definition(), Baselines.Saved[^1].Baseline);

        public AcceptGateService Gates => new(H.Service, H.Workspace);

        public async Task<WorkflowTask> LoadAsync() => (await H.Service.LoadAsync(Fixture.TaskOne)).Task;

        public async Task<Gate> PendingAsync() => (await LoadAsync()).PendingGate!;

        public async Task ApproveHowAsync() => await H.Hows.ApproveAsync(Fixture.TaskOne, (await PendingAsync()).Id, Workspace);

        public async Task ApproveWhatAsync() => await H.Whats.ApproveAsync(Fixture.TaskOne, (await PendingAsync()).Id, Workspace);

        public void Write(string path, string content = "written\n") => H.Workspace.Files[path] = content;

        public string Prompt(int turn) => H.Runtime.Sends[turn - 1].Prompt;
    }

    /// <summary>A workspace that holds the change's design and some current truth, but neither a proposal nor a specification of the change.</summary>
    private static async Task<Rig> NewRigAsync(
        bool how = true,
        bool review = false,
        bool prove = false,
        AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired,
        ExecutionStrategy strategy = ExecutionStrategy.Adaptive)
    {
        var h = await DirectHarness.CreateAsync(
            acceptance: acceptance, howRequired: how, reviewRequired: review, reviewerProfile: review ? "claude-reviewer" : null,
            proveRequired: prove, proverProfile: prove ? "claude-prover" : null, strategy: strategy);
        h.Snapshot = (await h.Service.BindRoleAsync(
            h.Snapshot, DirectPathRoles.Worker, Fixture.Profile(WorkerProfile, "code_edit", "repository_tools", "fresh_context"), Fixture.Launch)).Snapshot;
        var rig = new Rig { H = h, Signals = new TurnSignals(h.Runtime), Conversations = new FakeConversationRuntime(h.Runtime) };
        rig.Baselines.Observe(h);

        HowFixtures.Write(h.Workspace);
        rig.Write(WhatFixtures.CurrentSpec, "### Requirement: Greeting\n");
        rig.Write(HowFixtures.CurrentDesign, "## Approach\n\nGreetings are static.\n");
        rig.Write(OtherDesign, "## Approach\n\nFarewells are static.\n");

        return rig;
    }

    private static async Task<Rig> ProposedAsync(Rig? rig = null, params string[] baseDesigns)
    {
        rig ??= await NewRigAsync();
        rig.Signals.OnTurn(1, HowFixtures.Signal(baseDesigns: baseDesigns));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        return rig;
    }

    private static async Task<Rig> ApprovedAsync(Rig? rig = null)
    {
        rig = await ProposedAsync(rig);
        await rig.ApproveHowAsync();

        return rig;
    }

    private static AgentReviewSubmission ReviewPass() => new("PASS", "Complete.", [], null);

    private static AgentProveRequestSignal Contract()
        => new("Every caller must keep compiling.", [new AgentProofClaim("c1", "The method is named GetFood().", [new AgentProofEvidenceRequirement("verification", "tests")], "The tests pass.")]);

    private static AgentProofSubmission ProofPass()
        => new("The claim holds.", [new AgentProofClaimResult("c1", "pass", ["verification:tests"], "Established.")]);

    private static AgentReclassificationSignal NeedsWhat()
        => new("Callers disagree about the new name.", ReclassificationStage.What, "The outcome is open.");

    // ---- proposing and approving ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_required_HOW_alone_reaches_its_gate_in_the_first_turn_without_any_WHAT_stage_or_file()
    {
        var rig = await NewRigAsync();
        var files = rig.H.Workspace.Files.Keys.ToArray();

        await ProposedAsync(rig);

        var task = await rig.LoadAsync();
        Assert.False(task.WhatRequired);
        Assert.False(task.HasWhatStage);
        var gate = Assert.Single(task.Gates);
        Assert.Equal(GateType.How, gate.Type);
        Assert.Equal(new HowBasis(task.CurrentSemanticRevisionId), gate.How!.Artifacts.Basis);
        Assert.Equal([Design, HowFixtures.CurrentDesign], gate.How.Artifacts.Artifacts.Select(a => a.Path));   // the current design of the capability designed is its base; no other joins
        Assert.Equal(files, rig.H.Workspace.Files.Keys.ToArray());
        Assert.Single(rig.H.Runtime.Sends);

        var prompt = rig.Prompt(1);
        Assert.Contains("No artifact-backed WHAT is in force. Design against the current task intent.", prompt, StringComparison.Ordinal);
        Assert.Contains("Do not invent or silently change requirements.", prompt, StringComparison.Ordinal);
        Assert.Contains("stage \"what\"", prompt, StringComparison.Ordinal);
        Assert.Contains($"{WhatFixtures.Change}/specs/<capability>/design.md", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(AgentWhatSignal.ToolName, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("proposal.md", prompt, StringComparison.Ordinal);
        Assert.True(rig.H.Runtime.SendAuthorities[0].Permits(Design));
        Assert.False(rig.H.Runtime.SendAuthorities[0].Permits(Source));
    }

    [Fact]
    public async Task A_runtime_that_cannot_receive_a_proposal_is_reported_as_the_HOW_it_cannot_carry_out()
    {
        var rig = await NewRigAsync();
        var signals = new FakeSignals { Supported = false };

        var result = await new DirectPathRunner(
                rig.H.Service, rig.H.Runtime, rig.H.Workspace, rig.H.Verifier, options: null, evidence: null,
                new AgentConversationSupport(rig.Conversations, rig.Store), new AgentClarificationSupport(signals, rig.Baselines, rig.H.Snapshots, rig.H.UnjudgedTurns), guard: rig.H.Runtime, taskContext: rig.H.TaskContext)
            .RunAsync(Fixture.TaskOne, rig.Definition());

        Assert.Equal(DirectRunStatus.Rejected, result.Status);
        Assert.StartsWith("how_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.H.Runtime.Starts);
    }

    [Fact]
    public async Task A_current_design_the_proposal_declares_is_bound_with_the_changes_design()
    {
        var rig = await ProposedAsync(null, OtherDesign);

        var offered = (await rig.PendingAsync()).How!;

        Assert.Equal(new[] { Design, HowFixtures.CurrentDesign, OtherDesign }.Order(StringComparer.Ordinal), offered.Artifacts.Artifacts.Select(a => a.Path).Order(StringComparer.Ordinal));
        rig.H.Workspace.Files[OtherDesign] += "More.\n";
        var refused = await Assert.ThrowsAsync<GateRefusedException>(() => rig.ApproveHowAsync());
        Assert.Equal(GateRefusal.HowChanged, refused.Reason);
    }

    [Theory]
    [InlineData("the design edited")]
    [InlineData("the design removed")]
    public async Task Approval_is_refused_and_records_nothing_once_the_design_says_something_else(string change)
    {
        var rig = await ProposedAsync();
        var recorded = rig.H.Store.History(Fixture.TaskOne).Count;

        if (change == "the design removed")
            rig.H.Workspace.Files.Remove(Design);
        else
            rig.H.Workspace.Files[Design] += "More.\n";

        var refused = await Assert.ThrowsAsync<GateRefusedException>(() => rig.ApproveHowAsync());

        Assert.Equal(GateRefusal.HowChanged, refused.Reason);
        Assert.Equal(recorded, rig.H.Store.History(Fixture.TaskOne).Count);
        Assert.Null((await rig.LoadAsync()).ApprovedHow);
    }

    [Fact]
    public async Task Approving_the_HOW_alone_resumes_the_conversation_and_the_work_completes()
    {
        var rig = await ApprovedAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        var task = await rig.LoadAsync();
        Assert.False(task.HasWhatStage);
        Assert.Equal([GateType.How, GateType.Accept], task.Gates.Select(g => g.Type));   // the approved design is finalized only after a person accepts
        Assert.Equal([SemanticChangeKind.Initial, SemanticChangeKind.HumanHowApproval], task.SemanticRevisions.Select(r => r.Kind).ToArray());
        Assert.Single(rig.H.Runtime.Starts);
        AssertAnchoredWithoutWhat(rig.Prompt(2), task);
    }

    // ---- who is told what -------------------------------------------------------------------------------------------------------

    private static void AssertAnchoredWithoutWhat(string prompt, WorkflowTask task)
    {
        var how = task.ApprovedHow!.Artifacts;

        Assert.Null(how.Basis.What);
        Assert.Contains($"Change: {how.Change.Directory}", prompt, StringComparison.Ordinal);
        Assert.Contains($"HOW set: {how.Identity}", prompt, StringComparison.Ordinal);
        Assert.Contains($"Designed against semantic intent revision {how.Basis.Intent}", prompt, StringComparison.Ordinal);
        Assert.Contains("no artifact-backed WHAT is in force", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("WHAT set:", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("The approved WHAT in force", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("The approved WHAT is these project files", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Designed against the approved WHAT", prompt, StringComparison.Ordinal);

        foreach (var artifact in how.Artifacts)
        {
            Assert.Contains($"- {artifact.Path} (", prompt, StringComparison.Ordinal);
            Assert.Contains(artifact.TextDigest, prompt, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Body, prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Primary_the_Worker_the_Reviewer_and_the_Prover_are_pointed_at_the_design_and_its_intent_and_at_no_WHAT()
    {
        var rig = await ApprovedAsync(await NewRigAsync(review: true, prove: true, strategy: ExecutionStrategy.DelegateExecution));
        rig.Signals.OnTurn(2, Contract(), new AgentDelegationSignal("Rename GetMeal() to GetFood()."));
        rig.Signals.OnTurn(4, ReviewPass());
        rig.Signals.OnTurn(5, ProofPass());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(
            [AgentSessionPurpose.Primary, AgentSessionPurpose.Worker, AgentSessionPurpose.Review, AgentSessionPurpose.Prove],
            rig.H.Runtime.Starts.Select(s => s.Purpose).ToArray());
        var task = await rig.LoadAsync();

        foreach (var turn in new[] { 2, 3, 4, 5 })
            AssertAnchoredWithoutWhat(rig.Prompt(turn), task);
    }

    // ---- the approved design is protected ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ExecutionStrategy.Adaptive)]
    [InlineData(ExecutionStrategy.DelegateExecution)]
    public async Task Neither_the_Primary_nor_a_Worker_may_change_the_approved_design(ExecutionStrategy strategy)
    {
        var rig = await ApprovedAsync(await NewRigAsync(strategy: strategy));
        var rewrites = new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();
            rig.Write(Design, "a design of the agent's own\n");
        });

        if (strategy == ExecutionStrategy.DelegateExecution)
        {
            rig.Signals.OnTurn(2, new AgentDelegationSignal("Rename GetMeal() to GetFood()."));
            rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rewrites);
        }
        else
            rig.H.Runtime.Enqueue(rewrites);

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.SpecificationViolation, result.Status);
        Assert.Contains(Design, result.Reason, StringComparison.Ordinal);
        var authority = rig.H.Runtime.SendAuthorities[^1];
        Assert.False(authority.Permits(Design));
        Assert.False(authority.Permits(OtherDesign));
        Assert.True(authority.Permits(Tasks));
        Assert.True(authority.Permits(Source));
        Assert.Empty((await rig.LoadAsync()).ImplementationRevisions);
    }

    [Fact]
    public async Task The_work_list_stays_the_agents_to_write()
    {
        var rig = await ApprovedAsync();
        var approved = (await rig.LoadAsync()).ApprovedHow;
        rig.H.Runtime.Enqueue(new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();
            rig.Write(Tasks, "- [x] rename\n");
        }));

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(approved, (await rig.LoadAsync()).ApprovedHow);
    }

    // ---- turns that were never judged -------------------------------------------------------------------------------------------

    private static async Task<Rig> InterruptedImplementationAsync(string path)
    {
        var rig = await ApprovedAsync();
        rig.H.Runtime.OnWait = _ =>
        {
            rig.Write(path, "rewritten\n");

            throw new AgentRuntimeException("the agent process disappeared");
        };
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await rig.ContinueAsync();
        rig.H.Runtime.OnWait = null;
        Assert.Equal(WorkflowState.Blocked, (await rig.LoadAsync()).WorkflowState);
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        return rig;
    }

    [Fact]
    public async Task A_design_changed_by_a_turn_that_never_ended_is_not_absorbed_by_the_retry()
    {
        var rig = await InterruptedImplementationAsync(Design);
        var sent = rig.H.Runtime.Sends.Count;
        Assert.Equal(ApprovedSpecification.How, rig.H.UnjudgedTurns.Kept!.Approved);

        var result = await rig.RecoverAsync();

        Assert.True(result.Status == DirectRunStatus.SpecificationViolation, result.Reason);
        Assert.Contains(Design, result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.H.Runtime.Sends.Count);
    }

    [Theory]
    [InlineData(ApprovedSpecification.Nothing)]
    [InlineData(ApprovedSpecification.What)]
    [InlineData(ApprovedSpecification.What | ApprovedSpecification.How)]
    public async Task A_kept_turn_that_claims_other_approvals_than_the_tasks_is_not_trusted(ApprovedSpecification claimed)
    {
        var rig = await InterruptedImplementationAsync(Design);
        rig.H.UnjudgedTurns.Kept = new UnjudgedTurn(rig.H.UnjudgedTurns.Kept!.Before, claimed);
        var sent = rig.H.Runtime.Sends.Count;

        var result = await rig.RecoverAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("turn_record_untrusted", result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.H.Runtime.Sends.Count);
    }

    [Fact]
    public async Task A_turn_that_did_nothing_protected_is_judged_and_the_work_goes_on()
    {
        var rig = await InterruptedImplementationAsync("src/Notes.cs");
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.RecoverAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Null(rig.H.UnjudgedTurns.Kept);
        AssertAnchoredWithoutWhat(rig.H.Runtime.Sends[^1].Prompt, await rig.LoadAsync());
    }

    // ---- drift after approval ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_approval_is_observed_against_the_files_although_there_is_no_approved_WHAT()
    {
        var rig = await ApprovedAsync();
        var task = await rig.LoadAsync();

        Assert.Null(task.ApprovedWhat);
        Assert.Null(await StaleApproval.FindAsync(rig.H.Workspace, Workspace, task));

        rig.H.Workspace.Files[Design] += "More.\n";
        var stale = await StaleApproval.FindAsync(rig.H.Workspace, Workspace, task);

        Assert.Equal(ReclassificationStage.How, stale!.Stage);
        Assert.Equal(SpecificationCurrencyStatus.Drifted, stale.Currency.Status);
    }

    [Fact]
    public async Task A_drifted_design_is_reopened_before_anyone_works_on_it_and_no_WHAT_stage_appears()
    {
        var rig = await ApprovedAsync();
        rig.H.Workspace.Files[Design] += "More.\n";
        rig.Signals.OnTurn(2, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        var task = await rig.LoadAsync();
        var reclassification = Assert.Single(task.Reclassifications);
        Assert.Equal((ReclassificationOrigin.Controller, ReclassificationStage.How), (reclassification.Origin, reclassification.Stage));
        Assert.Contains(Design, reclassification.Evidence, StringComparison.Ordinal);
        Assert.False(task.HasWhatStage);
        Assert.Null(task.PendingGate!.How!.Artifacts.Basis.What);
        Assert.Empty(rig.H.Verifier.Ran);
        Assert.DoesNotContain("WHAT still stands", rig.Prompt(2), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_result_is_not_accepted_once_the_design_drifted_and_requesting_changes_asks_for_the_HOW_again()
    {
        var rig = await ApprovedAsync(await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired));
        rig.H.Runtime.Enqueue(rig.H.Renames());
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.ContinueAsync()).Status);
        rig.H.Workspace.Files[Design] += "More.\n";
        var gate = await rig.PendingAsync();

        var refused = await Assert.ThrowsAsync<GateRefusedException>(() => rig.Gates.AcceptAsync(Fixture.TaskOne, gate.Id, Workspace));

        Assert.Equal(GateRefusal.HowChanged, refused.Reason);
        Assert.EndsWith("request changes to continue, which asks for the HOW to be approved again.", refused.Message, StringComparison.Ordinal);

        await rig.Gates.RequestChangesAsync(Fixture.TaskOne, gate.Id, "The design moved.");
        rig.Signals.OnTurn(3, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        Assert.False((await rig.LoadAsync()).HasWhatStage);
    }

    [Fact]
    public async Task A_question_is_not_answered_over_a_drifted_design()
    {
        var rig = await ApprovedAsync();
        rig.Signals.OnTurn(2, new AgentClarificationSignal("Which release drops the alias?", "The design does not say."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        Assert.Equal(DirectRunStatus.AwaitingClarification, (await rig.ContinueAsync()).Status);
        rig.H.Workspace.Files[Design] += "More.\n";
        var question = await rig.PendingAsync();
        var recorded = rig.H.Store.History(Fixture.TaskOne).Count;

        var refused = await Assert.ThrowsAsync<GateRefusedException>(() => rig.H.Questions.AnswerAsync(Fixture.TaskOne, question.Id, "The next one.", Workspace));

        Assert.Equal(GateRefusal.HowChanged, refused.Reason);
        Assert.Equal(recorded, rig.H.Store.History(Fixture.TaskOne).Count);
    }

    [Fact]
    public async Task A_pending_review_is_not_started_on_a_drifted_design()
    {
        var rig = await ApprovedAsync(await NewRigAsync(review: true));
        rig.H.Runtime.Enqueue(rig.H.Renames(), DirectHarness.DoesNothing());
        Assert.NotEqual(DirectRunStatus.Completed, (await rig.ContinueAsync()).Status);   // the reviewer reported nothing
        var reviewers = rig.H.Runtime.Starts.Count(s => s.Purpose == AgentSessionPurpose.Review);
        rig.H.Workspace.Files[Design] += "More.\n";
        rig.Signals.OnTurn(rig.H.Runtime.Sends.Count + 1, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        var result = await rig.RecoverAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        Assert.Equal(reviewers, rig.H.Runtime.Starts.Count(s => s.Purpose == AgentSessionPurpose.Review));
    }

    // ---- a WHAT is called for -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_WHAT_report_ends_the_design_made_without_one_and_the_approved_WHAT_asks_for_a_fresh_HOW_bound_to_it()
    {
        var rig = await ApprovedAsync();
        var first = (await rig.LoadAsync()).Gates.Single();
        rig.Signals.OnTurn(2, NeedsWhat());
        rig.Signals.OnTurn(3, WhatFixtures.Signal(baseSpecs: WhatFixtures.CurrentSpec));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), new TurnScript(() =>
        {
            WhatFixtures.Seed(rig.H.Workspace);
            rig.Write(WhatFixtures.CurrentSpec, "### Requirement: Greeting\n");
        }));

        var whatProposed = await rig.ContinueAsync();

        Assert.True(whatProposed.Status == DirectRunStatus.AwaitingWhat, whatProposed.Reason);
        var invalidated = await rig.LoadAsync();
        Assert.Equal(GateStatus.Invalidated, invalidated.StatusOf(first));
        Assert.True(invalidated.HasWhatStage);
        Assert.True(invalidated.HasHowStage);
        Assert.Contains("a person must now approve a WHAT", rig.Prompt(3), StringComparison.OrdinalIgnoreCase);

        await rig.ApproveWhatAsync();
        var approved = await rig.LoadAsync();
        Assert.Equal(GateStatus.Invalidated, approved.StatusOf(first));
        Assert.Null(approved.ApprovedHow);
        Assert.False(approved.MayImplement);

        rig.Signals.OnTurn(4, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var howProposed = await rig.ContinueAsync();

        Assert.True(howProposed.Status == DirectRunStatus.AwaitingHow, howProposed.Reason);
        var task = await rig.LoadAsync();
        var fresh = task.PendingGate!.How!.Artifacts;
        Assert.Equal(task.ApprovedWhatBasis, fresh.Basis.What);
        Assert.NotEqual(first.How!.Artifacts.Identity, fresh.Identity);
        Assert.Contains(HowFixtures.CurrentDesign, fresh.Artifacts.Select(a => a.Path));   // the design beside the WHAT's current specification joins now
    }

    // ---- the files that make it up ------------------------------------------------------------------------------------------------

    private static List<SpecificationDocument> Tree()
        => [.. new[] { WhatFixtures.CurrentSpec, HowFixtures.CurrentDesign, OtherDesign, WhatFixtures.Proposal, Design, Tasks }.Select(path =>
        {
            var bytes = Encoding.UTF8.GetBytes($"{path}\n");

            return new SpecificationDocument(path, WhatFixtures.Layout.Classify(path)!.Value, bytes, SpecificationContent.Of(bytes));
        })];

    [Fact]
    public void Without_a_WHAT_only_the_designed_capabilitys_current_design_is_bound_and_a_declared_one_is_a_dependency()
    {
        var basis = new HowBasis(new SemanticRevisionId(Guid.NewGuid()));

        var alone = HowSets.Compose(WhatFixtures.Layout, basis, Tree(), []).Set;
        var declared = HowSets.Compose(WhatFixtures.Layout, basis, Tree(), [OtherDesign]).Set;

        Assert.Equal(new[] { Design, HowFixtures.CurrentDesign }.Order(StringComparer.Ordinal), alone.Artifacts.Select(a => a.Path).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { Design, HowFixtures.CurrentDesign, OtherDesign }.Order(StringComparer.Ordinal), declared.Artifacts.Select(a => a.Path).Order(StringComparer.Ordinal));
        Assert.Equal([OtherDesign], declared.Dependencies.Select(a => a.Path));
        Assert.NotEqual(alone.Identity, HowSets.Compose(WhatFixtures.Layout, new HowBasis(new SemanticRevisionId(Guid.NewGuid())), Tree(), []).Set.Identity);
    }

    // ---- what each approval makes the controller's ----------------------------------------------------------------------------------

    [Theory]
    [InlineData(ApprovedSpecification.Nothing, null, "current specifications")]
    [InlineData(ApprovedSpecification.What, "WHAT", "current specifications and the approved WHAT")]
    [InlineData(ApprovedSpecification.How, "HOW", "current specifications and the approved HOW")]
    [InlineData(ApprovedSpecification.What | ApprovedSpecification.How, "WHAT and HOW", "current specifications and the approved WHAT and HOW")]
    public void Every_combination_of_approvals_is_named_as_it_is(ApprovedSpecification approved, string? names, string owned)
    {
        Assert.True(approved.IsKnown());
        Assert.Equal(names, approved.StageNames());
        Assert.Equal(owned, approved.ControllerOwnedFiles());
        Assert.False(((ApprovedSpecification)((int)approved | 4)).IsKnown());
    }
}
