using System.Text.Json;
using System.Text.RegularExpressions;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>A <c>custom</c> project with no predefined verification check: it runs, nothing is reported as verified, and only the human's ACCEPT completes it.</summary>
public sealed class ZeroCheckCliTests
{
    private static string Config(string acceptance = "human")
        => $$"""
            {
              "version": 2,
              "acceptance": "{{acceptance}}",
              "roles": { "primary": "claude-default" },
              "profiles": { "claude-default": { "harness": "claude-code" } },
              "toolchain": "custom",
              "maxTurns": 2,
              "verification": [],
              "scope": { "writable": ["src/**"], "protected": ["src/locked.txt"] }
            }
            """;

    private static CliHarness Harness(string acceptance = "human")
    {
        var harness = new CliHarness(Config(acceptance));
        harness.Factory.Runtime.Turn = (_, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "New.txt"), "new\n");
            return Task.FromResult(Application.Execution.AgentTurnOutcome.Done);
        };

        return harness;
    }

    [Fact]
    public async Task A_run_ends_awaiting_acceptance_and_says_the_work_is_not_verified()
    {
        using var harness = Harness();

        var exit = await harness.RunAsync("run", "task");

        var output = harness.Out.ToString();
        Assert.Equal(17, exit);
        Assert.Contains("NOT VERIFIED (NO CHECKS) - AWAITING ACCEPT", output);
        Assert.Contains("nothing was run, so the work is not verified", output);
        Assert.DoesNotContain("Verification: PASSED", output);

        var runId = harness.PrintedRunId();
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains("the work is not verified", harness.Out.ToString());
    }

    [Fact]
    public async Task The_humans_accept_completes_the_run_and_the_verification_stays_unavailable()
    {
        using var harness = Harness();
        await harness.RunAsync("run", "task");
        var runId = harness.PrintedRunId();

        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString()));

        var task = (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Task;
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.Equal(VerificationOutcome.Unavailable, task.CurrentVerification!.Outcome);
    }

    [Fact]
    public async Task Nothing_a_person_reads_before_the_accept_says_the_work_passed_or_was_verified()
    {
        using var harness = Harness();

        await harness.RunAsync("run", "task");
        var report = harness.Out.ToString();
        var runId = harness.PrintedRunId();
        harness.ResetOutput();
        await harness.RunAsync("status", runId.ToString());
        var status = harness.Out.ToString();
        harness.ResetOutput();
        await harness.RunAsync("status", runId.ToString(), "--json");
        using var json = JsonDocument.Parse(harness.Out.ToString());

        AssertNeverSaidToHavePassed(report);
        AssertNeverSaidToHavePassed(status);
        Assert.Contains("unavailable: no configured check); awaiting the human decision.", status);
        Assert.Contains("working tree: unchanged since the result was recorded", status);

        var root = json.RootElement;
        Assert.Equal("unavailable", root.GetProperty("verification").GetProperty("outcome").GetString());
        Assert.Contains("unavailable: no configured check", root.GetProperty("stateReason").GetString());
        Assert.All(Strings(root), AssertNeverSaidToHavePassed);
    }

    [Fact]
    public async Task Nothing_a_person_reads_after_the_accept_says_the_work_passed_or_was_verified()
    {
        using var harness = Harness();
        await harness.RunAsync("run", "task");
        var runId = harness.PrintedRunId();

        harness.ResetOutput();
        await harness.RunAsync("accept", runId.ToString());
        var accepted = harness.Out.ToString();
        harness.ResetOutput();
        await harness.RunAsync("status", runId.ToString());
        var status = harness.Out.ToString();
        harness.ResetOutput();
        await harness.RunAsync("status", runId.ToString(), "--json");
        using var json = JsonDocument.Parse(harness.Out.ToString());

        Assert.Contains("Verification: UNAVAILABLE", accepted);
        AssertNeverSaidToHavePassed(accepted);
        AssertNeverSaidToHavePassed(status);
        Assert.Contains("unavailable: no configured check).", status);

        var root = json.RootElement;
        Assert.Equal("completed", root.GetProperty("state").GetString());
        Assert.Equal("unavailable", root.GetProperty("verification").GetProperty("outcome").GetString());
        Assert.All(Strings(root), AssertNeverSaidToHavePassed);
    }

    [Fact]
    public async Task An_unbound_reviewer_is_reported_without_saying_the_unchecked_work_was_verified()
    {
        using var harness = Harness();

        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();
        harness.Factory.Signals.ReviewRequestByTurn[1] = new Application.Execution.AgentReviewRequestSignal("This changes a shared file format.");

        await harness.RunAsync("run", "task");
        var report = harness.Out.ToString();
        var runId = harness.PrintedRunId();
        harness.ResetOutput();
        await harness.RunAsync("status", runId.ToString());

        Assert.Contains("BLOCKED - REVIEWER NOT BOUND", report);
        AssertNeverSaidToHavePassed(report);
        AssertNeverSaidToHavePassed(harness.Out.ToString());
    }

    /// <summary>The only "verified" an unchecked result may carry is the one that is negated, and nothing about it passed.</summary>
    private static void AssertNeverSaidToHavePassed(string text)
    {
        var claims = Regex.Replace(text, @"\b(not|nothing was|never|could not be|cannot be)( marked)? verified\b", string.Empty, RegexOptions.IgnoreCase);

        Assert.DoesNotMatch(new Regex(@"\b(passed|verified)\b", RegexOptions.IgnoreCase), claims);
    }

    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Strings(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        JsonValueKind.String => [element.GetString()!],
        _ => [],
    };

    [Fact]
    public async Task A_run_that_would_complete_without_a_person_is_refused_before_anything_is_created()
    {
        using var harness = Harness();

        var exit = await harness.RunAsync("run", "task", "--acceptance", "none");

        Assert.NotEqual(0, exit);
        Assert.Contains("no verification check", harness.Error.ToString());
        Assert.Equal(0, harness.Factory.Created);
        Assert.DoesNotContain("Run: ", harness.Out.ToString());
    }

    [Fact]
    public void A_configuration_without_checks_and_without_a_human_judge_is_invalid()
    {
        var problems = Assert.Throws<ConfigurationException>(() => ProjectConfigParser.Parse(Config(acceptance: "none"))).Problems;

        Assert.Contains(problems, p => p.Contains("'acceptance' must be 'human'", StringComparison.Ordinal));
    }
}
