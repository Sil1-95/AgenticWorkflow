using System.Text.Json;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// An approval the backend would refuse because the files the open WHAT or HOW offered no longer say what it offered is reported as unavailable: the read model
/// keeps <c>approve</c> in <c>allowedActions</c> (workflow legality) and names it in <c>operational.unavailableActions</c>, and <c>aw status</c> does not offer it.
/// The refusal itself is the backend's: every case here asks both, and they must agree, in both directions.
/// </summary>
public sealed class ApprovalAvailabilityCliTests
{
    private const string WhatChoice = "Expose AW_SCRIPTED_SYMBOL from src/Feature.txt?";

    private sealed record Open(CliHarness Harness, TaskId RunId, GateId Gate) : IDisposable
    {
        public string Id => RunId.ToString();

        public async Task<(string Text, JsonDocument Json)> StatusAsync()
        {
            Harness.ResetOutput();
            Assert.Equal(0, await Harness.RunAsync("status", Id));
            var text = Harness.Out.ToString();
            Harness.ResetOutput();
            Assert.Equal(0, await Harness.RunAsync("status", Id, "--json"));
            var json = JsonDocument.Parse(Harness.Out.ToString());
            Harness.ResetOutput();

            return (text, json);
        }

        public async Task<int> ApproveAsync(GateId? gate = null)
        {
            Harness.ResetOutput();

            return await Harness.RunAsync("approve", Id, "--gate", (gate ?? Gate).ToString());
        }

        public string Path(string relative) => System.IO.Path.Combine(Harness.Workspace, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));

        public async Task<string> FirstFileAsync(GateType type)
        {
            var (_, json) = await StatusAsync();
            using var _ = json;
            var gate = json.RootElement.GetProperty("gates").EnumerateArray().Last(g => g.GetProperty("type").GetString() == (type == GateType.What ? "what" : "how"));

            return gate.GetProperty(type == GateType.What ? "what" : "how").GetProperty("artifacts").EnumerateArray().First().GetProperty("path").GetString()!;
        }

