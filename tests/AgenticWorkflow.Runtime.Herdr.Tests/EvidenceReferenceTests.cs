using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgenticWorkflow.Application.Evidence;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

namespace AgenticWorkflow.Runtime.Herdr.Tests;

/// <summary>
/// The references a prover cites, offline: the hook mints one for each command that ran in a prover's session and says it to the agent, the file observation tool records the
/// exact content it returns under one, and a command that was refused, a session that is no prover and a file that cannot be captured safely get none. No Claude, no Herdr, no model.
/// </summary>
public sealed class EvidenceReferenceTests : IDisposable
{
    private const string Candidate = "0197d2e1-5c3a-7b8e-9f10-2a3b4c5d6e7f";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "aw-evref-tests-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _workspace;
    private readonly string _hookExe;

    public EvidenceReferenceTests()
    {
        _workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(Path.Combine(_workspace, "data"));
        _hookExe = Path.Combine(_root, "hook.exe");
        File.WriteAllText(_hookExe, string.Empty);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ClaudeEvidenceChannel Channel(bool prover = true, string? candidate = Candidate)
        => ClaudeEvidenceChannel.TryCreate(
               new ClaudeEvidenceOptions { HookExecutable = _hookExe, EvidenceRoot = Path.Combine(_root, "evidence"), OfferProve = prover },
               _workspace,
               [],
               sessionId: null,
               new ChannelOffers(Prove: prover, Guard: true) { EvidenceCandidate = candidate },
               out var failure)
           ?? throw new InvalidOperationException(failure);

    private sealed class NoState : IImplementationStateProvider
    {
        public Task<ImplementationState> CaptureAsync(string workspacePath, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("a prover's commands never capture the workspace");
    }

    private static async Task<string> Hook(ClaudeEvidenceChannel channel, Dictionary<string, object?> payload)
    {
        var output = new StringWriter();
        payload["session_id"] = channel.SessionId;
        payload["prompt_id"] = "p1";
        Assert.Equal(0, await ClaudeHookHandler.RunAsync([channel.Directory], new StringReader(JsonSerializer.Serialize(payload)), new NoState(), stdout: output));

        return output.ToString();
    }

    private static Task<string> Ran(ClaudeEvidenceChannel channel, string id, string command, string stdout, bool failed = false, string? agent = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["hook_event_name"] = failed ? "PostToolUseFailure" : "PostToolUse",
            ["tool_name"] = "Bash",
            ["tool_use_id"] = id,
            ["tool_input"] = new { command },
            ["agent_id"] = agent,
            ["duration_ms"] = 7,
        };

        if (failed)
            payload["error"] = stdout;
        else
            payload["tool_response"] = new { stdout, stderr = "" };

        return Hook(channel, payload);
    }

    private static Task<string> Batch(ClaudeEvidenceChannel channel, params (string Tool, string Id, string Command)[] calls)
        => Hook(channel, new Dictionary<string, object?>
        {
            ["hook_event_name"] = "PostToolBatch",
            ["tool_calls"] = calls.Select(c => new { tool_name = c.Tool, tool_use_id = c.Id, tool_input = new { command = c.Command } }).ToArray(),
        });

    private static string ReferenceIn(string hookOutput)
    {
        using var document = JsonDocument.Parse(hookOutput);
        var said = document.RootElement.GetProperty("hookSpecificOutput").GetProperty("additionalContext").GetString()!;

        return said.Split('`')[1];
    }

    [Fact]
    public async Task An_executed_command_is_told_its_reference_and_a_refused_one_has_none_and_shifts_nothing()
    {
        using var channel = Channel();
        channel.MarkTurnStart();

        // the first call was refused before it started: it is listed in its batch and has no outcome
        await Batch(channel, ("Bash", "toolu_refused", "rm -rf data"));
        var first = await Ran(channel, "toolu_1", "python check.py", "2.675 -> 2.68");
        await Batch(channel, ("Bash", "toolu_1", "python check.py"));
        var second = await Ran(channel, "toolu_2", "git status", "clean", failed: true);
        await Batch(channel, ("Bash", "toolu_2", "git status"));

        var evidence = channel.Collect();

        Assert.True(evidence.IsTrustworthy, string.Join("; ", evidence.Problems));
        Assert.Equal(2, evidence.Citable.Count);
        var check = Assert.Single(evidence.Citable, c => $"command:{c.Id}" == ReferenceIn(first));
        Assert.Equal(("python check.py", "2.675 -> 2.68", Candidate, false), (check.Subject, check.Content, check.Candidate, check.ReportedFailure));
        Assert.Equal(ProofObservation.DigestOf(Encoding.UTF8.GetBytes("2.675 -> 2.68")), check.Digest);
        var status = Assert.Single(evidence.Citable, c => $"command:{c.Id}" == ReferenceIn(second));
        Assert.Equal(("git status", "clean", true), (status.Subject, status.Content, status.ReportedFailure));
        Assert.True(ProofEvidenceId.IsValid(check.Id));
        Assert.NotEqual(check.Id, status.Id);
    }

    [Theory]
    [InlineData(false, null)]          // not a prover
    [InlineData(true, null)]           // a prover given no candidate
    public async Task A_session_that_judges_no_named_candidate_is_given_no_reference(bool prover, string? candidate)
    {
        using var channel = Channel(prover, candidate);
        channel.MarkTurnStart();

        Assert.Equal(string.Empty, await Ran(channel, "toolu_1", "git status", "clean"));
        await Batch(channel, ("Bash", "toolu_1", "git status"));

        Assert.Empty(channel.Collect().Citable);
    }

    [Fact]
    public async Task A_subagents_command_is_not_the_provers_observation()
    {
        using var channel = Channel();

        Assert.Equal(string.Empty, await Ran(channel, "toolu_1", "git status", "clean", agent: "agent-7"));
    }

    [Fact]
    public async Task A_long_output_is_kept_as_an_excerpt_with_the_digest_and_length_of_the_whole()
    {
        using var channel = Channel();
        channel.MarkTurnStart();
        var output = new string('a', 5000) + new string('z', 5000);

        await Ran(channel, "toolu_1", "python noisy.py", output);
        await Batch(channel, ("Bash", "toolu_1", "python noisy.py"));

        var seen = Assert.Single(channel.Collect().Citable);
        Assert.Equal(10000, seen.Length);
        Assert.Equal(ProofObservation.DigestOf(Encoding.UTF8.GetBytes(output)), seen.Digest);
        Assert.True(seen.Content.Length <= ProofObservation.MaxOutputLength);
        Assert.StartsWith("aaaa", seen.Content, StringComparison.Ordinal);
        Assert.EndsWith("zzzz", seen.Content, StringComparison.Ordinal);
        Assert.Contains("characters omitted", seen.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_observed_file_keeps_the_exact_content_it_had_whatever_happens_to_it_later()
    {
        using var channel = Channel();
        channel.MarkTurnStart();
        var path = Path.Combine(_workspace, "data", "rules.json");
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{\"retries\": 3, \"name\": \"é\"}\r\n")];
        await File.WriteAllBytesAsync(path, bytes);

        var (text, isError) = EvidenceCapture.File(channel.Directory, @"data\rules.json");
        await File.WriteAllTextAsync(path, "{\"retries\": 9}");
        // the tool records the observation itself, so the harness's report of the call records nothing
        await Hook(channel, new Dictionary<string, object?> { ["hook_event_name"] = "PostToolUse", ["tool_name"] = ClaudeEvidenceFormat.FileObservationToolFullName, ["tool_use_id"] = "toolu_f", ["tool_input"] = new { path = "data/rules.json" } });
        await Batch(channel, (ClaudeEvidenceFormat.FileObservationToolFullName, "toolu_f", ""));

        var evidence = channel.Collect();

        Assert.False(isError, text);
        Assert.True(evidence.IsTrustworthy, string.Join("; ", evidence.Problems));
        var seen = Assert.Single(evidence.Citable);
        Assert.Equal(ProofEvidenceRefKind.File, seen.Kind);
        Assert.Contains($"`file:{seen.Id}`", text, StringComparison.Ordinal);
        Assert.Equal("data/rules.json", seen.Subject);
        Assert.Equal(bytes, Encoding.UTF8.GetBytes(seen.Content));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), seen.Digest);
        Assert.Equal(bytes.Length, seen.Length);
        Assert.Equal(Candidate, seen.Candidate);
        Assert.Equal(ObservedActivityKind.ReadOnly, Assert.Single(evidence.Activities).Kind);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("data/../../outside.txt")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("/etc/passwd")]
    [InlineData(".git/config")]
    [InlineData("missing.txt")]
    [InlineData("data")]
    [InlineData("big.txt")]
    [InlineData("binary.bin")]
    [InlineData("latin1.txt")]
    public async Task A_file_that_cannot_be_captured_safely_is_refused_and_nothing_is_recorded(string path)
    {
        using var channel = Channel();
        channel.MarkTurnStart();
        Directory.CreateDirectory(Path.Combine(_workspace, ".git"));
        await File.WriteAllTextAsync(Path.Combine(_workspace, ".git", "config"), "[core]");
        await File.WriteAllTextAsync(Path.Combine(_root, "outside.txt"), "outside");
        await File.WriteAllTextAsync(Path.Combine(_workspace, "big.txt"), new string('b', ProofObservation.MaxFileBytes + 1));
        await File.WriteAllBytesAsync(Path.Combine(_workspace, "binary.bin"), [1, 0, 2]);
        await File.WriteAllBytesAsync(Path.Combine(_workspace, "latin1.txt"), [0x63, 0xE9]);

        var (text, isError) = EvidenceCapture.File(channel.Directory, path);

        Assert.True(isError);
        Assert.StartsWith("Nothing was observed or recorded", text, StringComparison.Ordinal);
        Assert.DoesNotContain("file:ev-", text, StringComparison.Ordinal);
        Assert.Empty(channel.Collect().Citable);
    }

    [Fact]
    public async Task A_session_that_is_no_prover_cannot_observe_a_file()
    {
        using var channel = Channel(prover: false);
        await File.WriteAllTextAsync(Path.Combine(_workspace, "a.txt"), "a");

        Assert.True(EvidenceCapture.File(channel.Directory, "a.txt").IsError);
    }

    [Fact]
    public async Task The_server_serves_the_file_observation_to_a_prover_only_and_as_often_as_asked()
    {
        using var channel = Channel();
        await File.WriteAllTextAsync(Path.Combine(_workspace, "a.txt"), "alpha");
        await using var server = new ServerPipe(channel.Directory);
        channel.MarkTurnStart();
        channel.MarkSubmissionTurn(DateTime.UtcNow.Ticks);
        var call = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 4, method = "tools/call", @params = new { name = AgentFileObservation.ToolName, arguments = new { path = "a.txt" } } });

        using var first = await server.CallAsync(call);
        using var second = await server.CallAsync(call);

        Assert.False(first.RootElement.GetProperty("result").GetProperty("isError").GetBoolean(), first.RootElement.ToString());
        Assert.Equal(2, channel.Collect().Citable.Select(c => c.Id).Distinct().Count());
    }
}
