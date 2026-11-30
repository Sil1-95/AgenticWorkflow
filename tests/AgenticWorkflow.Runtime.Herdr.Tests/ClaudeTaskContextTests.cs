using System.Text.Json;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;
using AgenticWorkflow.Runtime.Herdr.Pi;

namespace AgenticWorkflow.Runtime.Herdr.Tests;

/// <summary>
/// The task context reader in the adapters, offline: the read-only MCP tool and its closed schema, the copy of the context a session is given and nothing else it can
/// name, the pages it serves, a read the hook records nothing of, and the launches of Claude Code and Pi. No Claude, no Herdr, no model.
/// </summary>
public sealed class ClaudeTaskContextTests : IDisposable
{
    private const string Full = "mcp__aw__read_task_context";
    private const string ListTools = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";

    private static readonly ProfileId Profile = new("claude-local");
    private static readonly ProfileId Reviewer = new("independent-reviewer");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "aw-context-tests-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _workspace;
    private readonly string _hookExe;

    public ClaudeTaskContextTests()
    {
        _workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(_workspace);
        _hookExe = Path.Combine(_root, "hook.exe");
        File.WriteAllText(_hookExe, string.Empty);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ClaudeEvidenceOptions Options(bool context = true, bool clarification = false, bool review = false)
        => new() { HookExecutable = _hookExe, EvidenceRoot = Path.Combine(_root, "evidence"), OfferTaskContext = context, OfferClarification = clarification, OfferReview = review };

    private ClaudeEvidenceChannel Channel(bool context = true, bool clarification = false)
        => ClaudeEvidenceChannel.TryCreate(
               Options(context, clarification), _workspace, [], sessionId: null,
               new ChannelOffers(Clarification: clarification, TaskContext: context), out var failure)
           ?? throw new InvalidOperationException(failure);

    private static TaskContextView View(string task, int changes = 0)
    {
        var revisions = Enumerable.Range(2, changes)
            .Select(ordinal => new TaskContextEntry
            {
                Ordinal = ordinal,
                SemanticRevisionId = Guid.NewGuid(),
                RevisionKind = "human_request_changes",
                Kind = TaskContextEntryKind.RequestedChanges,
                Source = TaskContextSource.Person,
                RecordedAt = DateTimeOffset.UnixEpoch,
                GateId = Guid.NewGuid(),
                Text = $"Request {ordinal:D3} {new string('r', 1_900)} é\U0001F370",
                Explanation = "Changes were requested.",
            })
            .ToList();

        return new TaskContextView
        {
            SchemaVersion = TaskContextView.CurrentSchemaVersion,
            TaskId = Guid.NewGuid(),
            State = WorkflowState.Running,
            StateReason = "Running.",
            SemanticRevision = new SemanticRevisionView
            {
                Id = changes == 0 ? Guid.NewGuid() : revisions[^1].SemanticRevisionId,
                Ordinal = changes + 1,
                Kind = changes == 0 ? "initial" : "human_request_changes",
                Explanation = "The current meaning.",
                CreatedAt = DateTimeOffset.UnixEpoch,
                IsCurrent = true,
            },
            OriginalTask = task,
            History = revisions,
            WhatRequired = false,
            What = null,
            HowRequired = false,
            How = null,
            AwaitingDecision = null,
            HasProvisionalWork = false,
            Work = null,
        };
    }

    private static string Call(Dictionary<string, object?>? arguments = null, string tool = AgentTaskContextReader.ToolName)
        => JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0", ["id"] = 4, ["method"] = "tools/call",
            ["params"] = new Dictionary<string, object?> { ["name"] = tool, ["arguments"] = arguments ?? [] },
        });

    private static async Task<JsonElement> Serve(string channelDirectory, string request)
    {
        var output = new StringWriter();
        await ClaudeClarificationServer.RunAsync(new StringReader(request + "\n"), output, channelDirectory);
        return JsonDocument.Parse(output.ToString()).RootElement.GetProperty("result");
    }

    private static async Task<(bool IsError, string Text)> Read(ClaudeEvidenceChannel channel, Dictionary<string, object?>? arguments = null)
    {
        var result = await Serve(channel.Directory, Call(arguments));
        return (result.GetProperty("isError").GetBoolean(), result.GetProperty("content")[0].GetProperty("text").GetString()!);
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

    private sealed class NoState : IImplementationStateProvider
    {
        public Task<ImplementationState> CaptureAsync(string workspacePath, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("a read must never capture the workspace");
    }

    // ---- the tool -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_reader_is_a_read_only_tool_that_names_no_task_or_run()
    {
        using var channel = Channel();

        var tool = Assert.Single((await Serve(channel.Directory, ListTools)).GetProperty("tools").EnumerateArray());

        Assert.Equal(AgentTaskContextReader.ToolName, tool.GetProperty("name").GetString());
        Assert.True(tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        var schema = tool.GetProperty("inputSchema");
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["cursor", "view"], schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.False(schema.TryGetProperty("required", out _));
        Assert.Equal(
            [TaskContextPages.CurrentSection, TaskContextPages.HistorySection, TaskContextPages.WorkSection],
            schema.GetProperty("properties").GetProperty("view").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task A_session_reads_what_it_is_and_the_work_in_pages_and_a_cursor_of_replaced_work_is_refused()
    {
        using var channel = Channel();
        var view = WithWork(View("Rename the method."), new string('n', TaskContextPages.PageCharacters));
        channel.PublishTaskContext(view);
        var arguments = new Dictionary<string, object?> { ["view"] = TaskContextPages.WorkSection };

        var (isError, first) = await Read(channel, arguments);

        Assert.False(isError, first);
        var page = TaskContextPages.Read(view, TaskContextPages.WorkSection);
        Assert.Equal(page.Text, first);
        Assert.Contains("This session is the Worker of the task", first, StringComparison.Ordinal);
        Assert.Contains("the files of this fixture", first, StringComparison.Ordinal);

        arguments["cursor"] = page.NextCursor;
        var (_, second) = await Read(channel, arguments);
        Assert.Equal(TaskContextPages.Read(view, TaskContextPages.WorkSection, page.NextCursor).Text, second);

        channel.PublishTaskContext(WithWork(view, "Shorter notes."));
        var (stale, why) = await Read(channel, arguments);

        Assert.True(stale);
        Assert.Contains("The work changed", why, StringComparison.Ordinal);
        Assert.DoesNotContain("Shorter notes.", why, StringComparison.Ordinal);
    }

    private static TaskContextView WithWork(TaskContextView view, string notes)
        => view with
        {
            Session = new AgentSessionContextView
            {
                Role = AgentSessionPurpose.Worker,
                Profile = Profile.Value,
                Assignment = "carry out the delegated work.",
                Authority = new WriteAuthorityView(WriteAuthorityKind.Implementation, "the files of this fixture."),
                IfBlocked = null,
                MaySignal = false,
                Guidance = "Do the delegated work.",
                ChangedPaths = null,
            },
            Work = new TaskWorkContextView
            {
                Rules = new WorkRulesView
                {
                    Workspace = "workspace",
                    AllowedPaths = ["src/"],
                    ProtectedPaths = [],
                    Prohibitions = "Do not commit.",
                    ReservedForHuman = [],
                    SpecificationChange = null,
                    Checks = [new WorkCheckView("tests", "the tests pass")],
                    OperatingNotes = notes,
                },
                ExecutionStrategy = ExecutionStrategy.Adaptive,
                ImplementationPermitted = true,
                ReviewRequired = false,
                ProveRequired = false,
                ProofContractMissing = false,
                Holder = null,
                Implementation = null,
                Verification = null,
                ProofContract = null,
                Review = null,
                ReviewFindingsOpen = false,
                Proof = null,
                ProofFindingsOpen = false,
                Delegation = null,
                HandedBack = null,
            },
        };

    [Fact]
    public async Task The_reader_is_allowed_without_a_hook_and_only_to_a_session_that_was_given_it()
    {
        using var reader = Channel(clarification: true);
        using var other = Channel(context: false, clarification: true);

        using var settings = JsonDocument.Parse(File.ReadAllText(reader.SettingsPath));
        Assert.Contains(Full, settings.RootElement.GetProperty("permissions").GetProperty("allow").EnumerateArray().Select(e => e.GetString()));
        Assert.DoesNotContain(Full, settings.RootElement.GetProperty("hooks").GetRawText(), StringComparison.Ordinal);
        Assert.True(reader.OffersTaskContext);

        Assert.False(other.OffersTaskContext);
        Assert.DoesNotContain(Full, File.ReadAllText(other.SettingsPath), StringComparison.Ordinal);
        Assert.DoesNotContain(
            AgentTaskContextReader.ToolName,
            (await Serve(other.Directory, ListTools)).GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()));

        other.PublishTaskContext(View("The task."));
        var (isError, text) = await Read(other);
        Assert.True(isError);
        Assert.DoesNotContain("The task.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_reads_the_context_it_was_last_given_as_often_as_it_asks()
    {
        using var channel = Channel();

        var (before, nothing) = await Read(channel);
        Assert.True(before);
        Assert.Contains("could not be read", nothing, StringComparison.Ordinal);

        channel.PublishTaskContext(View("Rename the method."));
        var output = new StringWriter();
        await ClaudeClarificationServer.RunAsync(new StringReader(string.Join('\n', Call(), Call(), Call())), output, channel.Directory);
        var answers = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement.GetProperty("result")).ToArray();

        Assert.Equal(3, answers.Length);
        Assert.All(answers, a => Assert.False(a.GetProperty("isError").GetBoolean()));
        Assert.All(answers, a => Assert.Contains("Rename the method.", a.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal));

        channel.PublishTaskContext(View("Rename the method.", changes: 1));
        Assert.Contains("Request 002", (await Read(channel, new() { ["view"] = "history" })).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_long_history_is_read_whole_by_following_the_cursors_and_each_page_is_the_providers_neutral_one()
    {
        using var channel = Channel();
        var view = View("Rename the method.", changes: 30);
        channel.PublishTaskContext(view);
        var arguments = new Dictionary<string, object?> { ["view"] = TaskContextPages.HistorySection };
        var pages = new List<string>();
        string? cursor = null;

        do
        {
            var (isError, text) = await Read(channel, arguments);
            Assert.False(isError, text);
            var expected = TaskContextPages.Read(view, TaskContextPages.HistorySection, cursor);
            Assert.Equal(expected.Text, text);
            pages.Add(text);
            cursor = expected.NextCursor;
            arguments["cursor"] = cursor;
        }
        while (cursor is not null);

        Assert.True(pages.Count > 4, $"{pages.Count} pages");
        var all = string.Concat(pages);
        Assert.All(view.History, entry => Assert.Contains(entry.Text!, all, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("run_id", "0197d2e1-0000-7000-8000-000000000000")]
    [InlineData("task", "another")]
    [InlineData("view", "transcript")]
    [InlineData("cursor", "history:x")]
    public async Task Nothing_but_the_view_and_a_cursor_the_reader_gave_is_accepted(string name, string value)
    {
        using var channel = Channel();
        channel.PublishTaskContext(View("Rename the method."));

        var (isError, text) = await Read(channel, new() { [name] = value });

        Assert.True(isError);
        Assert.StartsWith("Nothing was read:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Rename the method.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_reads_its_own_context_and_nothing_once_it_is_over()
    {
        using var first = Channel();
        var second = Channel();
        first.PublishTaskContext(View("The first task."));
        second.PublishTaskContext(View("The second task."));

        Assert.Contains("The first task.", (await Read(first)).Text, StringComparison.Ordinal);
        Assert.DoesNotContain("The second task.", (await Read(first)).Text, StringComparison.Ordinal);

        // A server still running when its session ends, as a pane left at rest keeps it, has nothing left to serve.
        var directory = second.Directory;
        var input = new GatedReader([ListTools, Call()], beforeSecond: second.Dispose);
        var output = new StringWriter();
        await ClaudeClarificationServer.RunAsync(input, output, directory);
        var after = JsonDocument.Parse(output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1]).RootElement.GetProperty("result");

        Assert.False(File.Exists(Path.Combine(directory, "task-context.json")));
        Assert.True(after.GetProperty("isError").GetBoolean());
        Assert.DoesNotContain("The second task.", after.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_leaves_no_record_and_does_not_stop_the_turn()
    {
        using var channel = Channel(clarification: true);
        var files = Directory.GetFiles(channel.Directory).Order().ToArray();
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["session_id"] = channel.SessionId,
            ["hook_event_name"] = "PostToolUse",
            ["tool_name"] = Full,
            ["tool_use_id"] = "toolu_c",
            ["tool_input"] = new Dictionary<string, object?>(),
        });
        var output = new StringWriter();

        var code = await ClaudeHookHandler.RunAsync([channel.Directory], new StringReader(payload), new NoState(), stdout: output);

        Assert.Equal(0, code);
        Assert.Empty(output.ToString());
        Assert.Equal(files, Directory.GetFiles(channel.Directory).Order().ToArray());
    }

    // ---- the launches ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_Pi_session_that_only_reads_its_task_is_still_given_the_workflow_server()
    {
        var program = new[] { "pi" };
        var profile = PiLaunch.Profile(Profile, program, Options(), tools: PiToolSet.ReadOnly);

        using var channel = ClaudeEvidenceChannel.TryCreate(profile.Evidence!, _workspace, [], sessionId: null, new ChannelOffers(TaskContext: true), out var failure)
            ?? throw new InvalidOperationException(failure);
        using var bridge = JsonDocument.Parse(File.ReadAllText(Path.Combine(channel.Directory, PiChannelHarness.BridgeFile)));

        Assert.True(bridge.RootElement.GetProperty("mcp").GetBoolean());
    }

    private HerdrAgentRuntime Runtime(FakeHerdrCore core)
        => new(
            new HerdrAgentRuntimeOptions
            {
                Session = "aw-context-unit",
                Profiles =
                [
                    ClaudeCodeLaunch.Profile(Profile, evidence: Options()),
                    ClaudeCodeLaunch.Profile(Reviewer, evidence: Options(context: false, review: true), purpose: AgentSessionPurpose.Review),
                ],
                StartupTimeout = TimeSpan.FromSeconds(10),
                CommandTimeout = TimeSpan.FromSeconds(10),
            },
            core,
            core);

    [Fact]
    public async Task The_runtime_gives_the_context_to_exactly_the_sessions_that_can_read_it()
    {
        await using var runtime = Runtime(new FakeHerdrCore());

        Assert.True(runtime.CanReadTaskContext(Profile, AgentSessionPurpose.Primary));
        Assert.False(runtime.CanReadTaskContext(Reviewer, AgentSessionPurpose.Review));
        Assert.False(runtime.CanReadTaskContext(Profile, AgentSessionPurpose.Worker));
        Assert.False(runtime.CanSignal(Profile, AgentSessionPurpose.Primary));   // reading is not a way to tell the workflow anything

        var primary = await runtime.StartSessionAsync(new AgentSessionRequest(Profile, _workspace, "task one"));
        var reviewer = await runtime.StartSessionAsync(new AgentSessionRequest(Reviewer, _workspace, "task one") { Purpose = AgentSessionPurpose.Review });

        await runtime.PublishTaskContextAsync(primary, View("Rename the method."));

        Assert.Contains("Rename the method.", (await Read(runtime.EvidenceChannelOf(primary)!)).Text, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AgentRuntimeException>(() => runtime.PublishTaskContextAsync(reviewer, View("Rename the method.")));

        var directory = runtime.EvidenceChannelOf(primary)!.Directory;
        await runtime.StopSessionAsync(primary);
        Assert.False(Directory.Exists(directory));
    }
}
