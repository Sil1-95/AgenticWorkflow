using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// A specification layout is only reserved for a task until its WHAT materializes. Without a WHAT stage nothing about specifications is observed, allowed or
/// recorded; a task that discovers it needs one gets the change's directory and the authority to write it from the turn after it said so.
/// </summary>
public sealed class ConditionalSpecificationTests
{
    private const string Workspace = @"C:\fixture";

    private sealed class Rig
    {
        public required DirectHarness H { get; init; }

        public required FakeConversationRuntime Conversations { get; init; }

        public InMemoryConversationStore Store { get; } = new();

        public FakeSignals Signals { get; } = new();

        public FakeBaselineSink Baselines { get; } = new();

        public DirectPathRunner Runner()
            => new(H.Service, H.Runtime, H.Workspace, H.Verifier, options: null, evidence: null, new AgentConversationSupport(Conversations, Store), new AgentClarificationSupport(Signals, Baselines, H.Snapshots, H.UnjudgedTurns), guard: H.Runtime, taskContext: H.TaskContext);

        public Task<DirectRunResult> RunAsync(int maxTurns = 3) => Runner().RunAsync(Fixture.TaskOne, H.Definition(maxTurns));

        public Task<DirectRunResult> ContinueAsync(int maxTurns = 3) => Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, H.Definition(maxTurns), Baselines.Saved[^1].Baseline);

        public async Task<WorkflowTask> LoadAsync() => (await H.Service.LoadAsync(Fixture.TaskOne)).Task;

        public string Prompt(int turn) => H.Runtime.Sends[turn - 1].Prompt;

