using System.Text.Json;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

namespace AgenticWorkflow.Runtime.Herdr.Tests;

/// <summary>
/// The delegation and handback signals, offline: the MCP tools, the hook that records each and only then stops the turn, the Primary's and the Worker's own launches in
/// the runtime, the answer a session gets once nothing listens to it any more, and their panes in a task tab. No Claude, no Herdr, no model.
/// </summary>
public sealed class ClaudeDelegationTests : IDisposable
{
    private const string Full = "mcp__aw__delegate_execution";
    private const string FullHandback = "mcp__aw__return_execution";
    private const string ListTools = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";

    private static readonly ProfileId Profile = new("claude-local");
    private static readonly ProfileId Reviewer = new("independent-reviewer");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "aw-delegation-tests-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _workspace;
    private readonly string _hookExe;

    public ClaudeDelegationTests()
    {
        _workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(_workspace);
        _hookExe = Path.Combine(_root, "hook.exe");
        File.WriteAllText(_hookExe, string.Empty);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ClaudeEvidenceOptions Options(DelegationOrigin? delegation = DelegationOrigin.UserForced, bool handback = false, bool review = false)
        => new() { HookExecutable = _hookExe, EvidenceRoot = Path.Combine(_root, "evidence"), OfferDelegation = delegation, OfferHandback = handback, OfferReview = review };

    private ClaudeEvidenceChannel Channel(DelegationOrigin? delegation = DelegationOrigin.UserForced, bool handback = false)
        => ClaudeEvidenceChannel.TryCreate(
               Options(delegation, handback), _workspace, [], sessionId: null,
               new ChannelOffers(Delegation: delegation, Handback: handback, How: delegation is null && !handback), out var failure)
           ?? throw new InvalidOperationException(failure);

    private sealed class NoState : IImplementationStateProvider
    {
        public Task<ImplementationState> CaptureAsync(string workspacePath, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("a delegation must never capture the workspace");
    }

    private static Dictionary<string, object?> Brief(string brief = "Rename GetMeal() in src and tests.") => new() { ["brief"] = brief };

    private static Dictionary<string, object?> Reasoned(string category = "context_isolation")
        => new() { ["brief"] = "Migrate the importer.", ["reason_category"] = category, ["rationale"] = "The vendor code is better kept apart from this context." };

    private static string Payload(string session, Dictionary<string, object?>? input = null, string tool = Full)
        => JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["session_id"] = session,
            ["hook_event_name"] = "PostToolUse",
            ["prompt_id"] = "p1",
            ["tool_name"] = tool,
            ["tool_use_id"] = "toolu_d",
            ["tool_input"] = input ?? Brief(),
        });

    private static async Task<string> RunHook(ClaudeEvidenceChannel channel, string stdin)
    {
        var output = new StringWriter();
        Assert.Equal(0, await ClaudeHookHandler.RunAsync([channel.Directory], new StringReader(stdin), new NoState(), stdout: output));
        return output.ToString();
    }

