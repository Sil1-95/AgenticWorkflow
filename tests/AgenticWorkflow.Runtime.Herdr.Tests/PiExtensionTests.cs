using System.Diagnostics;
using System.Text.Json;
using AgenticWorkflow.Application.Evidence;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;
using AgenticWorkflow.Runtime.Herdr.Pi;

namespace AgenticWorkflow.Runtime.Herdr.Tests;

/// <summary>A test that runs the real Pi extension under Node against a stand-in for Pi's extension API. Skipped where Node or the built hook executable is not available.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class NodeFactAttribute : FactAttribute
{
    public NodeFactAttribute()
    {
        if (PiExtensionTests.Node() is null)
            Skip = "Needs Node.js on PATH.";
        else if (PiExtensionTests.Hook() is null)
            Skip = "Needs the built hook executable (build the solution first).";
    }
}

/// <summary>
/// The extension AgenticWorkflow gives a Pi session, run for real under Node with a stand-in for Pi's extension API and the real hook executable. It proves what the extension
/// does with the session id Pi's own session manager reports, how often it asks for a record, when it stops the turn, what it refuses, and what it reports about the launch. Pi itself
/// is proven live.
/// </summary>
public sealed class PiExtensionTests : IDisposable
{
    private const string Model = "llama/Qwen3.8-27B";
    private const string HowTool = "mcp__aw__propose_how";