        public TurnScript Writes(params string[] paths) => new(() =>
        {
            foreach (var path in paths)
                H.Workspace.Files[path] = "written\n";
        });
    }

    private static async Task<Rig> NewRigAsync(bool how = false, bool prove = false, ExecutionStrategy strategy = ExecutionStrategy.Adaptive)
    {
        var h = await DirectHarness.CreateAsync(howRequired: how, proveRequired: prove, proverProfile: prove ? "claude-prover" : null, strategy: strategy);
        var rig = new Rig { H = h, Conversations = new FakeConversationRuntime(h.Runtime) };
        rig.Baselines.Observe(h);

        return rig;
    }

    private static AgentReclassificationSignal NeedsWhat()
        => new("Callers disagree about the new name.", ReclassificationStage.What, "The outcome is open.");

    [Fact]
    public async Task A_task_without_a_WHAT_stage_is_captured_as_a_workspace_and_records_no_specification_identity()
    {
        var rig = await NewRigAsync();
        rig.H.Workspace.Files[WhatFixtures.CurrentSpec] = "### Requirement: Greeting\n";
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(0, rig.H.Workspace.SpecificationCaptures);
        Assert.Null(Assert.Single((await rig.LoadAsync()).ImplementationRevisions).Specification);
        Assert.DoesNotContain("openspec/", rig.Prompt(1), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ExecutionStrategy.Adaptive)]
    [InlineData(ExecutionStrategy.DelegateExecution)]
    public async Task A_task_that_requires_a_HOW_alone_may_write_its_design_in_the_first_turn(ExecutionStrategy strategy)
    {
        var rig = await NewRigAsync(how: true, strategy: strategy);
        rig.Signals.RaiseHow(1, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(new TurnScript(() => HowFixtures.Write(rig.H.Workspace)));

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        Assert.Equal(WhatFixtures.Layout.ActiveChange, Assert.Single(rig.H.Runtime.SendAuthorities).Authoring!.ActiveChange);
        Assert.Contains($"{WhatFixtures.Change}/specs/<capability>/design.md", rig.Prompt(1), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_turn_that_waits_for_a_Proof_Contract_gets_no_specification_authority_without_a_WHAT_stage()
    {
        var rig = await NewRigAsync(prove: true);
        rig.H.Runtime.Enqueue(rig.Writes(WhatFixtures.Proposal));

        var result = await rig.RunAsync(maxTurns: 1);

        Assert.Equal(DirectRunStatus.ProofContractMissing, result.Status);
        Assert.StartsWith("work_before_proof_contract", result.Reason, StringComparison.Ordinal);
        Assert.Same(WriteAuthority.None, Assert.Single(rig.H.Runtime.SendAuthorities));
    }

    [Theory]
    [InlineData(ExecutionStrategy.Adaptive)]
    [InlineData(ExecutionStrategy.DelegateExecution)]
    public async Task A_task_that_discovers_it_needs_a_WHAT_is_given_its_files_and_their_authority_from_the_next_turn(ExecutionStrategy strategy)
    {
        var rig = await NewRigAsync(strategy: strategy);
        rig.Signals.RaiseReclassification(1, NeedsWhat());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), new TurnScript(() => WhatFixtures.Seed(rig.H.Workspace)));
        rig.Signals.RaiseWhat(2, WhatFixtures.Signal());          // the report of turn 1 is read first, and proposals beside it

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingWhat, result.Reason);
        Assert.DoesNotContain(WhatFixtures.Change, rig.Prompt(1), StringComparison.Ordinal);
        Assert.Contains(WhatFixtures.Change, rig.Prompt(2), StringComparison.Ordinal);
        Assert.Null(rig.H.Runtime.SendAuthorities[0].Authoring);
        Assert.Equal(WhatFixtures.Layout.ActiveChange, rig.H.Runtime.SendAuthorities[1].Authoring!.ActiveChange);
        Assert.NotNull(Assert.Single((await rig.LoadAsync()).Reclassifications).Specification);

        // Everything after the escalation is judged with the specification files listed, the kept baselines included.
        Assert.All(rig.Baselines.Saved.Skip(1), kept => Assert.NotNull(kept.Baseline.Specification));
        await rig.H.Whats.ApproveAsync(Fixture.TaskOne, (await rig.LoadAsync()).PendingGate!.Id, Workspace);
    }

    [Fact]
    public async Task A_delegating_Primary_that_escalates_is_resumed_in_a_session_that_may_write_the_WHAT()
    {
        var rig = await NewRigAsync(strategy: ExecutionStrategy.DelegateExecution);
        rig.Signals.RaiseReclassification(1, NeedsWhat());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), new TurnScript(() => WhatFixtures.Seed(rig.H.Workspace)));
        rig.Signals.RaiseWhat(2, WhatFixtures.Signal());

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingWhat, result.Reason);
        Assert.NotEqual(rig.H.Runtime.Sends[0].Session, rig.H.Runtime.Sends[1].Session);
    }

    [Fact]
    public async Task A_WHAT_proposed_before_the_task_has_that_stage_is_not_recorded_and_the_agent_is_told_how_to_ask_for_it()
    {
        var rig = await NewRigAsync();
        rig.Signals.RaiseWhat(1, WhatFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.DoesNotContain((await rig.LoadAsync()).Gates, gate => gate.Type == GateType.What);
        Assert.Contains(AgentReclassificationSignal.ToolName, rig.Prompt(2), StringComparison.Ordinal);
        Assert.DoesNotContain(WhatFixtures.Change, rig.Prompt(2), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Work_recorded_before_the_task_had_a_WHAT_stage_can_still_be_concluded_to_need_no_change_under_the_approved_WHAT()
    {
        var rig = await NewRigAsync();
        rig.H.Workspace.Ignored.UnionWith([WhatFixtures.Proposal, WhatFixtures.Delta, WhatFixtures.CurrentSpec]);
        rig.H.Runtime.Enqueue(rig.H.Renames(), DirectHarness.DoesNothing(), new TurnScript(() => WhatFixtures.Seed(rig.H.Workspace)), DirectHarness.DoesNothing());
        await rig.RunAsync();
        var implemented = Assert.Single((await rig.LoadAsync()).ImplementationRevisions);
        var snapshot = await rig.H.Service.LoadAsync(Fixture.TaskOne);
        await rig.H.Service.RequestChangesAsync(snapshot, snapshot.Task.PendingGate!.Id, "Which name is wanted?");
        rig.Signals.RaiseReclassification(2, NeedsWhat());
        rig.Signals.RaiseWhat(3, WhatFixtures.Signal());
        var proposed = await rig.Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, rig.H.Definition(), await rig.H.CaptureAsync());
        Assert.True(proposed.Status == DirectRunStatus.AwaitingWhat, proposed.Reason);
        await rig.H.Whats.ApproveAsync(Fixture.TaskOne, (await rig.LoadAsync()).PendingGate!.Id, Workspace);
        rig.Signals.RaiseNoChange(4, new AgentNoChangeSignal(NoChangeCategory.AlreadySatisfied, "The name is the approved one.", "src/Greeting.cs"));

        var result = await rig.ContinueAsync();

        Assert.Null(implemented.Specification);
        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        var task = await rig.LoadAsync();
        Assert.Single(task.NoChanges);
        Assert.NotNull(task.CurrentImplementationRevision!.Specification);
        Assert.Equal(implemented.Fingerprint, task.CurrentImplementationRevision.Fingerprint);
    }
}
