using System.Text.Json;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Runtime.Herdr.Tests;

/// <summary>
/// The runtime showing a task's agents in a tab of the person's app, against an in-memory core: which terminals it labels, keeps, ends and leaves alone, and that it never
/// stops a core that is not its own or runs one conversation twice.
/// </summary>
public sealed class HerdrTaskTabTests : IAsyncLifetime
{
    private const string TaskId = "11111111-2222-3333-4444-555555555555";

    private static readonly ProfileId Profile = new("claude-local");
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(10);

    private readonly FakeHerdrCore _core = new();
    private readonly string _workspace = Path.Combine(Path.GetTempPath(), "aw-herdr-tab-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<HerdrAgentRuntime> _runtimes = [];

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_workspace);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (var runtime in _runtimes)
            await runtime.DisposeAsync();

        Directory.Delete(_workspace, recursive: true);
    }

    /// <summary>One controller process's runtime for the task; a second one is what a restarted controller creates.</summary>
    private HerdrAgentRuntime NewRuntime()
    {
        var runtime = new HerdrAgentRuntime(
            new HerdrAgentRuntimeOptions
            {
                Session = "default",
                TaskTab = new HerdrTaskTab("space-1", "tab-1", TaskId),
                TaskTabEnvironment = new Dictionary<string, string> { ["PATH"] = "checked-path" },
                Profiles =
                [
                    ClaudeCodeLaunch.Profile(Profile),
                    ClaudeCodeLaunch.Profile(Profile, purpose: AgentSessionPurpose.Review),
                ],
                StartupTimeout = Short,
                CommandTimeout = Short,
            },
            _core,
            _core);

        _runtimes.Add(runtime);
        return runtime;
    }

    private Task<AgentSessionId> StartAsync(HerdrAgentRuntime runtime, AgentSessionPurpose purpose = AgentSessionPurpose.Primary)
        => runtime.StartSessionAsync(new AgentSessionRequest(Profile, _workspace, "task one") { Purpose = purpose });

    private IReadOnlyList<FakeTerminal> OfTheTask() => _core.TerminalSnapshot().Where(t => t.Labels.GetValueOrDefault("aw_run") == TaskId).ToList();

    private FakeTerminal Only() => Assert.Single(OfTheTask());

    [Fact]
    public async Task A_session_is_started_as_a_labelled_terminal_of_the_tasks_tab()
    {
        await StartAsync(NewRuntime());

        var run = Assert.Single(_core.ParamsOf("terminal.run"));
        var labels = run.GetProperty("labels");
        Assert.Equal("space-1", labels.GetProperty("herdr.space").GetString());
        Assert.Equal("tab-1", labels.GetProperty("herdr.tab").GetString());
        Assert.Equal(TaskId, labels.GetProperty("aw_run").GetString());
        Assert.Equal("primary", labels.GetProperty("aw_role").GetString());
        Assert.True(labels.TryGetProperty("aw_runtime", out _));
        Assert.Equal("checked-path", run.GetProperty("env").GetProperty("PATH").GetString());
    }

    [Fact]
    public async Task An_agent_at_rest_stays_in_its_pane_when_its_session_and_the_runtime_end()
    {
        var runtime = NewRuntime();
        var session = await StartAsync(runtime);
        Only().Report("done", null, null);

        await runtime.StopSessionAsync(session);
        await runtime.DisposeAsync();

        Assert.True(Only().Live);
        Assert.DoesNotContain("terminal.kill", _core.Methods);
        Assert.Equal(0, _core.ServerStops);
    }

    [Theory]
    [InlineData("working")]
    [InlineData("blocked")]
    public async Task An_agent_that_is_not_at_rest_ends_with_its_session(string state)
    {
        var runtime = NewRuntime();
        var session = await StartAsync(runtime);
        Only().Report(state, null, null);

        await runtime.StopSessionAsync(session);

        Assert.Empty(OfTheTask());
        Assert.Equal(0, _core.ServerStops);
    }

    [Fact]
    public async Task A_session_that_never_became_ready_is_not_left_in_the_tab()
    {
        _core.StatusAtLaunch = "blocked";
        _core.StatusKindAtLaunch = "permission";

        await Assert.ThrowsAsync<AgentStartupBlockedException>(() => StartAsync(NewRuntime()));

        Assert.Empty(OfTheTask());
    }

    [Fact]
    public async Task A_reviewer_gets_its_own_pane_beside_the_Primarys_which_is_left_untouched()
    {
        var runtime = NewRuntime();
        var primary = await StartAsync(runtime);
        var first = Only();
        first.Report("done", null, null);
        await runtime.StopSessionAsync(primary);

        await StartAsync(runtime, AgentSessionPurpose.Review);

        Assert.True(first.Live);
        Assert.Equal(["primary", "reviewer"], OfTheTask().Select(t => t.Labels["aw_role"]).Order());
    }

    [Fact]
    public async Task A_restarted_controller_replaces_the_resting_Primary_pane_so_one_conversation_never_runs_twice()
    {
        // The first controller disappears without stopping anything.
        await StartAsync(NewRuntime());
        var earlier = Only();
        earlier.Report("idle", null, null);

        await StartAsync(NewRuntime());

        Assert.False(earlier.Live);
        var current = Only();
        Assert.NotEqual(earlier.Address, current.Address);
        Assert.True(current.Live);
    }

    [Theory]
    [InlineData("working", "still working")]
    [InlineData("blocked", "still waiting for you")]
    public async Task Nothing_is_started_while_somebody_is_using_the_Primary_pane(string state, string why)
    {
        await StartAsync(NewRuntime());
        var busy = Only();
        busy.Report(state, null, null);

        var refused = await Assert.ThrowsAsync<AgentRuntimeException>(() => StartAsync(NewRuntime()));

        Assert.Contains(why, refused.Message);
        Assert.True(busy.Live);
        Assert.Single(_core.ParamsOf("terminal.run"));
    }

    [Fact]
    public async Task Terminals_that_are_not_the_tasks_agents_are_never_ended()
    {
        var shell = new FakeTerminal("t50", null, new Dictionary<string, string> { ["herdr.tab"] = "tab-1", ["aw_run"] = TaskId, ["aw_role"] = "primary" }, ["pwsh"], _workspace, _core);
        _core.Terminals[shell.Address] = shell;   // a shell Herdr left behind: it never says what it is doing
        var runtime = NewRuntime();

        var session = await StartAsync(runtime);
        await runtime.StopSessionAsync(session);

        Assert.True(shell.Live);
        Assert.True(_core.Terminals["t99"].Live);
    }

    [Fact]
    public async Task A_shell_put_where_the_agent_was_ends_the_turn_instead_of_being_waited_on()
    {
        var runtime = NewRuntime();
        var session = await StartAsync(runtime);
        var turn = await runtime.SendTurnAsync(session, "do the thing");

        Only().ProcessId += 1;
        Only().Report("idle", null, null);
        var outcome = await runtime.WaitForTurnAsync(session, turn, Short);

        Assert.Equal(AgentTurnStatus.Error, outcome.Status);
        Assert.Contains("another program", outcome.Reason);
    }

    [Theory]
    [InlineData("herdr:0a1b2c3d@default", true)]
    [InlineData("herdr:0a1b2c3d@my-core.2", true)]
    [InlineData("agenticworkflow-0a1b2c3d", false)]
    [InlineData("default", false)]
    [InlineData("herdr:0a1b2c3d@", false)]
    [InlineData(@"herdr:0a1b2c3d@..\core", false)]
    [InlineData(null, false)]
    public void What_a_task_tab_runtime_leaves_behind_is_named_so_it_is_never_taken_for_a_core_of_its_own(string? name, bool owned)
        => Assert.Equal(owned, HerdrTaskTerminals.IsOwnedName(name));

    [Fact]
    public async Task A_prompt_is_not_sent_into_work_the_person_gave_the_agent()
    {
        await StartAsync(NewRuntime());
        var terminal = Only();
        terminal.Report("working", null, null);
        var placement = new TaskTabPlacement(new HerdrTaskTab("space-1", "tab-1", TaskId), new Dictionary<string, string>(), Short, TimeSpan.FromMilliseconds(10));
        var asked = 0;

        await placement.PrepareSendAsync(
            (method, _, _) =>
            {
                if (++asked == 3)
                    terminal.Report("done", null, null);

                return Task.FromResult(JsonSerializer.SerializeToElement(terminal.ToJson()));
            },
            terminal.Address,
            CancellationToken.None);

        Assert.Equal(3, asked);
    }
}
