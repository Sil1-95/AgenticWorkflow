using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// The file-backed WHAT through the real CLI composition: the project holds the specification under the run's own change, the run holds an exact copy of what was
/// offered, <c>aw spec show</c> reads both, and an approval is refused, before anything is recorded, once either no longer says what the gate named. A run with no
/// WHAT stage leaves no trace of any of it.
/// </summary>
public sealed class WhatArtifactCliTests
{
    private const string Choice = "Expose AW_SCRIPTED_SYMBOL from src/Feature.txt?";

    /// <summary>A specification written with a byte order mark and Windows line endings, which a copy must keep.</summary>
    private static readonly byte[] DeltaBytes =
        [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("## ADDED Requirements\r\n\r\n### Requirement: Symbol\r\n\r\nThe symbol SHALL be present under src/.\r\n")];

    private sealed record Proposed(CliHarness Harness, TaskId RunId, GateId Gate, string Change) : IDisposable
    {
        public string Delta => $"{Change}/specs/feature/spec.md";

        public string Proposal => $"{Change}/proposal.md";

        public string Full(string relative) => Path.Combine(Harness.Workspace, relative.Replace('/', Path.DirectorySeparatorChar));

        public RunStore Store => new(Harness.Home);

        public string Snapshots => Path.Combine(Store.RunDirectory(RunId), RunSpecificationSnapshotStore.DirectoryName);

        public string SnapshotOf(byte[] content) => Path.Combine(Snapshots, Convert.ToHexStringLower(SHA256.HashData(content)));

        public async Task<(int Exit, string Out)> RunAsync(params string[] args)
        {
            Harness.ResetOutput();
            var exit = await Harness.RunAsync(args);

            return (exit, Harness.Out.ToString() + Harness.Error);
        }

        public Task<(int Exit, string Out)> ShowAsync(params string[] options)
            => RunAsync(["spec", "show", RunId.ToString(), .. options]);

        public Task<(int Exit, string Out)> ApproveAsync() => RunAsync("approve", RunId.ToString(), "--gate", Gate.ToString());

        public async Task<WorkflowTask> LoadAsync() => (await (await Store.OpenExistingAsync(RunId, CancellationToken.None)).LoadAsync(RunId)).Task;

        public void Dispose() => Harness.Dispose();
    }

    private static CliHarness NewHarness()
    {
        var harness = new CliHarness(CliHarness.ValidConfig(acceptance: "none"));
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();

        return harness;
    }

