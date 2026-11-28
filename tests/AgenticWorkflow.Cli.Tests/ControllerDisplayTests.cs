using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// Where a task's agents are shown, as the controller records it: asked with the work request, kept with the run (and so across a controller restart), handed to the runtime of
/// every stretch, and never a part of the workflow itself.
/// </summary>
public sealed class ControllerDisplayTests
{
    private const string Objective = "Expose AW_SCRIPTED_SYMBOL from src/Feature.txt.";

    private static readonly AgentDisplayTarget InSpace = new() { Session = "default", Space = "space1" };

    private static CliHarness NewHarness()
    {
        var harness = new CliHarness(CliHarness.ValidConfig(acceptance: "human"));
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();
        harness.Factory.Signals.WhatByTurn[1] = new AgentWhatSignal(Objective, "src/Feature.txt contains the symbol.", "src/ only.", "No new files.", "No refactoring.", "The symbol is present under src/.", "The task names no file.");
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

        return harness;
    }

    private static async Task<TaskId> StartAsync(SupervisedController controller, CliHarness harness, AgentDisplayTarget? display)
    {
        var reply = await controller.SendAsync(new StartTaskRequest { Objective = Objective, WorkingDirectory = harness.Workspace, RequireWhat = true, Display = display });

        return new TaskId(Assert.IsType<WorkflowAcceptedResult>(reply.Result).Task.TaskId);
    }

    private static async Task<ApproveProposalRequest> ApprovalAsync(SupervisedController controller, TaskId runId, AgentDisplayTarget? display)
    {
        var task = await controller.WaitForAsync(runId, t => t.State == WorkflowState.AwaitingHuman && t.PendingRequest is not null, "the WHAT proposal");
        var gate = task.Gates.Single(g => g.Id == task.PendingRequest!.GateId);
        await UntilAsync(() => controller.Supervisor.ActiveRuns == 0);

        return new ApproveProposalRequest
        {
            Proposal = ProposalKind.What,
            TaskId = runId.ToString(),
            GateId = gate.Id.ToString(),
            SemanticRevisionId = gate.Binding.SemanticRevisionId.ToString(),
            ContentHash = gate.What!.ContentHash,
            Display = display,
        };
    }

    private static RunDisplayRecord? RecordOf(CliHarness harness, TaskId runId) => new RunStore(harness.Home).ReadDisplay(runId).Record;

    [Fact]
    public async Task A_task_asked_for_from_a_space_gets_its_own_tab_there_and_keeps_it_for_later_work()
    {
        using var harness = NewHarness();
        await using var controller = await SupervisedController.StartAsync(harness);

        var runId = await StartAsync(controller, harness, InSpace);
        Assert.True((await controller.SendAsync(await ApprovalAsync(controller, runId, display: null))).Ok);
        await UntilAsync(() => harness.Factory.Displays.Count == 2);

        var record = RecordOf(harness, runId)!;
        Assert.Equal(("default", "space1", "tb" + runId.Value.ToString("N")), (record.Session, record.Space, record.Tab));
        Assert.All(harness.Factory.Displays, shown => Assert.Equal(record, shown));
    }

    [Fact]
    public async Task Work_asked_for_from_another_space_is_shown_in_a_new_tab_there()
    {
        using var harness = NewHarness();
        await using var controller = await SupervisedController.StartAsync(harness);

        var runId = await StartAsync(controller, harness, InSpace);
        var first = RecordOf(harness, runId)!;
        Assert.True((await controller.SendAsync(await ApprovalAsync(controller, runId, InSpace with { Space = "space2" }))).Ok);
        await UntilAsync(() => harness.Factory.Displays.Count == 2);

        var moved = harness.Factory.Displays[1]!;
        Assert.Equal("space2", moved.Space);
        Assert.NotEqual(first.Tab, moved.Tab);
    }

    [Fact]
    public async Task A_task_nobody_asked_to_see_runs_without_a_display()
    {
        using var harness = NewHarness();
        await using var controller = await SupervisedController.StartAsync(harness);

        var runId = await StartAsync(controller, harness, display: null);
        await UntilAsync(() => harness.Factory.Displays.Count == 1);

        Assert.Null(Assert.Single(harness.Factory.Displays));
        Assert.Null(RecordOf(harness, runId));
    }

    [Fact]
    public async Task A_replacement_controller_shows_the_resumed_work_in_the_same_tab()
    {
        using var harness = NewHarness();
        var first = await SupervisedController.StartAsync(harness);
        var runId = await StartAsync(first, harness, InSpace);
        var approval = await ApprovalAsync(first, runId, display: null);
        var working = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Factory.Runtime.Turn = async (_, _, token) =>
        {
            working.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return AgentTurnOutcome.Done;
        };
        Assert.True((await first.SendAsync(approval)).Ok);
        await working.Task.WaitAsync(ControllerTestSupport.Patience);
        await first.CrashAsync();

        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);
        await using var second = await SupervisedController.StartAsync(harness);
        await UntilAsync(() => harness.Factory.Displays.Count == 3);

        Assert.Single(harness.Factory.Displays.Distinct());
        Assert.Equal(RecordOf(harness, runId), harness.Factory.Displays[2]);
    }

    [Theory]
    [InlineData("default", "other-machine/space1")]
    [InlineData("default", "")]
    [InlineData("..\\core", "space1")]
    [InlineData(null, "space1")]
    public async Task A_display_that_does_not_name_a_core_and_a_local_space_is_refused_and_starts_nothing(string? session, string space)
    {
        using var harness = NewHarness();
        await using var controller = await SupervisedController.StartAsync(harness);

        var reply = await controller.SendAsync(new StartTaskRequest { Objective = Objective, WorkingDirectory = harness.Workspace, Display = new AgentDisplayTarget { Session = session, Space = space } });

        Assert.False(reply.Ok);
        Assert.Empty(new RunStore(harness.Home).ListRunIds());
        Assert.Empty(harness.Factory.Runtime.StartRequests);
    }

    [Fact]
    public void An_agent_in_a_task_tab_is_given_the_checked_search_path_and_no_other_sessions_identity()
    {
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(name => name == "PATH" ? "checked-path" : null));

        var environment = factory.TaskTabEnvironment();

        Assert.Equal("checked-path", environment.Single(pair => pair.Key.Equals("PATH", StringComparison.OrdinalIgnoreCase)).Value);
        Assert.All(["CLAUDECODE", "CLAUDE_CODE_SESSION_ID", "CLAUDE_CODE_MESSAGING_SOCKET", "CLAUDE_CODE_MESSAGING_TOKEN"], name => Assert.Equal(string.Empty, environment[name]));
        Assert.DoesNotContain(environment.Keys, name => name is "CLAUDE_CONFIG_DIR" or "ANTHROPIC_API_KEY");
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var patience = new CancellationTokenSource(ControllerTestSupport.Patience);

        while (!condition())
            await Task.Delay(25, patience.Token);
    }
}
