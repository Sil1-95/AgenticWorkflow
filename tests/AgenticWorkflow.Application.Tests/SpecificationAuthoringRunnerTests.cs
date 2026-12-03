using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Evidence;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// The controller's write authority over a task whose caller selected a specification layout: what the Primary may write before implementation, how it is held to
/// it, and that nothing changes for a task without a layout or without a WHAT stage.
/// </summary>
public sealed class SpecificationAuthoringRunnerTests
{
    private const string CurrentSpec = "openspec/specs/greeting/spec.md";
    private const string Proposal = "openspec/changes/rename-food/proposal.md";
    private const string Design = "openspec/changes/rename-food/specs/greeting/design.md";
    private const string Tasks = "openspec/changes/rename-food/tasks.md";
    private const string Source = "src/Greeting.cs";

    private static readonly SpecificationLayout Layout = new(activeChange: "rename-food");

    private sealed class Rig
    {
        public required DirectHarness H { get; init; }

        public required FakeConversationRuntime Conversations { get; init; }

        public InMemoryConversationStore Store { get; } = new();

        public FakeSignals Signals { get; } = new();

        public FakeBaselineSink Baselines { get; } = new();

        public DirectPathRunner Runner()
            => new(H.Service, H.Runtime, H.Workspace, H.Verifier, options: null, evidence: null, new AgentConversationSupport(Conversations, Store), new AgentClarificationSupport(Signals, Baselines, H.Snapshots, H.UnjudgedTurns), guard: H.Runtime, taskContext: H.TaskContext);

        public DirectTaskDefinition Definition(int maxTurns = 3, bool layout = true)
            => H.Definition(maxTurns, new WorkspaceScope(protectedPaths: ["Fixture.sln"])) with { Specification = layout ? Layout : null };

        public Task<DirectRunResult> RunAsync(int maxTurns = 3, bool layout = true) => Runner().RunAsync(Fixture.TaskOne, Definition(maxTurns, layout));

        public Task<DirectRunResult> ContinueAsync(ImplementationState baseline, int maxTurns = 3) => Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, Definition(maxTurns), baseline);

        public async Task ApproveWhatAsync()
        {
            var task = (await H.Service.LoadAsync(Fixture.TaskOne)).Task;
            await H.Whats.ApproveAsync(Fixture.TaskOne, task.PendingGate!.Id, @"C:\fixture");
        }

        public async Task ApproveHowAsync()
        {
            var task = (await H.Service.LoadAsync(Fixture.TaskOne)).Task;
            await H.Hows.ApproveAsync(Fixture.TaskOne, task.PendingGate!.Id, DirectHarness.WorkspacePath);
        }

        public async Task<WorkflowTask> LoadAsync() => (await H.Service.LoadAsync(Fixture.TaskOne)).Task;

        public void Write(string path, string content = "written\n") => H.Workspace.Files[path] = content;

