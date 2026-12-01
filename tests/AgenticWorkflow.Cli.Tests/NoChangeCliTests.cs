using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Execution.Local;
using AgenticWorkflow.Runtime.Herdr.Pi;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// What a person sees of an unchanged project: an explicit no-change conclusion is shown as exactly that, with its reason and evidence, at the run report, status and
/// ACCEPT; silence over an unchanged project ends blocked under its own exit code and never reads as a result.
/// </summary>
public sealed class NoChangeCliTests
{
    private const string Reason = "The symbol is already exposed.";
    private const string Evidence = "git grep finds the marker in src/Existing.txt.";

    /// <summary>A project that already satisfies its check, and an agent that changes nothing.</summary>
    private static CliHarness NewHarness(string? acceptance, bool concludes = true)
    {
        var harness = new CliHarness(CliHarness.ValidConfig(acceptance: acceptance));
        File.WriteAllText(Path.Combine(harness.Workspace, "src", "Existing.txt"), CliHarness.Symbol + "\n");
        harness.Factory.Signals = new ScriptedSignals();

        if (concludes)
            harness.Factory.Signals.NoChangeByTurn[1] = new AgentNoChangeSignal(NoChangeCategory.AlreadySatisfied, Reason, Evidence);

        return harness;
    }

    private static async Task<WorkflowTask> LoadAsync(CliHarness harness, TaskId runId)
        => (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Task;

    private static void AssertSaysNoChange(string output)
    {
        Assert.Contains("No project change required", output);
        Assert.Contains(Reason, output);
        Assert.Contains(Evidence, output);
    }

    [Theory]
    [InlineData(ExecutionStrategy.Adaptive)]
    [InlineData(ExecutionStrategy.PrimaryOnly)]
    [InlineData(ExecutionStrategy.DelegateExecution)]
    public void The_real_runtime_gives_the_conclusion_tool_to_the_Primary_alone_and_guards_the_roles_that_write(ExecutionStrategy strategy)
    {
        using var harness = NewHarness(acceptance: "human");
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(_ => null));
        var settings = ProjectResolver.Resolve(harness.Workspace, harness.Workspace).Settings;

        var primary = factory.SessionOf(settings, DirectPathRoles.PrimaryRoleId, strategy).Evidence;

        Assert.True(primary.OfferNoChange);
        Assert.True(primary.Guarded);

        // Without specification files in force a Primary that must delegate only reads, and the Worker is held back by nothing.
        var delegating = strategy == ExecutionStrategy.DelegateExecution;
        Assert.Equal(delegating ? PiToolSet.ReadOnly : PiToolSet.All, factory.SessionOf(settings, DirectPathRoles.PrimaryRoleId, strategy).PiTools);

        // With them in force a delegating Primary writes the files and runs nothing in Pi, and the Worker is guarded so that it leaves them alone.
        Assert.Equal(delegating ? PiToolSet.ReadAndWriteFiles : PiToolSet.All, factory.SessionOf(settings, DirectPathRoles.PrimaryRoleId, strategy, keepsSpecification: true).PiTools);
        Assert.True(factory.SessionOf(settings, DirectPathRoles.PrimaryRoleId, strategy, keepsSpecification: true).Evidence.Guarded);
        Assert.True(factory.SessionOf(settings, DirectPathRoles.WorkerRoleId, strategy, keepsSpecification: true).Evidence.Guarded);

        Assert.All([false, true], keeps =>
        {
            Assert.Equal(PiToolSet.All, factory.SessionOf(settings, DirectPathRoles.WorkerRoleId, strategy, keeps).PiTools);
            Assert.All(
                [DirectPathRoles.ReviewerRoleId, DirectPathRoles.ProverRoleId],
                role => Assert.Equal(PiToolSet.ReadAndRunCommands, factory.SessionOf(settings, role, strategy, keeps).PiTools));
        });

        var worker = factory.SessionOf(settings, DirectPathRoles.WorkerRoleId, strategy).Evidence;

        Assert.False(worker.OfferNoChange);
        Assert.False(worker.Guarded);
        Assert.All([DirectPathRoles.ReviewerRoleId, DirectPathRoles.ProverRoleId], role =>
        {
            var evidence = factory.SessionOf(settings, role, strategy).Evidence;
            Assert.False(evidence.OfferNoChange);
            Assert.False(evidence.Guarded);
        });
    }

    [Fact]
    public async Task The_ACCEPT_boundary_status_and_accept_all_say_that_no_project_change_is_required_and_why()
    {
        var harness = NewHarness(acceptance: "human");
        using var _ = harness;

        Assert.Equal(17, await harness.RunAsync("run", "task"));

        var runId = harness.PrintedRunId();
        var gate = harness.PrintedGateId();
        AssertSaysNoChange(harness.Out.ToString());

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        AssertSaysNoChange(harness.Out.ToString());

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString()));
        AssertSaysNoChange(harness.Out.ToString());

        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.NotNull(task.CurrentNoChange);
        Assert.False(task.HasMaterialImplementation);
    }

    [Fact]
    public async Task Without_acceptance_a_verified_conclusion_completes_and_the_report_says_what_the_result_is()
    {
        var harness = NewHarness(acceptance: "none");
        using var _ = harness;

        Assert.Equal(0, await harness.RunAsync("run", "task"));

        AssertSaysNoChange(harness.Out.ToString());
        Assert.Contains("COMPLETED", harness.Out.ToString());
    }

    [Theory]
    [InlineData("human")]
    [InlineData("none")]
    public async Task Silence_over_an_unchanged_project_exits_37_blocked_although_the_check_would_pass(string acceptance)
    {
        var harness = NewHarness(acceptance, concludes: false);
        using var _ = harness;

        Assert.Equal(37, await harness.RunAsync("run", "task"));

        var output = harness.Out.ToString();
        Assert.Contains("BLOCKED - NO PROJECT CHANGE OBSERVED", output);
        Assert.Equal(2, harness.Factory.Runtime.Prompts.Count);
        Assert.StartsWith("No project change was observed.", harness.Factory.Runtime.Prompts[1], StringComparison.Ordinal);

        var runId = harness.PrintedRunId();
        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Empty(task.Gates);
        Assert.Empty(task.Verifications);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.DoesNotContain("No project change required", harness.Out.ToString());

        harness.ResetOutput();
        Assert.NotEqual(0, await harness.RunAsync("continue", runId.ToString()));
    }
}
