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
/// it, and that nothing changes for a task without a layout or once implementation is permitted.
/// </summary>
public sealed class SpecificationAuthoringRunnerTests
{
    private const string CurrentSpec = "openspec/specs/greeting/spec.md";
    private const string Proposal = "openspec/changes/rename-food/proposal.md";
    private const string Design = "openspec/changes/rename-food/design.md";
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
            => new(H.Service, H.Runtime, H.Workspace, H.Verifier, options: null, evidence: null, new AgentConversationSupport(Conversations, Store), new AgentClarificationSupport(Signals, Baselines), guard: H.Runtime);

        public DirectTaskDefinition Definition(int maxTurns = 3, bool layout = true)
            => H.Definition(maxTurns, new WorkspaceScope(protectedPaths: ["Fixture.sln"])) with { Specification = layout ? Layout : null };

        public Task<DirectRunResult> RunAsync(int maxTurns = 3, bool layout = true) => Runner().RunAsync(Fixture.TaskOne, Definition(maxTurns, layout));

        public Task<DirectRunResult> ContinueAsync(ImplementationState baseline) => Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, Definition(), baseline);

        public async Task ApproveWhatAsync()
        {
            var task = (await H.Service.LoadAsync(Fixture.TaskOne)).Task;
            await new WhatService(H.Service).ApproveAsync(Fixture.TaskOne, task.PendingGate!.Id);
        }

        public async Task ApproveHowAsync()
        {
            var task = (await H.Service.LoadAsync(Fixture.TaskOne)).Task;
            await new HowService(H.Service).ApproveAsync(Fixture.TaskOne, task.PendingGate!.Id);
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
        return rig;
    }

    private static AgentWhatSignal What()
        => new("Rename GetMeal() to GetFood().", "Callers use GetFood().", "The greeting.", "None.", "Nothing else.", "The tests pass.", "Asked for.");

    private static AgentHowSignal How()
        => new("Rename in place.", "The greeting.", "Unchanged.", "None.", "None.", "The tests.", "Smallest change.");

    private static AgentNoChangeSignal NoChange()
        => new(NoChangeCategory.AlreadySatisfied, "The method already has the name.", "src/Greeting.cs");

    private static AgentProveRequestSignal Contract()
        => new("Every caller must keep compiling.", [new AgentProofClaim("c1", "The method is named GetFood().", [new AgentProofEvidenceRequirement("verification", "tests")], "The tests pass.")]);

    private static AgentProofSubmission Pass()
        => new("The claim holds.", [new AgentProofClaimResult("c1", "pass", ["verification:tests"], "Established.")]);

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
    public async Task Without_a_layout_an_openspec_artifact_written_before_approval_violates_the_stage_as_before()
    {
        var rig = await NewRigAsync(what: true);
        rig.H.Runtime.Enqueue(rig.Writes(Proposal));
        rig.Signals.RaiseWhat(1, What());

        var result = await rig.RunAsync(layout: false);

        Assert.Equal(DirectRunStatus.WhatStageViolation, result.Status);
        Assert.Contains(Proposal, result.Reason);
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

        Assert.Equal(DirectRunStatus.Completed, result.Status);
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
        var rig = await NewRigAsync(prove: true);
        rig.H.Runtime.Enqueue(rig.Writes(Proposal, Tasks), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var locked = rig.H.Runtime.SendAuthorities[0];
        Assert.Equal("rename-food", locked.Authoring!.ActiveChange);
        Assert.Equal(["Fixture.sln"], locked.ProtectedPaths);
        Assert.Same(WriteAuthority.Implementation, rig.H.Runtime.SendAuthorities[1]);
        Assert.Contains("openspec/changes/rename-food/", rig.H.Runtime.Sends[0].Prompt);
    }

    [Fact]
    public async Task A_locked_turn_that_wrote_implementation_beside_an_artifact_is_refused_and_names_only_the_implementation()
    {
        var rig = await NewRigAsync(prove: true);
        rig.H.Runtime.Enqueue(rig.Writes(Proposal, Source));
        rig.Signals.RaiseProveRequest(1, Contract());

        var result = await rig.RunAsync();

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
        var rig = await NewRigAsync(prove: true);
        rig.H.Runtime.Enqueue(rig.Writes(Proposal), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());

        var result = await rig.RunAsync(maxTurns: 1);

        Assert.Equal(DirectRunStatus.UnchangedWithoutConclusion, result.Status);
        Assert.Empty((await rig.LoadAsync()).ImplementationRevisions);
    }

    // ---- who never authors, and implementation ---------------------------------------------------------------------------

    [Fact]
    public async Task A_Primary_that_must_delegate_writes_no_artifact()
    {
        var rig = await NewRigAsync(what: true, strategy: ExecutionStrategy.DelegateExecution);
        rig.H.Runtime.Enqueue(rig.Writes(Proposal));
        rig.Signals.RaiseWhat(1, What());

        var result = await rig.RunAsync();

        Assert.NotEqual(DirectRunStatus.AwaitingWhat, result.Status);
        Assert.Contains(Proposal, result.Reason);
        Assert.Empty((await rig.LoadAsync()).Gates);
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
    [InlineData(CurrentSpec, false)]
    [InlineData(CurrentSpec, true)]
    [InlineData(Proposal, false)]
    [InlineData(Proposal, true)]
    public async Task A_written_artifact_is_never_concluded_to_be_no_change(string path, bool ignored)
    {
        var rig = await HidingAsync(path, ignored);
        rig.H.Workspace.RenameToGetFood();
        rig.H.Runtime.Enqueue(rig.Writes(path));
        rig.Signals.RaiseNoChange(1, NoChange());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.Empty(task.NoChanges);
        Assert.Single(task.ImplementationRevisions);
        Assert.Contains(result.Notes, n => n.Contains("no-change conclusion was not recorded", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_current_truth_edit_during_implementation_is_work_like_any_other(bool ignored)
    {
        var rig = await HidingAsync(CurrentSpec, ignored);
        rig.H.Workspace.RenameToGetFood();
        rig.H.Runtime.Enqueue(rig.Writes(CurrentSpec));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Single((await rig.LoadAsync()).ImplementationRevisions);
    }

    [Theory]
    [InlineData(CurrentSpec, false)]
    [InlineData(CurrentSpec, true)]
    [InlineData(Proposal, false)]
    [InlineData(Proposal, true)]
    public async Task A_protected_artifact_is_held_to_the_scope_like_any_protected_path(string path, bool ignored)
    {
        var rig = await HidingAsync(path, ignored);
        rig.H.Runtime.Enqueue(new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();
            rig.Write(path);
        }));
        var definition = rig.H.Definition(1, new WorkspaceScope(protectedPaths: [path])) with { Specification = Layout };

        var result = await rig.Runner().RunAsync(Fixture.TaskOne, definition);

        Assert.NotEqual(DirectRunStatus.Completed, result.Status);
        Assert.Equal([path], Assert.Single(result.Turns).ScopeViolations.Select(v => v.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_artifact_that_moves_while_the_checks_run_fails_that_verification(bool ignored)
    {
        var rig = await HidingAsync(CurrentSpec, ignored);
        var moved = false;
        rig.H.Verifier.Override = _ =>
        {
            if (!moved)
                rig.Write(CurrentSpec);

            moved = true;
            return new CheckExecution(0, false, TimeSpan.FromMilliseconds(5), "Passed!", string.Empty);
        };
        rig.H.Runtime.Enqueue(rig.H.Renames(), DirectHarness.DoesNothing());

        var result = await rig.RunAsync();

        Assert.Equal(VerificationOutcome.Failed, result.Turns[0].Verification);
        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Equal(2, (await rig.LoadAsync()).ImplementationRevisions.Length);
    }

    /// <summary>An implementation awaiting ACCEPT, for which a person asked for changes: new semantics, judged against the workspace at that decision.</summary>
    private static async Task<ImplementationState> ChangesRequestedAsync(Rig rig)
    {
        await rig.RunAsync();
        var snapshot = await rig.H.Service.LoadAsync(Fixture.TaskOne);
        await rig.H.Service.RequestChangesAsync(snapshot, snapshot.Task.PendingGate!.Id, "Look at the description too.");

        return await rig.H.Workspace.CaptureWithSpecificationAsync("decision", Layout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Under_new_semantics_a_written_artifact_is_work_and_not_the_unchanged_earlier_state(bool ignored)
    {
        var rig = await HidingAsync(CurrentSpec, ignored, accept: true);
        rig.H.Runtime.Enqueue(rig.H.Renames(), rig.Writes(CurrentSpec));
        var baseline = await ChangesRequestedAsync(rig);
        rig.Signals.RaiseNoChange(2, NoChange());

        var result = await rig.ContinueAsync(baseline);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        var task = await rig.LoadAsync();
        Assert.Empty(task.NoChanges);
        Assert.Equal(2, task.ImplementationRevisions.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Under_new_semantics_the_untouched_earlier_state_may_still_be_concluded_unchanged(bool ignored)
    {
        var rig = await HidingAsync(CurrentSpec, ignored, accept: true);
        rig.H.Runtime.Enqueue(
            new TurnScript(() =>
            {
                rig.H.Workspace.RenameToGetFood();
                rig.Write(CurrentSpec);
            }),
            DirectHarness.DoesNothing());
        var baseline = await ChangesRequestedAsync(rig);
        rig.Signals.RaiseNoChange(2, NoChange());

        var result = await rig.ContinueAsync(baseline);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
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
    [InlineData(false, Proposal)]
    [InlineData(true, Proposal)]
    [InlineData(false, CurrentSpec)]
    [InlineData(true, CurrentSpec)]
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
    [InlineData(false, CurrentSpec)]
    [InlineData(true, CurrentSpec)]
    [InlineData(false, Delta)]
    [InlineData(true, Delta)]
    [InlineData(true, Source)]
    public async Task Nothing_may_change_after_new_evidence_was_accepted(bool ignored, string later)
    {
        var (rig, result) = await ReclassifiedAsync(ignored, provisional: Proposal, later);

        Assert.Equal(DirectRunStatus.WhatStageViolation, result.Status);
        Assert.Single((await rig.LoadAsync()).Gates, g => g.Type == GateType.What);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_freeze_holds_across_the_approval_of_the_revised_WHAT(bool ignored)
    {
        var rig = await HidingAsync(Proposal, ignored, what: true, how: true);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        rig.Signals.RaiseWhat(1, What());
        await rig.RunAsync();
        await rig.ApproveWhatAsync();

        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        rig.Signals.RaiseHow(2, How());
        await rig.ContinueAsync(rig.Baselines.Saved[^1].Baseline);
        await rig.ApproveHowAsync();

        rig.H.Runtime.Enqueue(rig.Writes(Proposal), DirectHarness.DoesNothing());
        rig.Signals.RaiseReclassification(3, Evidence());
        rig.Signals.RaiseWhat(4, What());
        await rig.ContinueAsync(rig.Baselines.Saved[^1].Baseline);
        await rig.ApproveWhatAsync();

        // Edited while the decision was pending.
        rig.Write(Proposal, "edited afterwards\n");
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        rig.Signals.RaiseHow(5, How());

        var result = await rig.ContinueAsync(rig.Baselines.Saved[^1].Baseline);

        Assert.Equal(DirectRunStatus.HowStageViolation, result.Status);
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
        Assert.Null(rig.H.Definition().Specification);
    }

    private sealed class PlainWorkspace(FakeWorkspace workspace) : IImplementationStateProvider
    {
        public Task<ImplementationState> CaptureAsync(string workspacePath, CancellationToken cancellationToken = default)
            => workspace.CaptureAsync(workspacePath, cancellationToken);
    }
}