        public void Dispose() => Harness.Dispose();
    }

    private static CliHarness NewHarness()
    {
        var harness = new CliHarness(CliHarness.ValidConfig(acceptance: "none"));
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

        return harness;
    }

    /// <summary>A run whose WHAT is open (exit 20).</summary>
    private static async Task<Open> WhatOpenAsync()
    {
        var harness = NewHarness();
        harness.Factory.Signals!.WhatByTurn[1] = ScriptedWhat.Signal(WhatChoice);
        Assert.Equal(20, await harness.RunAsync("run", "task", "--require", "what"));
        var open = new Open(harness, harness.PrintedRunId(), harness.PrintedWhatId());
        harness.ResetOutput();

        return open;
    }

    /// <summary>A run whose HOW is open (exit 22), with no WHAT, or with the WHAT approved first.</summary>
    private static async Task<Open> HowOpenAsync(bool withWhat)
    {
        var harness = NewHarness();

        if (!withWhat)
        {
            harness.Factory.Signals!.HowByTurn[1] = ScriptedHow.Signal("Write the symbol through a single helper?");
            Assert.Equal(22, await harness.RunAsync("run", "task", "--require", "how"));

            var only = new Open(harness, harness.PrintedRunId(), harness.PrintedWhatId());
            harness.ResetOutput();

            return only;
        }

        harness.Factory.Signals!.WhatByTurn[1] = ScriptedWhat.Signal();
        Assert.Equal(20, await harness.RunAsync("run", "task", "--require", "what,how"));
        var runId = harness.PrintedRunId();
        var whatId = harness.PrintedWhatId();
        harness.ResetOutput();
        harness.Factory.Signals.HowByTurn[2] = ScriptedHow.Signal("Write the symbol through a single helper?");
        Assert.Equal(22, await harness.RunAsync("approve", runId.ToString(), "--gate", whatId.ToString()));
        var both = new Open(harness, runId, harness.PrintedWhatId());
        harness.ResetOutput();

        return both;
    }

    private static string[] Allowed(JsonDocument json) => [.. json.RootElement.GetProperty("pendingRequest").GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()!)];

    private static JsonElement[] Unavailable(JsonDocument json) => [.. json.RootElement.GetProperty("operational").GetProperty("unavailableActions").EnumerateArray()];

    [Fact]
    public async Task A_current_offered_WHAT_can_be_approved_and_nothing_is_unavailable()
    {
        using var run = await WhatOpenAsync();
        var (text, json) = await run.StatusAsync();
        using var _ = json;

        Assert.Contains("approve", Allowed(json));
        Assert.Empty(Unavailable(json));
        Assert.Contains($"aw approve {run.Id} --gate {run.Gate}", text);
        Assert.DoesNotContain("is not available now", text);
    }

    [Fact]
    public async Task A_drifted_WHAT_keeps_approve_legal_but_reports_it_unavailable_and_status_stops_offering_it()
    {
        using var run = await WhatOpenAsync();
        var file = await run.FirstFileAsync(GateType.What);
        var original = await File.ReadAllBytesAsync(run.Path(file));
        File.AppendAllText(run.Path(file), "\nChanged after the offer.\n");

        var (text, json) = await run.StatusAsync();
        using var _ = json;

        Assert.Contains("approve", Allowed(json));                       // workflow legality is untouched
        var blocked = Assert.Single(Unavailable(json));
        Assert.Equal("approve", blocked.GetProperty("action").GetString());
        Assert.Equal("offered_specifications_changed", blocked.GetProperty("reason").GetString());
        Assert.Contains("no longer say what WHAT proposal", blocked.GetProperty("explanation").GetString());

        Assert.DoesNotContain($"aw approve {run.Id}", text);
        Assert.Contains("'aw approve' is not available now:", text);
        Assert.Contains($"aw request-changes {run.Id} --gate {run.Gate}", text);
        Assert.Contains($"aw abort {run.Id}", text);

        // the backend agrees: refused, nothing recorded
        Assert.Equal(18, await run.ApproveAsync());

        // restoring the exact files clears the blocker, and the approval then goes through
        await File.WriteAllBytesAsync(run.Path(file), original);
        var (restoredText, restored) = await run.StatusAsync();
        using var __ = restored;

        Assert.Empty(Unavailable(restored));
        Assert.Contains($"aw approve {run.Id} --gate {run.Gate}", restoredText);
        run.Harness.Factory.Runtime.Turn = (_, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), CliHarness.Symbol + "\n");

            return Task.FromResult(AgentTurnOutcome.Done);
        };
        Assert.Equal(17, await run.ApproveAsync());
    }

    [Fact]
    public async Task A_missing_preserved_copy_is_reported_unavailable_because_the_approval_refuses_it()
    {
        using var run = await WhatOpenAsync();
        var snapshots = Path.Combine(new RunStore(run.Harness.Home).RunDirectory(run.RunId), RunSpecificationSnapshotStore.DirectoryName);
        File.Delete(Directory.EnumerateFiles(snapshots).First());

        var (text, json) = await run.StatusAsync();
        using var _ = json;

        var blocked = Assert.Single(Unavailable(json));
        Assert.Equal("approve", blocked.GetProperty("action").GetString());
        Assert.Equal("offered_specification_copy_unavailable", blocked.GetProperty("reason").GetString());
        Assert.Contains("approve", Allowed(json));
        Assert.DoesNotContain($"aw approve {run.Id}", text);
        Assert.Equal(18, await run.ApproveAsync());
    }

    [Fact]
    public async Task A_drifted_HOW_is_the_same_rule_and_restoring_it_clears_the_blocker()
    {
        using var run = await HowOpenAsync(withWhat: false);
        var file = await run.FirstFileAsync(GateType.How);
        var original = await File.ReadAllBytesAsync(run.Path(file));

        var (_, before) = await run.StatusAsync();
        using var b = before;
        Assert.Empty(Unavailable(before));

        File.AppendAllText(run.Path(file), "\nA second thought.\n");
        var (text, json) = await run.StatusAsync();
        using var _ = json;

        Assert.Contains("approve", Allowed(json));
        var blocked = Assert.Single(Unavailable(json));
        Assert.Equal("approve", blocked.GetProperty("action").GetString());
        Assert.Equal("offered_specifications_changed", blocked.GetProperty("reason").GetString());
        Assert.DoesNotContain($"aw approve {run.Id}", text);
        Assert.Contains("'aw approve' is not available now:", text);
        Assert.Equal(18, await run.ApproveAsync());

        await File.WriteAllBytesAsync(run.Path(file), original);
        var (restoredText, restored) = await run.StatusAsync();
        using var __ = restored;
        Assert.Empty(Unavailable(restored));
        Assert.Contains($"aw approve {run.Id} --gate {run.Gate}", restoredText);
    }

    [Fact]
    public async Task A_HOW_whose_approved_WHAT_changed_is_unavailable_for_that_reason_not_as_an_offered_file()
    {
        using var run = await HowOpenAsync(withWhat: true);
        var what = await run.FirstFileAsync(GateType.What);
        File.AppendAllText(run.Path(what), "\nThe WHAT moved.\n");

        var (text, json) = await run.StatusAsync();
        using var _ = json;

        var blocked = Assert.Single(Unavailable(json));
        Assert.Equal("approve", blocked.GetProperty("action").GetString());
        Assert.Equal("approved_specifications_changed", blocked.GetProperty("reason").GetString());
        Assert.DoesNotContain($"aw approve {run.Id}", text);
        Assert.Equal(18, await run.ApproveAsync());
    }
}