    private static Func<int, string, CancellationToken, Task<AgentTurnOutcome>> Implements()
        => (_, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), CliHarness.Symbol + "\n");

            return Task.FromResult(AgentTurnOutcome.Done);
        };

    private static async Task<Proposed> ProposedAsync()
    {
        var harness = NewHarness();
        harness.Factory.Signals!.WhatByTurn[1] = ScriptedWhat.Signal(Choice);
        harness.Factory.Runtime.Turn = (_, workspace, _) =>
        {
            var delta = Path.Combine(workspace, ScriptedWhat.ChangeIn(harness.Factory.Runtime.Prompts), "specs", "feature", "spec.md");
            Directory.CreateDirectory(Path.GetDirectoryName(delta)!);
            File.WriteAllBytes(delta, DeltaBytes);

            return Task.FromResult(AgentTurnOutcome.Done);
        };

        Assert.Equal(20, await harness.RunAsync("run", "task", "--require", "what"));

        var runId = harness.PrintedRunId();
        var proposed = new Proposed(harness, runId, harness.PrintedWhatId(), $"openspec/changes/aw-{runId.Value:N}");
        harness.ResetOutput();
        harness.Factory.Runtime.Turn = Implements();

        return proposed;
    }

    [Fact]
    public async Task The_project_holds_the_specification_under_the_runs_own_change_and_the_run_keeps_its_exact_bytes()
    {
        using var run = await ProposedAsync();

        var (metadata, problem) = run.Store.ReadMetadata(run.RunId);
        Assert.True(metadata is not null, problem);

        var settings = run.Store.ReadSettings(run.RunId, metadata!);

        Assert.Equal("openspec", settings.Specification!.Root);
        Assert.Equal($"aw-{run.RunId.Value:N}", settings.Specification.ActiveChange);
        Assert.Equal(DeltaBytes, File.ReadAllBytes(run.SnapshotOf(DeltaBytes)));
        Assert.Equal(File.ReadAllBytes(run.Full(run.Proposal)), File.ReadAllBytes(run.SnapshotOf(File.ReadAllBytes(run.Full(run.Proposal)))));
        Assert.Equal(2, Directory.GetFiles(run.Snapshots).Length);
        Assert.False(run.Snapshots.StartsWith(run.Harness.Workspace, StringComparison.OrdinalIgnoreCase));

        var gate = (await run.LoadAsync()).PendingGate!;
        Assert.Equal([run.Proposal, run.Delta], gate.What!.Artifacts.Artifacts.Select(a => a.Path));
    }

    [Fact]
    public async Task Spec_show_describes_the_gate_and_prints_exactly_what_was_offered()
    {
        using var run = await ProposedAsync();

        var (exit, summary) = await run.ShowAsync();

        Assert.Equal(0, exit);
        Assert.Contains($"Gate: {run.Gate}: awaiting your decision", summary);
        Assert.Contains((await run.LoadAsync()).PendingGate!.What!.Artifacts.Identity.Value, summary);
        Assert.Contains("Project files: match this WHAT", summary);
        Assert.Contains(Choice, summary);
        Assert.Contains(run.Delta, summary);
        Assert.DoesNotContain("The symbol SHALL be present", summary);
        Assert.DoesNotContain(run.Snapshots, summary);

        var (all, content) = await run.ShowAsync("--all");

        Assert.Equal(0, all);
        Assert.Contains($"===== {run.Proposal} =====", content);
        Assert.Contains($"===== {run.Delta} =====", content);
        Assert.Contains("The symbol SHALL be present under src/.", content);

        var (one, proposal) = await run.ShowAsync("--artifact", run.Proposal);

        Assert.Equal(0, one);
        Assert.Equal(File.ReadAllText(run.Full(run.Proposal)), proposal);
        Assert.Empty((await run.LoadAsync()).GateDecisions);
    }

    [Fact]
    public async Task Files_edited_after_the_offer_are_reported_cannot_be_approved_and_leave_the_offer_readable()
    {
        using var run = await ProposedAsync();
        File.WriteAllText(run.Full(run.Delta), "## ADDED Requirements\n\nSomething else entirely.\n");

        Assert.Contains($"Project files: DIFFER from this WHAT: {run.Delta} (changed)", (await run.ShowAsync()).Out);
        Assert.Contains("The symbol SHALL be present", (await run.ShowAsync("--artifact", run.Delta)).Out);
        Assert.Contains("Something else entirely.", (await run.ShowAsync("--artifact", run.Delta, "--working")).Out);
        Assert.Contains("WHAT files: CHANGED since they were offered", (await run.RunAsync("status", run.RunId.ToString())).Out);

        var (exit, refused) = await run.ApproveAsync();

        Assert.Equal(18, exit);
        Assert.Contains("specification files changed", refused);
        var task = await run.LoadAsync();
        Assert.Empty(task.GateDecisions);
        Assert.Equal(run.Gate, task.PendingGate!.Id);
        Assert.Empty(run.Harness.Factory.Conversations!.Resumes);

        File.WriteAllBytes(run.Full(run.Delta), DeltaBytes);

        Assert.Equal(0, (await run.ApproveAsync()).Exit);

        var done = await run.LoadAsync();
        Assert.Equal(WorkflowState.Completed, done.WorkflowState);
        Assert.Contains($"Gate: {run.Gate}: approved", (await run.ShowAsync()).Out);
        Assert.DoesNotContain("WHAT files:", (await run.RunAsync("status", run.RunId.ToString())).Out);   // a task that is over is compared with nothing
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_missing_or_altered_copy_shows_nothing_in_its_place_and_refuses_the_approval(bool altered)
    {
        using var run = await ProposedAsync();

        if (altered)
            File.WriteAllText(run.SnapshotOf(DeltaBytes), "altered\n");
        else
            File.Delete(run.SnapshotOf(DeltaBytes));

        var (exit, shown) = await run.ShowAsync("--all");

        Assert.Equal(4, exit);
        Assert.Contains("PRESERVED COPY UNAVAILABLE", shown);
        Assert.DoesNotContain("=====", shown);
        Assert.DoesNotContain("altered", shown.Replace("no longer holds", string.Empty, StringComparison.Ordinal));

        var (approval, refused) = await run.ApproveAsync();

        Assert.Equal(18, approval);
        Assert.Contains("preserved specification copy unavailable", refused);
        Assert.Empty((await run.LoadAsync()).GateDecisions);
    }

    [Fact]
    public async Task An_approval_whose_workspace_baseline_cannot_be_used_is_refused_before_it_is_recorded()
    {
        using var run = await ProposedAsync();
        var baseline = Path.Combine(run.Store.RunDirectory(run.RunId), ContinuationBaselineStore.FileName);
        File.WriteAllText(baseline, "{}");

        var (exit, refused) = await run.ApproveAsync();

        Assert.NotEqual(0, exit);
        Assert.Contains("Nothing was recorded", refused);
        var task = await run.LoadAsync();
        Assert.Empty(task.GateDecisions);
        Assert.Equal(run.Gate, task.PendingGate!.Id);
    }

    [Fact]
    public async Task Spec_show_refuses_a_file_the_WHAT_does_not_hold()
    {
        using var run = await ProposedAsync();

        var (exit, output) = await run.ShowAsync("--artifact", "src/Feature.txt");

        Assert.Equal(2, exit);
        Assert.Contains(run.Delta, output);
    }

    [Fact]
    public async Task A_run_without_a_WHAT_stage_creates_no_specification_files_no_gate_and_no_copies()
    {
        using var harness = NewHarness();
        harness.Factory.Runtime.Turn = Implements();

        Assert.Equal(0, await harness.RunAsync("run", "task"));

        var runId = harness.PrintedRunId();
        var store = new RunStore(harness.Home);
        Assert.False(Directory.Exists(Path.Combine(harness.Workspace, "openspec")));
        Assert.False(Directory.Exists(Path.Combine(store.RunDirectory(runId), RunSpecificationSnapshotStore.DirectoryName)));
        Assert.Single(harness.Factory.Runtime.Prompts);
        Assert.Empty((await (await store.OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Task.Gates);

        harness.ResetOutput();
        Assert.Equal(2, await harness.RunAsync("spec", "show", runId.ToString()));
        Assert.Contains("has proposed no WHAT", harness.Out + harness.Error.ToString());
    }
}