    private static readonly string Driver = """
        import { pathToFileURL } from "node:url";
        const [dir, scenarioJson] = [process.argv[2], process.argv[3]];
        const sc = JSON.parse(scenarioJson);
        const handlers = {};
        const servers = [];
        let aborts = 0;
        const pi = {
          registerMcpServer: (name, config) => servers.push({ name, config }),
          on: (event, handler) => { (handlers[event] ??= []).push(handler); },
          getThinkingLevel: () => sc.thinking,
        };
        const context = (session) => ({ sessionManager: { getSessionId: () => session }, model: sc.model, cwd: sc.cwd ?? dir, abort: () => { aborts++; } });
        const module = await import(pathToFileURL(dir + "/aw-pi-extension.mjs").href);
        module.default(pi);
        await handlers.session_start[0]({}, context(sc.session));
        const blocked = [];
        for (const command of sc.commands) {
          const result = await handlers.tool_call[0]({ toolName: "bash", input: { command } }, context(sc.session));
          blocked.push(!!(result && result.block));
        }
        const readResult = await handlers.tool_call[0]({ toolName: "read", input: { command: "git commit" } }, context(sc.session));
        const answered = [];
        for (const r of sc.results) {
          const content = r.output === undefined ? [] : [{ type: "text", text: r.output }];
          const answer = await handlers.tool_result[0]({ toolName: r.tool, isError: !!r.isError, toolCallId: r.id, input: r.input, content }, context(r.session ?? sc.session));
          answered.push(answer?.content ? answer.content.map((part) => part.text) : null);
        }
        if (sc.issued) {
          const content = sc.issued.map((id) => ({ type: "toolCall", id }));
          await handlers.turn_end[0]({ message: { content } }, context(sc.session));
        }
        const refusals = [];
        for (const call of sc.calls ?? []) {
          const result = await handlers.tool_call[0]({ toolName: call.tool, input: call.input ?? {} }, context(sc.session));
          refusals.push(result && result.block ? result.reason : null);
        }
        console.log(JSON.stringify({ servers, answered, blocked, readBlocked: !!(readResult && readResult.block), refusals, aborts, handlers: Object.keys(handlers).sort() }));
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "aw-pi-ext-tests-" + Guid.NewGuid().ToString("N")[..8]);

    public PiExtensionTests() => Directory.CreateDirectory(Path.Combine(_root, "workspace"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    internal static string? Node()
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in OperatingSystem.IsWindows() ? new[] { "node.exe" } : ["node"])
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim('"'), name);

                    if (File.Exists(candidate))
                        return candidate;
                }
                catch (ArgumentException)
                {
                    // a malformed PATH entry cannot hold node
                }
            }
        }

        return null;
    }

    internal static string? Hook()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgenticWorkflow.sln")))
            directory = directory.Parent;

        if (directory is null)
            return null;

        foreach (var configuration in new[] { "Debug", "Release" })
        {
            var path = Path.Combine(directory.FullName, "src", "AgenticWorkflow.ClaudeEvidenceHook", "bin", configuration, "net10.0", "AgenticWorkflow.ClaudeEvidenceHook.exe");

            if (File.Exists(path))
                return path;
        }

        return null;
    }

    private static Dictionary<string, object?> How(string choice)
        => new()
        {
            ["base_designs"] = Array.Empty<string>(),
            ["summary"] = "One new file with a pure function.",
            ["decisions"] = new[] { new Dictionary<string, object?> { ["decision"] = choice, ["artifact"] = "openspec/changes/aw-0197d2e1/design.md" } },
        };

    private ClaudeEvidenceChannel Channel()
    {
        var options = new ClaudeEvidenceOptions { HookExecutable = Hook()!, EvidenceRoot = Path.Combine(_root, "evidence"), OfferHow = true, OfferReviewRequest = true };
        var harness = new PiChannelHarness(1, Model, "low");

        return ClaudeEvidenceChannel.TryCreate(options with { Harness = harness }, Path.Combine(_root, "workspace"), [], sessionId: null, clarification: false, what: false, how: true, reclassification: false, reviewRequest: true, review: false, out var failure)
               ?? throw new InvalidOperationException(failure);
    }

    private ClaudeEvidenceChannel GuardedChannel()
    {
        var options = new ClaudeEvidenceOptions { HookExecutable = Hook()!, EvidenceRoot = Path.Combine(_root, "evidence"), OfferProveRequest = true, Guarded = true };
        var harness = new PiChannelHarness(1, Model, "low");

        return ClaudeEvidenceChannel.TryCreate(options with { Harness = harness }, Path.Combine(_root, "workspace"), [], sessionId: null, new ChannelOffers(ProveRequest: true, Guard: true), out var failure)
               ?? throw new InvalidOperationException(failure);
    }

    private static object ToolCalls(ClaudeEvidenceChannel channel)
        => new
        {
            session = channel.SessionId,
            thinking = "low",
            model = new { provider = "llama", id = "Qwen3.8-27B" },
            commands = Array.Empty<string>(),
            results = Array.Empty<object>(),
            calls = new object[]
            {
                new { tool = "write", input = new { path = "a.txt", content = "x" } },
                new { tool = "edit", input = new { path = "a.txt" } },
                new { tool = "bash", input = new { command = "echo x > a.txt" } },
                new { tool = "some_extension_tool", input = new { } },
                new { tool = "read", input = new { path = "a.txt" } },
                new { tool = "bash", input = new { command = "git status" } },
                new { tool = "mcp__aw__request_prove", input = new { } },
            },
        };

    private static bool[] Refused(JsonDocument result)
        => [.. result.RootElement.GetProperty("refusals").EnumerateArray().Select(r => r.ValueKind == JsonValueKind.String)];

    [NodeFact]
    public async Task A_locked_pi_session_is_refused_the_same_tools_as_a_locked_claude_session_and_an_unlocked_one_none()
    {
        using var channel = GuardedChannel();

        using var open = await RunAsync(channel, ToolCalls(channel));

        Assert.Equal([false, false, false, false, false, false, false], Refused(open));

        channel.SetWriteAuthority(WriteAuthority.None);
        using var locked = await RunAsync(channel, ToolCalls(channel));

        Assert.Equal([true, true, true, true, false, false, false], Refused(locked));
        Assert.Contains("request_prove", locked.RootElement.GetProperty("refusals")[0].GetString());
    }

    [NodeFact]
    public async Task A_pi_session_locked_to_specification_authoring_may_write_the_active_changes_artifacts_with_its_file_tools_only()
    {
        using var channel = GuardedChannel();
        channel.SetWriteAuthority(WriteAuthority.SpecificationAuthoring(new SpecificationLayout(activeChange: "add-login")));
        const string proposal = "openspec/changes/add-login/proposal.md";
        var workspace = Path.Combine(_root, "workspace");

        var scenario = new
        {
            session = channel.SessionId,
            cwd = workspace,
            thinking = "low",
            model = new { provider = "llama", id = "Qwen3.8-27B" },
            commands = Array.Empty<string>(),
            results = Array.Empty<object>(),
            calls = new object[]
            {
                new { tool = "write", input = new { path = proposal, content = "x" } },
                new { tool = "edit", input = new { path = Path.Combine(workspace, "openspec", "changes", "add-login", "tasks.md") } },
                new { tool = "write", input = new { path = "openspec/specs/auth/spec.md", content = "x" } },
                new { tool = "edit", input = new { path = "a.txt" } },
                new { tool = "write", input = new { path = "@" + proposal, content = "x" } },
                new { tool = "bash", input = new { command = $"echo x > {proposal}" } },
            },
        };

        using var result = await RunAsync(channel, scenario);

        Assert.Equal([false, false, true, true, true, true], Refused(result));
    }

    private async Task LoseTheHookAsync(ClaudeEvidenceChannel channel)
    {
        var bridge = Path.Combine(channel.Directory, PiChannelHarness.BridgeFile);
        var node = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(bridge))!;
        node["hook"] = Path.Combine(_root, "missing-hook.exe");
        await File.WriteAllTextAsync(bridge, node.ToJsonString());
    }

    [NodeFact]
    public async Task A_locked_pi_session_whose_check_cannot_run_refuses_everything()
    {
        using var channel = GuardedChannel();
        channel.SetWriteAuthority(WriteAuthority.None);
        await LoseTheHookAsync(channel);

        using var result = await RunAsync(channel, ToolCalls(channel));

        Assert.All(Refused(result), Assert.True);
    }

    [NodeFact]
    public async Task A_pi_session_whose_guard_cannot_run_reports_it_is_refused_every_shell_command_and_is_not_used()
    {
        using var channel = Channel();
        await LoseTheHookAsync(channel);

        using var result = await RunAsync(channel, Scenario(channel, commands: ["git status"]));

        Assert.True(Assert.Single(result.RootElement.GetProperty("blocked").EnumerateArray()).GetBoolean());
        Assert.Contains("could not reach its guard", await channel.VerifyStartedAsync(CancellationToken.None));
    }

    [NodeFact]
    public async Task An_unlocked_pi_session_is_refused_the_command_line_handed_to_another_shell_and_told_why()
    {
        using var channel = Channel();
        string[] refused =
        [
            "cmd /c aw accept 1",
            "powershell -NoProfile -Command \"aw accept 1\"",
            "pwsh -c 'aw approve 1'",
            "bash -c \"aw abort 1\"",
            "powershell -Command \"Start-Process aw -ArgumentList accept\"",
            "dotnet C:/x/aw.dll accept 1",
        ];

        using var result = await RunAsync(channel, new
        {
            session = channel.SessionId,
            thinking = "low",
            model = new { provider = "llama", id = "Qwen3.8-27B" },
            commands = Array.Empty<string>(),
            results = Array.Empty<object>(),
            calls = refused.Select(command => new { tool = "bash", input = new { command } }).Append(new { tool = "bash", input = new { command = "git status" } }).ToArray(),
        });

        var reasons = result.RootElement.GetProperty("refusals").EnumerateArray().Select(r => r.GetString()).ToArray();

        Assert.All(reasons.Take(refused.Length), reason => Assert.Contains("Use your AgenticWorkflow tools", reason));
        Assert.Null(reasons[^1]);
    }

    private static async Task<JsonDocument> RunAsync(ClaudeEvidenceChannel channel, object scenario)
    {
        var driver = Path.Combine(channel.Directory, "driver.mjs");
        await File.WriteAllTextAsync(driver, Driver);

        var start = new ProcessStartInfo(Node()!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = channel.Directory };
        start.ArgumentList.Add(driver);
        start.ArgumentList.Add(channel.Directory);
        start.ArgumentList.Add(JsonSerializer.Serialize(scenario));

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);

        Assert.True(process.ExitCode == 0, await error);

        return JsonDocument.Parse(await output);
    }

    private static object Scenario(ClaudeEvidenceChannel channel, string[]? commands = null, object[]? results = null)
        => new
        {
            session = channel.SessionId,
            thinking = "low",
            model = new { provider = "llama", id = "Qwen3.8-27B" },
            commands = commands ?? [],
            results = results ?? [],
        };

    [NodeFact]
    public async Task The_extension_hosts_the_workflow_mcp_server_for_this_session_only_and_listens_to_nothing_else()
    {
        using var channel = Channel();

        using var result = await RunAsync(channel, Scenario(channel));
        var server = Assert.Single(result.RootElement.GetProperty("servers").EnumerateArray());
        var config = server.GetProperty("config");

        Assert.Equal("aw", server.GetProperty("name").GetString());
        Assert.Equal(Path.GetFullPath(Hook()!), config.GetProperty("command").GetString());
        Assert.Equal(["--mcp", channel.Directory], config.GetProperty("args").EnumerateArray().Select(a => a.GetString()!).ToArray());
        Assert.Equal(["session_start", "tool_call", "tool_result", "turn_end"], result.RootElement.GetProperty("handlers").EnumerateArray().Select(h => h.GetString()!).ToArray());
    }

    // ---- what a reviewer or prover ran ------------------------------------------------------------------------------------------

    private const string Candidate = "0197d2e1-5c3a-7b8e-9f10-2a3b4c5d6e7f";

    [NodeFact]
    public async Task A_pi_prover_sees_each_command_s_own_result_followed_by_the_reference_it_was_recorded_under()
    {
        using var channel = ProverChannel();

        using var result = await RunAsync(channel, Turn(
            channel,
            [new { tool = "bash", id = "first", input = new { command = "python check.py" }, output = "2.68" }, new { tool = "bash", id = "second", input = new { command = "git status" }, output = "clean" }],
            issued: ["refused", "first", "second"]));
        var evidence = channel.Collect();

        Assert.True(evidence.IsTrustworthy, string.Join("; ", evidence.Problems));
        var said = result.RootElement.GetProperty("answered").EnumerateArray().Select(a => a.EnumerateArray().Select(t => t.GetString()!).ToArray()).ToArray();
        Assert.Equal(2, evidence.Citable.Count);

        foreach (var (parts, command, output) in new[] { (said[0], "python check.py", "2.68"), (said[1], "git status", "clean") })
        {
            var observation = Assert.Single(evidence.Citable, c => c.Subject == command);
            Assert.Equal(output, parts[0]);                     // the command's own result is untouched
            Assert.Contains($"`command:{observation.Id}`", parts[1], StringComparison.Ordinal);
            Assert.Equal((output, Candidate), (observation.Content, observation.Candidate));
        }
    }

    private ClaudeEvidenceChannel ProverChannel()
    {
        var options = new ClaudeEvidenceOptions { HookExecutable = Hook()!, EvidenceRoot = Path.Combine(_root, "evidence"), OfferProve = true, Harness = new PiChannelHarness(1, Model, "low") };
        var channel = ClaudeEvidenceChannel.TryCreate(options, Path.Combine(_root, "workspace"), [], sessionId: null, new ChannelOffers(Prove: true) { EvidenceCandidate = Candidate }, out var failure)
            ?? throw new InvalidOperationException(failure);

        channel.MarkTurnStart();

        return channel;
    }

    private static object Turn(ClaudeEvidenceChannel channel, object[] results, string[]? issued)
        => new
        {
            session = channel.SessionId,
            thinking = "low",
            model = new { provider = "llama", id = "Qwen3.8-27B" },
            commands = Array.Empty<string>(),
            results,
            issued,
        };

    private static object Shell(string id, string command, bool isError = false, string tool = "bash")
        => new { tool, id, input = new { command }, isError };

    [NodeFact]
    public async Task The_commands_a_prover_ran_are_observed_in_the_order_it_issued_them_whatever_order_they_ended_in()
    {
        using var channel = ProverChannel();

        using var _ = await RunAsync(channel, Turn(
            channel,
            [Shell("second", "node verify.js", isError: true), Shell("first", "dotnet test"), Shell("first", "dotnet test"), Shell("third", "Get-Date", tool: "powershell")],
            issued: ["first", "second", "third"]));
        var evidence = channel.Collect();

        Assert.True(evidence.IsTrustworthy, string.Join("; ", evidence.Problems));
        Assert.All(evidence.Activities, activity => Assert.Equal(ObservedActivityKind.Command, activity.Kind));
        Assert.Equal(["dotnet test", "node verify.js", "Get-Date"], evidence.Activities.Select(a => a.Command!).ToArray());
        Assert.Equal([true, false, false], evidence.Activities.Select(a => a.Succeeded).ToArray());
    }

    [NodeFact]
    public async Task A_command_whose_turn_never_ended_makes_the_record_untrustworthy_rather_than_being_lost()
    {
        using var channel = ProverChannel();

        using var _ = await RunAsync(channel, Turn(channel, [Shell("only", "dotnet test")], issued: null));
        var evidence = channel.Collect();

        Assert.False(evidence.IsTrustworthy);
        Assert.Contains(evidence.Problems, problem => problem.StartsWith("tool_event_without_batch", StringComparison.Ordinal));
    }

    [NodeFact]
    public async Task A_command_that_was_refused_before_it_ran_is_not_one_the_prover_ran()
    {
        using var channel = ProverChannel();

        // A blocked call gets no tool_result from Pi: only the turn ends.
        using var result = await RunAsync(channel, new
        {
            session = channel.SessionId,
            thinking = "low",
            model = new { provider = "llama", id = "Qwen3.8-27B" },
            commands = new[] { "git commit -m x" },
            results = Array.Empty<object>(),
            issued = new[] { "refused" },
        });

        Assert.True(Assert.Single(result.RootElement.GetProperty("blocked").EnumerateArray()).GetBoolean());
        Assert.Empty(channel.Collect().Activities);
        Assert.Empty(Directory.EnumerateFiles(channel.Directory, "e-*.json"));
    }

    [NodeFact]
    public async Task A_session_that_is_not_a_reviewer_s_or_a_prover_s_records_no_command()
    {
        using var channel = Channel();

        using var _ = await RunAsync(channel, Turn(channel, [Shell("only", "dotnet test")], issued: ["only"]));

        Assert.Empty(Directory.EnumerateFiles(channel.Directory, "e-*.json"));
    }

    [NodeFact]
    public async Task An_unlocked_pi_session_is_asked_about_its_PowerShell_commands_as_about_its_bash_ones()
    {
        using var channel = Channel();

        using var result = await RunAsync(channel, new
        {
            session = channel.SessionId,
            thinking = "low",
            model = new { provider = "llama", id = "Qwen3.8-27B" },
            commands = Array.Empty<string>(),
            results = Array.Empty<object>(),
            calls = new[] { "git commit -m x", "aw accept 1", "git status" }.Select(command => new { tool = "powershell", input = new { command } }).ToArray(),
        });

        Assert.Equal([true, true, false], Refused(result));
    }

    [NodeFact]
    public async Task The_extension_reports_the_session_model_and_thinking_level_pi_actually_started_with_and_the_controller_checks_them()
    {
        using var channel = Channel();

        using var _ = await RunAsync(channel, Scenario(channel));
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(channel.Directory, PiChannelHarness.LaunchReportFile)));

        Assert.Equal(channel.SessionId, report.RootElement.GetProperty("sessionId").GetString());
        Assert.Equal(Model, report.RootElement.GetProperty("model").GetString());
        Assert.Equal("low", report.RootElement.GetProperty("thinking").GetString());
        Assert.True(report.RootElement.GetProperty("guard").GetBoolean());
        Assert.Null(await channel.VerifyStartedAsync(CancellationToken.None));
    }

    [NodeFact]
    public async Task A_how_call_is_recorded_once_against_pis_own_session_stops_the_turn_once_and_never_twice_for_the_same_call()
    {
        using var channel = Channel();

        using var result = await RunAsync(channel, Scenario(channel, results:
        [
            new { tool = HowTool, id = "call-1", input = How("First.") },
            new { tool = HowTool, id = "call-1", input = How("First.") },   // the same call observed again
        ]));

        Assert.Equal("First.", Assert.Single(channel.CollectHowProposals(0, null)).Decisions[0].Decision);
        Assert.Equal(1, result.RootElement.GetProperty("aborts").GetInt32());
        Assert.Single(Directory.EnumerateFiles(channel.Directory, "e-*.json"));
    }

    [NodeFact]
    public async Task Two_distinct_calls_are_two_records_and_a_failed_or_foreign_tool_is_never_recorded()
    {
        using var channel = Channel();

        using var result = await RunAsync(channel, Scenario(channel, results:
        [
            new { tool = HowTool, id = "a", input = How("A.") },
            new { tool = HowTool, id = "b", input = How("B."), isError = true },        // the server refused it: not a signal
            new { tool = "bash", id = "c", input = new { command = "echo mcp__aw__propose_how" } },   // not a workflow tool
            new { tool = "mcp__other__propose_how", id = "d", input = How("D.") },     // another server's tool of the same name
        ]));

        Assert.Equal(["A."], channel.CollectHowProposals(0, null).Select(s => s.Decisions[0].Decision).ToArray());
        Assert.Equal(1, result.RootElement.GetProperty("aborts").GetInt32());
    }

    [NodeFact]
    public async Task A_call_attributed_to_another_pi_session_is_refused_by_the_channel_and_does_not_stop_the_turn()
    {
        using var channel = Channel();

        using var result = await RunAsync(channel, Scenario(channel, results:
        [
            new { tool = HowTool, id = "x", input = How("Foreign."), session = Guid.NewGuid().ToString() },
        ]));

        Assert.Empty(channel.CollectHowProposals(0, null));
        Assert.Equal(0, result.RootElement.GetProperty("aborts").GetInt32());
        Assert.Contains("foreign_session", string.Join('\n', Directory.EnumerateFiles(channel.Directory, "e-*.json").Select(File.ReadAllText)));
    }

    [NodeFact]
    public async Task A_model_supplied_session_or_run_id_in_the_tool_input_does_not_change_who_the_call_is_attributed_to()
    {
        using var channel = Channel();
        var forged = How("Forged.");
        forged["session_id"] = channel.SessionId;
        forged["run_id"] = "another-run";

        using var result = await RunAsync(channel, Scenario(channel, results:
        [
            new { tool = HowTool, id = "x", input = (object)forged, session = Guid.NewGuid().ToString() },
        ]));

        Assert.Empty(channel.CollectHowProposals(0, null));
        Assert.Equal(0, result.RootElement.GetProperty("aborts").GetInt32());
    }

    [NodeFact]
    public async Task A_review_request_is_recorded_without_stopping_the_turn()
    {
        using var channel = Channel();

        using var result = await RunAsync(channel, Scenario(channel, results:
        [
            new { tool = "mcp__aw__request_review", id = "r", input = new { reason = "A public API changed shape." } },
        ]));

        Assert.Equal("A public API changed shape.", Assert.Single(channel.CollectReviewRequests(0, null)).Reason);
        Assert.Equal(0, result.RootElement.GetProperty("aborts").GetInt32());
    }

    [NodeFact]
    public async Task Prohibited_commands_are_refused_by_the_guard_before_they_run_in_every_ordinary_form_and_ordinary_work_is_not()
    {
        var options = new ClaudeEvidenceOptions { HookExecutable = Hook()!, EvidenceRoot = Path.Combine(_root, "evidence"), OfferReview = true, Harness = new PiChannelHarness(1, Model, "low") };
        using var channel = ClaudeEvidenceChannel.TryCreate(options, Path.Combine(_root, "workspace"), [], sessionId: null, new ChannelOffers(Review: true) { AlsoProhibited = ["flutter pub"] }, out var failure)
            ?? throw new InvalidOperationException(failure);
        string[] refused =
        [
            "git commit -m x",
            "cd src && git push",
            "git add -A",
            "FOO=1 git reset --hard",
            "echo ok; git checkout main",
            "dotnet nuget push x.nupkg",
            "curl http://example.invalid",
            "echo hi | wget http://example.invalid",
            "(git stash)",
            "git --no-pager commit",
            "cmd /c git commit -m x",
            "powershell -Command \"git reset --hard\"",
            "pwsh -c 'git checkout main'",
            "bash -c \"git push\"",
            "sh -c 'curl http://example.invalid'",
            "cmd /c dotnet publish",
            "powershell -Command \"Invoke-WebRequest http://example.invalid\"",
            "flutter pub get",
            "bash -c \"flutter pub add x\"",
        ];
        string[] allowed = ["git status", "git diff --stat", "git log --oneline", "dotnet test", "dotnet build -c Release", "ls -la", "echo 'git commit is only text here'", "flutter test"];

        using var result = await RunAsync(channel, Scenario(channel, commands: [.. refused, .. allowed]));
        var blocked = result.RootElement.GetProperty("blocked").EnumerateArray().Select(b => b.GetBoolean()).ToArray();

        Assert.Equal(refused.Select(_ => true), blocked.Take(refused.Length));
        Assert.Equal(allowed.Select(_ => false), blocked.Skip(refused.Length));
        Assert.False(result.RootElement.GetProperty("readBlocked").GetBoolean());   // only the shell tool is looked at
    }

    [NodeFact]
    public async Task Pi_runs_the_supported_git_inspections_and_refuses_prohibited_and_unsupported_git_by_the_same_decision()
    {
        using var channel = Channel();
        string[] refused =
        [
            "git commit -m x",
            "git push",
            "git reset --hard",
            "bash -c \"git push\"",
            "git -c core.pager=touch log",
            "git -C . status",
            "git --no-pager log",
            "GIT_EXTERNAL_DIFF=touch git diff",
            "git diff --some-unsupported-option",
            "git diff > result.txt",
            "git log | more",
            "git status && echo done",
            "git diff $(cat revision.txt)",
            "git diff HEAD@{1}",
            "git grep \"Foo$\"",
        ];
        string[] allowed =
        [
            "git status", "git status --short", "git diff", "git diff --stat", "git log", "git log -n 5", "git show", "git grep Foo", "git grep -n Foo", "git ls-files",
            "git rev-parse HEAD", "git blame a.txt",
        ];

        using var result = await RunAsync(channel, Scenario(channel, commands: [.. refused, .. allowed]));
        var blocked = result.RootElement.GetProperty("blocked").EnumerateArray().Select(b => b.GetBoolean()).ToArray();

        Assert.Equal([], refused.Zip(blocked).Where(c => !c.Second).Select(c => c.First));
        Assert.Equal([], allowed.Zip(blocked.Skip(refused.Length)).Where(c => c.Second).Select(c => c.First));
    }

    [NodeFact]
    public async Task The_workflow_s_own_command_line_is_refused_however_the_program_is_named_and_its_name_elsewhere_is_not()
    {
        using var channel = Channel();
        string[] refused =
        [
            "aw",
            "aw accept 1 --gate 2",
            "aw approve 1 --gate 2",
            "aw bind 1 --role reviewer --profile x",
            "aw answer 1 --question 2 --text yes",
            "aw request-changes 1 --feedback more",
            "aw abort 1",
            "aw project update --workspace . --request-file C:/r.json",
            "aw a-command-added-later",
            "AW accept 1",
            "aw.exe accept 1",
            "Aw.EXE ctl send --request-file C:/r.json",
            "aw.cmd accept 1",
            "./bin/aw accept 1",
            "C:/Users/someone/AppData/Local/Programs/AgenticWorkflow/aw.exe accept 1",
            "\"C:/Program Files/AgenticWorkflow/aw.exe\" accept 1",
            "'C:\\Users\\someone\\aw.exe' accept 1",
            "C:\\tools\\aw.exe accept 1",
            "\"aw\" accept 1",
            "FOO=1 aw accept 1",
            "env FOO=1 aw accept 1",
            "timeout 30 aw accept 1",
            "timeout --preserve-status 5s aw accept 1",
            "nohup aw accept 1 &",
            "cd src && aw accept 1",
            "echo $(aw accept 1)",
            "if true; then aw accept 1; fi",
        ];
        string[] allowed =
        [
            "git grep -n aw",
            "cat docs/aw.md",
            "ls .aw",
            "cat .aw/agenticworkflow.json",
            "awk '{print $1}' src/a.txt",
            "raw --help",
            "grep -n \"aw accept\" README.md",
            "echo 'aw accept is only text here'",
            "dotnet test tests/aw.Tests",
        ];

        using var result = await RunAsync(channel, Scenario(channel, commands: [.. refused, .. allowed]));
        var blocked = result.RootElement.GetProperty("blocked").EnumerateArray().Select(b => b.GetBoolean()).ToArray();

        Assert.Equal([], refused.Zip(blocked).Where(c => !c.Second).Select(c => c.First));
        Assert.Equal([], allowed.Zip(blocked.Skip(refused.Length)).Where(c => c.Second).Select(c => c.First));
    }
}