        public TurnScript Writes(params string[] paths) => new(() =>
        {
            foreach (var path in paths)
                Write(path);
        });
    }

    private static async Task<Rig> NewRigAsync(bool what = false, bool how = false, bool prove = false, ExecutionStrategy strategy = ExecutionStrategy.Adaptive, bool accept = false)
    {
        var h = await DirectHarness.CreateAsync(
            acceptance: accept ? AcceptanceRequirement.HumanRequired : AcceptanceRequirement.NotRequired, whatRequired: what, howRequired: how, proveRequired: prove, proverProfile: prove ? "claude-prover" : null, strategy: strategy);
        var rig = new Rig { H = h, Conversations = new FakeConversationRuntime(h.Runtime) };
        rig.Baselines.Observe(h);
        WhatFixtures.Seed(h.Workspace, Layout);
        return rig;
    }

    private static AgentWhatSignal What() => WhatFixtures.Signal(layout: Layout);

    private static AgentHowSignal How() => HowFixtures.Signal(layout: Layout);

    private static AgentNoChangeSignal NoChange()
        => new(NoChangeCategory.AlreadySatisfied, "The method already has the name.", "src/Greeting.cs");

    private static AgentProveRequestSignal Contract()
        => new("Every caller must keep compiling.", [new AgentProofClaim("c1", "The method is named GetFood().", [new AgentProofEvidenceRequirement("verification", "tests")], "The tests pass.")]);

    private static AgentProofSubmission Pass()
        => new("The claim holds.", [new AgentProofClaimResult("c1", "pass", ["verification:tests"], "Established.")]);

    /// <summary>
    /// Proposes and approves a WHAT in the first turn, which puts the task's specification files in force; the next turn is turn 2. Returns the kept baseline.
    /// </summary>
    private static async Task<ImplementationState> ApprovedAsync(Rig rig)
    {
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        rig.Signals.RaiseWhat(1, What());
        await rig.RunAsync();
        var baseline = Assert.Single(rig.Baselines.Saved).Baseline;
        await rig.ApproveWhatAsync();

        return baseline;
    }

    // ---- before WHAT and HOW approval ------------------------------------------------------------------------------------

    [Fact]
    public async Task The_active_changes_artifacts_may_be_written_before_the_WHAT_is_proposed_and_none_counts_as_implementation()
    {
        var rig = await NewRigAsync(what: true);
        rig.H.Runtime.Enqueue(rig.Writes(Proposal), rig.Writes(Tasks));
        rig.Signals.RaiseWhat(2, What());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingWhat, result.Status);
        var task = await rig.LoadAsync();
        Assert.Empty(task.ImplementationRevisions);
        Assert.Empty(rig.H.Verifier.Ran);
        Assert.Equal(2, rig.H.Runtime.Sends.Count);
    }

    [Theory]
    [InlineData(Source)]
    [InlineData(CurrentSpec)]
    [InlineData("openspec/changes/other/proposal.md")]
    [InlineData("openspec/changes/rename-food/payload.exe")]
    [InlineData(".aw/project.json")]
    public async Task Anything_else_written_beside_them_violates_the_stage_and_is_the_only_path_named(string path)
    {
        foreach (var proposes in new[] { true, false })
        {
            var rig = await NewRigAsync(what: true);
            rig.H.Runtime.Enqueue(rig.Writes(Proposal, path));

            if (proposes)
                rig.Signals.RaiseWhat(1, What());

            var result = await rig.RunAsync();

            Assert.Equal(DirectRunStatus.WhatStageViolation, result.Status);
            Assert.EndsWith($"({path})", result.Reason, StringComparison.Ordinal);
            var task = await rig.LoadAsync();
            Assert.Empty(task.Gates);
            Assert.Empty(task.ImplementationRevisions);
            Assert.Equal("written\n", rig.H.Workspace.Files[path]);          // nothing is reverted
        }
    }

    [Fact]
    public async Task A_task_that_requires_a_WHAT_cannot_run_without_a_place_for_its_files()
    {
        var rig = await NewRigAsync(what: true);

        var result = await rig.RunAsync(layout: false);

        Assert.Equal(DirectRunStatus.Rejected, result.Status);
        Assert.StartsWith("what_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.H.Runtime.Starts);
        Assert.Equal(0, rig.H.Workspace.SpecificationCaptures);
    }

    [Fact]
    public async Task A_later_stretch_is_judged_against_the_state_the_work_began_with_and_may_go_on_authoring()
    {
        var rig = await NewRigAsync(what: true, how: true);
        rig.H.Runtime.Enqueue(rig.Writes(Proposal), rig.Writes(Design));
        rig.Signals.RaiseWhat(1, What());
        rig.Signals.RaiseHow(2, How());
        await rig.RunAsync();
        var baseline = Assert.Single(rig.Baselines.Saved).Baseline;
        await rig.ApproveWhatAsync();

        var result = await rig.ContinueAsync(baseline);

        Assert.Equal(DirectRunStatus.AwaitingHow, result.Status);
        Assert.Empty((await rig.LoadAsync()).ImplementationRevisions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_later_stretch_whose_baseline_does_not_list_the_tasks_artifacts_does_not_start(bool ofAnotherChange)
    {
        var rig = await NewRigAsync(what: true, how: true);
        var baseline = ofAnotherChange
            ? await rig.H.Workspace.CaptureWithSpecificationAsync("unlisted", new SpecificationLayout(activeChange: "another-change"))
            : await rig.H.Workspace.CaptureAsync("unlisted");
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        rig.Signals.RaiseWhat(1, What());
        await rig.RunAsync();
        await rig.ApproveWhatAsync();
        var sent = rig.H.Runtime.Sends.Count;

        var result = await rig.ContinueAsync(baseline);

        Assert.Equal(DirectRunStatus.Rejected, result.Status);
        Assert.StartsWith("specification_baseline_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.H.Runtime.Sends.Count);
    }

    [Fact]
    public async Task Artifacts_authored_before_approval_do_not_make_an_unchanged_implementation_a_result()
    {
        var rig = await NewRigAsync(what: true);
        rig.H.Runtime.Enqueue(rig.Writes(Proposal), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        rig.Signals.RaiseWhat(1, What());
        await rig.RunAsync();
        var baseline = Assert.Single(rig.Baselines.Saved).Baseline;
        await rig.ApproveWhatAsync();

        var result = await rig.ContinueAsync(baseline);

        Assert.Equal(DirectRunStatus.UnchangedWithoutConclusion, result.Status);
        Assert.Empty((await rig.LoadAsync()).ImplementationRevisions);
        Assert.Empty(rig.H.Verifier.Ran);
    }

    [Fact]
    public async Task After_authoring_the_Primary_may_still_conclude_that_no_change_is_required()
    {
        var rig = await NewRigAsync(what: true);
        rig.H.Workspace.RenameToGetFood();
        rig.H.Runtime.Enqueue(rig.Writes(Proposal), DirectHarness.DoesNothing());
        rig.Signals.RaiseWhat(1, What());
        await rig.RunAsync();
        var baseline = Assert.Single(rig.Baselines.Saved).Baseline;
        await rig.ApproveWhatAsync();
        rig.Signals.RaiseNoChange(2, NoChange());

        var result = await rig.ContinueAsync(baseline);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Single((await rig.LoadAsync()).NoChanges);
    }

    [Fact]
    public async Task New_evidence_holds_the_workspace_as_it_was_reported_artifacts_included()
    {
        var rig = await NewRigAsync(what: true);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        rig.Signals.RaiseWhat(1, What());
        await rig.RunAsync();
        var baseline = Assert.Single(rig.Baselines.Saved).Baseline;
        await rig.ApproveWhatAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.Writes(Proposal));
        rig.Signals.RaiseReclassification(2, new AgentReclassificationSignal("A caller needs the old name.", ReclassificationStage.What, "The approved behaviour breaks it."));

        var result = await rig.ContinueAsync(baseline);

        Assert.Equal(DirectRunStatus.WhatStageViolation, result.Status);
    }

    // ---- before the Proof Contract ---------------------------------------------------------------------------------------

    [Fact]
    public async Task The_turn_before_the_Proof_Contract_is_locked_to_specification_authoring_and_the_work_after_it_is_not()
    {
        var rig = await NewRigAsync(what: true, prove: true);
        var baseline = await ApprovedAsync(rig);
        rig.H.Runtime.Enqueue(rig.Writes(Tasks), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(2, Contract());
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.ContinueAsync(baseline);

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        var locked = rig.H.Runtime.SendAuthorities[1];
        Assert.Equal("rename-food", locked.Authoring!.ActiveChange);
        Assert.Equal(["Fixture.sln"], locked.ProtectedPaths);
        Assert.False(locked.Permits(Source));
        var implementing = rig.H.Runtime.SendAuthorities[2];
        Assert.True(implementing.Permits(Source));
        Assert.False(implementing.Permits(Proposal));
        Assert.Contains("openspec/changes/rename-food/", rig.H.Runtime.Sends[1].Prompt);
    }

    [Fact]
    public async Task The_authority_held_for_the_Proof_Contract_says_which_stage_still_awaits_approval()
    {
        var rig = await NewRigAsync(what: true, how: true, prove: true);
        rig.H.Runtime.Enqueue(rig.Writes(Proposal), rig.Writes(Design), rig.Writes(Tasks));
        rig.Signals.RaiseWhat(1, What());
        rig.Signals.RaiseHow(2, How());
        await rig.RunAsync();
        var baseline = Assert.Single(rig.Baselines.Saved).Baseline;
        await rig.ApproveWhatAsync();
        await rig.ContinueAsync(baseline);
        await rig.ApproveHowAsync();

        await rig.ContinueAsync(baseline, maxTurns: 1);

        Assert.Equal([AwaitedStage.What, AwaitedStage.How, AwaitedStage.None], rig.H.Runtime.SendAuthorities.Select(a => a.Awaited));
        Assert.All(rig.H.Runtime.SendAuthorities, a => Assert.True(a.RestrictsCommands));
    }

    [Fact]
    public async Task A_locked_turn_that_wrote_implementation_beside_an_artifact_is_refused_and_names_only_the_implementation()
    {
        var rig = await NewRigAsync(what: true, prove: true);
        var baseline = await ApprovedAsync(rig);
        rig.H.Runtime.Enqueue(rig.Writes(Tasks, Source));
        rig.Signals.RaiseProveRequest(2, Contract());

        var result = await rig.ContinueAsync(baseline);

        Assert.Equal(DirectRunStatus.ProofContractMissing, result.Status);
        Assert.StartsWith("work_before_proof_contract", result.Reason, StringComparison.Ordinal);
        Assert.Contains($"({Source})", result.Reason);
        Assert.Empty((await rig.LoadAsync()).ImplementationRevisions);
    }

    [Fact]
    public async Task Without_a_layout_the_locked_turn_may_write_nothing()
    {
        var rig = await NewRigAsync(prove: true);
        rig.H.Runtime.Enqueue(rig.Writes(Proposal));
        rig.Signals.RaiseProveRequest(1, Contract());

        var result = await rig.RunAsync(layout: false);

        Assert.Equal(DirectRunStatus.ProofContractMissing, result.Status);
        Assert.Same(WriteAuthority.None, Assert.Single(rig.H.Runtime.SendAuthorities));
        Assert.Contains("no file can be created, edited or deleted", rig.H.Runtime.Sends[0].Prompt);
    }

    [Fact]
    public async Task Artifacts_written_in_the_contract_turn_are_not_recorded_as_implementation()
    {
        var rig = await NewRigAsync(what: true, prove: true);
        var baseline = await ApprovedAsync(rig);
        rig.H.Runtime.Enqueue(rig.Writes(Tasks), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(2, Contract());

        var result = await rig.ContinueAsync(baseline, maxTurns: 1);

        Assert.Equal(DirectRunStatus.UnchangedWithoutConclusion, result.Status);
        Assert.Empty((await rig.LoadAsync()).ImplementationRevisions);
    }

    // ---- who never authors, and implementation ---------------------------------------------------------------------------

    [Fact]
    public async Task A_Primary_that_must_delegate_authors_the_WHAT_and_nothing_else()
    {
        var authoring = await NewRigAsync(what: true, strategy: ExecutionStrategy.DelegateExecution);
        authoring.H.Runtime.Enqueue(authoring.Writes(Proposal));
        authoring.Signals.RaiseWhat(1, What());

        var proposed = await authoring.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingWhat, proposed.Status);
        Assert.False(Assert.Single(authoring.H.Runtime.SendAuthorities).Permits(Source));

        var implementing = await NewRigAsync(what: true, strategy: ExecutionStrategy.DelegateExecution);
        implementing.H.Runtime.Enqueue(implementing.Writes(Proposal, Source));
        implementing.Signals.RaiseWhat(1, What());

        var refused = await implementing.RunAsync();

        Assert.Equal(DirectRunStatus.WhatStageViolation, refused.Status);
        Assert.EndsWith($"({Source})", refused.Reason, StringComparison.Ordinal);
        Assert.Empty((await implementing.LoadAsync()).Gates);
    }

    [Fact]
    public async Task Once_implementation_is_permitted_it_runs_under_the_ordinary_rules()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();
            rig.Write(CurrentSpec);
        }));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Equal([false], rig.H.Runtime.LockedSends);
        Assert.Single((await rig.LoadAsync()).ImplementationRevisions);
    }

    [Fact]
    public async Task A_task_without_pre_implementation_stages_keeps_counting_an_artifact_change_as_its_work()
    {
        var rig = await NewRigAsync();
        rig.H.Workspace.RenameToGetFood();
        rig.H.Runtime.Enqueue(rig.Writes(Proposal));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Single((await rig.LoadAsync()).ImplementationRevisions);
    }

    // ---- the exact workspace, whether or not Git reports an artifact -----------------------------------------------------

    private const string Delta = "openspec/changes/rename-food/specs/greeting/spec.md";

    /// <summary>A rig whose project hides <paramref name="path"/> from Git, or not.</summary>
    private static async Task<Rig> HidingAsync(string path, bool ignored, bool what = false, bool how = false, bool accept = false)
    {
        var rig = await NewRigAsync(what, how, accept: accept);

        if (ignored)
            rig.H.Workspace.Ignored.Add(path);

        return rig;
    }

    [Theory]
    [InlineData(CurrentSpec)]
    [InlineData(Proposal)]
    public async Task Without_a_WHAT_stage_a_written_artifact_is_never_concluded_to_be_no_change(string path)
    {
        var rig = await NewRigAsync();
        rig.H.Workspace.RenameToGetFood();
        rig.H.Runtime.Enqueue(rig.Writes(path));
        rig.Signals.RaiseNoChange(1, NoChange());

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.Completed, result.Reason);
        var task = await rig.LoadAsync();
        Assert.Empty(task.NoChanges);
        Assert.Single(task.ImplementationRevisions);
        Assert.Contains(result.Notes, n => n.Contains("no-change conclusion was not recorded", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_a_WHAT_stage_a_current_truth_edit_is_ordinary_work()
    {
        var rig = await NewRigAsync();
        rig.H.Workspace.RenameToGetFood();
        rig.H.Runtime.Enqueue(rig.Writes(CurrentSpec));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Null(Assert.Single((await rig.LoadAsync()).ImplementationRevisions).Specification);
        Assert.Equal(0, rig.H.Workspace.SpecificationCaptures);
    }

    [Theory]
    [InlineData(Design, false)]
    [InlineData(Design, true)]
    [InlineData(Tasks, false)]
    [InlineData(Tasks, true)]
    public async Task A_protected_artifact_is_held_to_the_scope_like_any_protected_path(string path, bool ignored)
    {
        var rig = await HidingAsync(path, ignored, what: true);
        var baseline = await ApprovedAsync(rig);
        rig.H.Runtime.Enqueue(new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();
            rig.Write(path);
        }));
        var definition = rig.H.Definition(1, new WorkspaceScope(protectedPaths: [path])) with { Specification = Layout };

        var result = await rig.Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, definition, baseline);

        Assert.NotEqual(DirectRunStatus.Completed, result.Status);
        Assert.Equal([path], Assert.Single(result.Turns).ScopeViolations.Select(v => v.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_artifact_that_moves_while_the_checks_run_fails_that_verification(bool ignored)
    {
        var rig = await HidingAsync(Design, ignored, what: true);
        var baseline = await ApprovedAsync(rig);
        var moved = false;
        rig.H.Verifier.Override = _ =>
        {
            if (!moved)
                rig.Write(Design, "moved\n");

            moved = true;
            return new CheckExecution(0, false, TimeSpan.FromMilliseconds(5), "Passed!", string.Empty);
        };
        rig.H.Runtime.Enqueue(rig.H.Renames(), DirectHarness.DoesNothing());

        var result = await rig.ContinueAsync(baseline);

        Assert.Equal(VerificationOutcome.Failed, result.Turns[0].Verification);
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(2, (await rig.LoadAsync()).ImplementationRevisions.Length);
    }

    /// <summary>
    /// An implementation of an approved WHAT awaiting ACCEPT, for which a person asked for changes: new semantics, judged against the workspace at that decision.
    /// The next turn is turn 3.
    /// </summary>
    private static async Task<ImplementationState> ChangesRequestedAsync(Rig rig, TurnScript implementation)
    {
        var approved = await ApprovedAsync(rig);
        rig.H.Runtime.Enqueue(implementation);
        await rig.ContinueAsync(approved);
        var snapshot = await rig.H.Service.LoadAsync(Fixture.TaskOne);
        await rig.H.Service.RequestChangesAsync(snapshot, snapshot.Task.PendingGate!.Id, "Look at the description too.");

        return await rig.H.Workspace.CaptureWithSpecificationAsync("decision", Layout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Under_new_semantics_a_written_artifact_is_work_and_not_the_unchanged_earlier_state(bool ignored)
    {
        var rig = await HidingAsync(Design, ignored, what: true, accept: true);
        var baseline = await ChangesRequestedAsync(rig, rig.H.Renames());
        rig.H.Runtime.Enqueue(rig.Writes(Design));
        rig.Signals.RaiseNoChange(3, NoChange());

        var result = await rig.ContinueAsync(baseline);

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        var task = await rig.LoadAsync();
        Assert.Empty(task.NoChanges);
        Assert.Equal(2, task.ImplementationRevisions.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Under_new_semantics_the_untouched_earlier_state_may_still_be_concluded_unchanged(bool ignored)
    {
        var rig = await HidingAsync(Design, ignored, what: true, accept: true);
        var baseline = await ChangesRequestedAsync(rig, new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();
            rig.Write(Design);
        }));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        rig.Signals.RaiseNoChange(3, NoChange());

        var result = await rig.ContinueAsync(baseline);

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Single((await rig.LoadAsync()).NoChanges);
    }

    private static AgentReclassificationSignal Evidence()
        => new("A caller needs the old name.", ReclassificationStage.What, "The approved behaviour breaks it.");

    /// <summary>New evidence raised in the first implementing turn over <paramref name="provisional"/>, then a revised WHAT proposed after <paramref name="later"/>.</summary>
    private static async Task<(Rig Rig, DirectRunResult Result)> ReclassifiedAsync(bool ignored, string provisional, string? later)
    {
        var rig = await NewRigAsync(what: true);

        if (ignored)
            rig.H.Workspace.Ignored.UnionWith([Proposal, Delta, CurrentSpec]);

        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        rig.Signals.RaiseWhat(1, What());
        await rig.RunAsync();
        var baseline = Assert.Single(rig.Baselines.Saved).Baseline;
        await rig.ApproveWhatAsync();
        rig.H.Runtime.Enqueue(
            rig.Writes(provisional),
            later is null ? DirectHarness.DoesNothing() : new TurnScript(() => rig.Write(later, "edited afterwards\n")));
        rig.Signals.RaiseReclassification(2, Evidence());
        rig.Signals.RaiseWhat(3, What());

        return (rig, await rig.ContinueAsync(baseline));
    }

    [Theory]
    [InlineData(false, Tasks)]
    [InlineData(true, Tasks)]
    [InlineData(false, Design)]
    [InlineData(true, Design)]
    [InlineData(true, Source)]
    public async Task Provisional_work_reported_with_new_evidence_is_kept(bool ignored, string path)
    {
        var (rig, result) = await ReclassifiedAsync(ignored, provisional: path, later: null);

        Assert.Equal(DirectRunStatus.AwaitingWhat, result.Status);
        Assert.True(Assert.Single((await rig.LoadAsync()).Reclassifications).ProvisionalWork);
    }

    [Theory]
    [InlineData(false, Proposal)]
    [InlineData(true, Proposal)]
    [InlineData(false, Delta)]
    [InlineData(true, Delta)]
    [InlineData(false, CurrentSpec)]
    [InlineData(true, CurrentSpec)]
    public async Task The_approved_WHAT_and_current_truth_cannot_be_provisional_work(bool ignored, string path)
    {
        var (rig, result) = await ReclassifiedAsync(ignored, provisional: path, later: null);

        Assert.Equal(DirectRunStatus.SpecificationViolation, result.Status);
        Assert.Contains(path, result.Reason, StringComparison.Ordinal);
        var task = await rig.LoadAsync();
        Assert.Empty(task.Reclassifications);
        Assert.Empty(task.ImplementationRevisions);
    }

    [Theory]
    [InlineData(false, Proposal)]
    [InlineData(true, Proposal)]
    [InlineData(false, Delta)]
    [InlineData(true, Delta)]
    public async Task A_WHAT_reopened_by_new_evidence_is_revised_in_its_own_files(bool ignored, string later)
    {
        var (rig, result) = await ReclassifiedAsync(ignored, provisional: Design, later);

        Assert.Equal(DirectRunStatus.AwaitingWhat, result.Status);
        Assert.Equal(2, (await rig.LoadAsync()).Gates.Count(g => g.Type == GateType.What));
    }

    [Theory]
    [InlineData(false, CurrentSpec)]
    [InlineData(true, CurrentSpec)]
    [InlineData(true, Source)]
    public async Task Nothing_else_may_change_after_new_evidence_was_accepted(bool ignored, string later)
    {
        var (rig, result) = await ReclassifiedAsync(ignored, provisional: Design, later);

        Assert.Equal(DirectRunStatus.WhatStageViolation, result.Status);
        Assert.Single((await rig.LoadAsync()).Gates, g => g.Type == GateType.What);
    }

    // ---- the selection ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_workspace_provider_that_cannot_list_artifacts_is_refused_before_anything_starts()
    {
        var rig = await NewRigAsync(what: true);
        var runner = new DirectPathRunner(rig.H.Service, rig.H.Runtime, new PlainWorkspace(rig.H.Workspace), rig.H.Verifier);

        var result = await runner.RunAsync(Fixture.TaskOne, rig.Definition());

        Assert.Equal(DirectRunStatus.Rejected, result.Status);
        Assert.StartsWith("specification_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.H.Runtime.Starts);
    }

    [Fact]
    public async Task A_layout_without_an_active_change_selects_nothing_and_is_refused()
    {
        var rig = await NewRigAsync();

        Assert.Throws<ArgumentException>(() => rig.H.Definition() with { Specification = new SpecificationLayout() });
        Assert.Throws<ArgumentException>(() => WriteAuthority.SpecificationAuthoring(new SpecificationLayout()));
    }

    private sealed class PlainWorkspace(FakeWorkspace workspace) : IImplementationStateProvider
    {
        public Task<ImplementationState> CaptureAsync(string workspacePath, CancellationToken cancellationToken = default)
            => workspace.CaptureAsync(workspacePath, cancellationToken);
    }
}