    private static string Call(Dictionary<string, object?> arguments, string tool = "delegate_execution")
        => JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0", ["id"] = 4, ["method"] = "tools/call",
            ["params"] = new Dictionary<string, object?> { ["name"] = tool, ["arguments"] = arguments },
        });

    private static async Task<JsonElement> Serve(string channelDirectory, string request)
    {
        var output = new StringWriter();
        await ClaudeClarificationServer.RunAsync(new StringReader(request + "\n"), output, channelDirectory);
        return JsonDocument.Parse(output.ToString()).RootElement.GetProperty("result");
    }

    private static (bool IsError, string Text) Answer(JsonElement result)
        => (result.GetProperty("isError").GetBoolean(), result.GetProperty("content")[0].GetProperty("text").GetString()!);

    [Fact]
    public async Task The_tool_is_offered_and_allowed_only_to_a_session_that_was_given_it()
    {
        using var primary = Channel();

        var tool = Assert.Single((await Serve(primary.Directory, ListTools)).GetProperty("tools").EnumerateArray());
        Assert.Equal(AgentDelegationSignal.ToolName, tool.GetProperty("name").GetString());
        Assert.False(tool.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(ExecutionDelegation.MaxBriefLength, tool.GetProperty("inputSchema").GetProperty("properties").GetProperty("brief").GetProperty("maxLength").GetInt32());

        using var settings = JsonDocument.Parse(File.ReadAllText(primary.SettingsPath));
        Assert.Equal([Full], settings.RootElement.GetProperty("permissions").GetProperty("allow").EnumerateArray().Select(e => e.GetString()!).ToArray());

        using var other = Channel(delegation: null);
        Assert.DoesNotContain(
            AgentDelegationSignal.ToolName,
            (await Serve(other.Directory, ListTools)).GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task A_delegation_is_recorded_for_its_own_session_and_stops_the_turn()
    {
        using var channel = Channel();
        var from = DateTime.UtcNow.Ticks;
        channel.MarkTurnStart();
        await Task.Delay(20);

        var output = await RunHook(channel, Payload(channel.SessionId));

        Assert.Contains("\"continue\":false", output);
        // The controller has not decided yet, and may refuse it: a resumed conversation must not read that it already happened.
        Assert.DoesNotContain("recorded", output);
        Assert.Equal("Rename GetMeal() in src and tests.", Assert.Single(channel.CollectDelegations(from, null)).Brief);
        Assert.Empty(channel.Collect().Problems);
    }

    [Theory]
    [InlineData("foreign", "Rename it.")]
    [InlineData(null, "   ")]
    public async Task A_foreign_or_blank_delegation_is_not_one_and_does_not_stop_the_turn(string? session, string brief)
    {
        using var channel = Channel();
        var from = DateTime.UtcNow.Ticks;

        var output = await RunHook(channel, Payload(session ?? channel.SessionId, Brief(brief)));

        Assert.Empty(output);
        Assert.Empty(channel.CollectDelegations(from, null));
    }

    [Fact]
    public async Task The_server_accepts_one_delegation_per_turn_and_explains_a_malformed_one()
    {
        using var channel = Channel();
        var output = new StringWriter();
        var calls = string.Join('\n', Call(new() { ["nope"] = "x" }), Call(Brief()), Call(Brief()));

        await ClaudeClarificationServer.RunAsync(new StringReader(calls), output, channel.Directory);

        var answers = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Answer(JsonDocument.Parse(l).RootElement.GetProperty("result"))).ToArray();
        Assert.True(answers[0].IsError);
        Assert.False(answers[1].IsError);
        Assert.Contains("Stop now", answers[1].Text);
        Assert.True(answers[2].IsError);
    }

    [Fact]
    public async Task Once_the_session_is_over_a_call_says_nothing_was_recorded_and_how_to_resume()
    {
        var channel = Channel();
        var directory = channel.Directory;
        var tools = ClaudeClarificationServer.Tools.Delegation;
        channel.Dispose();
        var output = new StringWriter();

        // a server that is still running after its session ended, as a pane left at rest keeps it
        await ClaudeClarificationServer.RunAsync(
            new StringReader(Call(Brief()) + "\n"), output, tools, CancellationToken.None, listening: () => Directory.Exists(directory));

        var (isError, text) = Answer(JsonDocument.Parse(output.ToString()).RootElement.GetProperty("result"));
        Assert.True(isError);
        Assert.Contains("Nothing was recorded", text);
        Assert.Contains("Resume workflow", text);
        Assert.Contains("aw continue", text);
    }

    [Fact]
    public async Task A_server_whose_channel_disappears_while_it_runs_stops_accepting_signals()
    {
        var channel = Channel();
        var directory = channel.Directory;
        var input = new GatedReader([ListTools, Call(Brief())], beforeSecond: channel.Dispose);
        var output = new StringWriter();

        await ClaudeClarificationServer.RunAsync(input, output, directory);

        var last = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1];
        Assert.Equal((true, ClaudeClarificationServer.NotListening), Answer(JsonDocument.Parse(last).RootElement.GetProperty("result")));
    }

    private sealed class GatedReader(string[] lines, Action beforeSecond) : TextReader
    {
        private int _next;

        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            if (_next == 1)
                beforeSecond();

            return ValueTask.FromResult(_next < lines.Length ? lines[_next++] : null);
        }
    }

    // ---- a delegation the Primary chooses ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_delegation_the_Primary_chooses_must_state_a_concrete_reason_and_a_required_one_need_not()
    {
        using var adaptive = Channel(DelegationOrigin.Adaptive);
        using var forced = Channel(DelegationOrigin.UserForced);

        static string[] Required(JsonElement tools)
            => [.. Assert.Single(tools.GetProperty("tools").EnumerateArray()).GetProperty("inputSchema").GetProperty("required").EnumerateArray().Select(e => e.GetString()!)];

        Assert.Equal(["brief", "reason_category", "rationale"], Required(await Serve(adaptive.Directory, ListTools)));
        Assert.Equal(["brief"], Required(await Serve(forced.Directory, ListTools)));

        var (isError, text) = Answer(await Serve(adaptive.Directory, Call(Brief())));
        Assert.True(isError);
        Assert.Contains("reason_category", text);
    }

    [Fact]
    public async Task A_reasoned_delegation_is_recorded_with_its_reason()
    {
        using var channel = Channel(DelegationOrigin.Adaptive);
        var from = DateTime.UtcNow.Ticks;
        channel.MarkTurnStart();
        await Task.Delay(20);

        var output = await RunHook(channel, Payload(channel.SessionId, Reasoned()));

        Assert.Contains("\"continue\":false", output);
        var delegation = Assert.Single(channel.CollectDelegations(from, null));
        Assert.Equal((DelegationReasonCategory.ContextIsolation, "The vendor code is better kept apart from this context."), (delegation.Category, delegation.Rationale));
    }

    [Theory]
    [InlineData("user_forced")]
    [InlineData("the_diff_is_large")]
    public async Task A_reason_outside_the_known_categories_is_not_a_delegation(string category)
    {
        using var channel = Channel(DelegationOrigin.Adaptive);
        var from = DateTime.UtcNow.Ticks;

        var output = await RunHook(channel, Payload(channel.SessionId, Reasoned(category)));

        Assert.Empty(output);
        Assert.Empty(channel.CollectDelegations(from, null));
    }

    // ---- the Worker's handback -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Only_the_Worker_is_offered_the_handback_and_it_is_recorded_and_stops_the_turn()
    {
        using var worker = Channel(delegation: null, handback: true);
        var from = DateTime.UtcNow.Ticks;
        worker.MarkTurnStart();
        await Task.Delay(20);

        var tool = Assert.Single((await Serve(worker.Directory, ListTools)).GetProperty("tools").EnumerateArray());
        Assert.Equal(AgentHandbackSignal.ToolName, tool.GetProperty("name").GetString());

        var output = await RunHook(worker, Payload(worker.SessionId, new() { ["reason"] = "The brief needs a decision I cannot make." }, FullHandback));

        Assert.Contains("\"continue\":false", output);
        Assert.Equal("The brief needs a decision I cannot make.", Assert.Single(worker.CollectHandbacks(from, null)).Reason);
        Assert.Empty(worker.CollectDelegations(from, null));
    }

    [Fact]
    public async Task A_session_that_was_not_offered_the_handback_cannot_record_one()
    {
        using var primary = Channel();
        var from = DateTime.UtcNow.Ticks;

        var output = await RunHook(primary, Payload(primary.SessionId, new() { ["reason"] = "No." }, FullHandback));

        Assert.Empty(output);
        Assert.Empty(primary.CollectHandbacks(from, null));
    }

    // ---- the runtime --------------------------------------------------------------------------------------------------------------

    private HerdrAgentRuntime Runtime(FakeHerdrCore core, HerdrTaskTab? tab = null)
        => new(
            new HerdrAgentRuntimeOptions
            {
                Session = tab is null ? "aw-delegation-unit" : "default",
                TaskTab = tab,
                Profiles =
                [
                    ClaudeCodeLaunch.Profile(Profile, evidence: Options()),
                    ClaudeCodeLaunch.Profile(Profile, evidence: Options(delegation: null, handback: true), purpose: AgentSessionPurpose.Worker),
                    ClaudeCodeLaunch.Profile(Reviewer, evidence: Options(delegation: null, review: true), purpose: AgentSessionPurpose.Review),
                ],
                StartupTimeout = TimeSpan.FromSeconds(10),
                CommandTimeout = TimeSpan.FromSeconds(10),
            },
            core,
            core);

    private AgentSessionRequest Request(AgentSessionPurpose purpose) => new(Profile, _workspace, "task one") { Purpose = purpose };

    [Fact]
    public async Task One_profile_launches_a_Primary_that_can_delegate_and_a_Worker_that_can_hand_back()
    {
        await using var runtime = Runtime(new FakeHerdrCore());

        Assert.True(runtime.CanResume(Profile, AgentSessionPurpose.Primary));
        Assert.True(runtime.CanResume(Profile, AgentSessionPurpose.Worker));

        var primary = await runtime.StartSessionAsync(Request(AgentSessionPurpose.Primary));
        var primaryTurn = await runtime.SendTurnAsync(primary, "understand the task");
        var primaryChannel = runtime.EvidenceChannelOf(primary)!;
        await RunHook(primaryChannel, Payload(primaryChannel.SessionId));

        Assert.Single(await runtime.CollectDelegationsAsync(primary, primaryTurn));
        Assert.Empty(await runtime.CollectHandbacksAsync(primary, primaryTurn));

        var worker = await runtime.StartSessionAsync(Request(AgentSessionPurpose.Worker));
        var workerTurn = await runtime.SendTurnAsync(worker, "do the brief");
        var workerChannel = runtime.EvidenceChannelOf(worker)!;
        await RunHook(workerChannel, Payload(workerChannel.SessionId, new() { ["reason"] = "Blocked." }, FullHandback));

        Assert.NotEqual(primaryChannel.SessionId, workerChannel.SessionId);
        Assert.Single(await runtime.CollectHandbacksAsync(worker, workerTurn));
        Assert.Empty(await runtime.CollectDelegationsAsync(worker, workerTurn));
    }

    [Fact]
    public async Task An_independent_role_is_judged_by_the_launch_of_its_own_purpose()
    {
        IAgentSignalSource runtime = Runtime(new FakeHerdrCore());

        Assert.True(runtime.CanSignal(Reviewer, AgentSessionPurpose.Review));

        // it has no implementation launch at all, so asking without the purpose would wrongly refuse the review
        Assert.False(runtime.CanSignal(Reviewer));

        await ((HerdrAgentRuntime)runtime).DisposeAsync();
    }

    [Theory]
    [InlineData(AgentSessionPurpose.Primary, "primary")]
    [InlineData(AgentSessionPurpose.Worker, "worker")]
    public async Task A_pane_is_labelled_with_its_role_and_closed_before_its_conversation_is_opened_again(AgentSessionPurpose purpose, string label)
    {
        var core = new FakeHerdrCore();
        var runtime = Runtime(core, new HerdrTaskTab("space-1", "tab-1", "task-1"));
        await using var disposed = runtime;

        var first = await runtime.StartSessionAsync(Request(purpose));
        var pane = Assert.Single(core.TerminalSnapshot(), t => t.Labels.GetValueOrDefault("aw_run") == "task-1");
        Assert.Equal(label, pane.Labels["aw_role"]);
        var conversation = runtime.ConversationOf(first)!;

        pane.Report("done", null, null);
        await runtime.StopSessionAsync(first);
        Assert.True(pane.Live);

        await runtime.ResumeSessionAsync(Request(purpose), conversation);

        Assert.False(pane.Live);
        Assert.Single(core.TerminalSnapshot(), t => t.Live && t.Labels.GetValueOrDefault("aw_role") == label);
    }
}
