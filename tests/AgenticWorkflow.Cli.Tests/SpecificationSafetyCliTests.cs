using System.Diagnostics;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// Through the real CLI composition: a run without a WHAT stage pays nothing for specifications; no decision is recorded on top of an approved WHAT the files no
/// longer say; and controller-owned files changed in an interrupted turn are never taken as the new starting point.
/// </summary>
public sealed class SpecificationSafetyCliTests
{
    private const string BaseSpec = "openspec/specs/feature/spec.md";
    private const string OtherSpec = "openspec/specs/other/spec.md";

    private static string Full(CliHarness harness, string relative) => Path.Combine(harness.Workspace, relative.Replace('/', Path.DirectorySeparatorChar));

    private static CliHarness NewHarness(string acceptance = "none")
    {
        var harness = new CliHarness(CliHarness.ValidConfig(acceptance: acceptance));
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();

        return harness;
    }

    private static void Implement(string workspace) => File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), CliHarness.Symbol + "\n");

    private static Func<int, string, CancellationToken, Task<AgentTurnOutcome>> Does(Action<string> work)
        => (_, workspace, _) =>
        {
            work(workspace);

            return Task.FromResult(AgentTurnOutcome.Done);
        };

    private static async Task<WorkflowTask> LoadAsync(CliHarness harness, TaskId runId)
        => (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Task;

    private static async Task<(int Exit, string Out)> CommandAsync(CliHarness harness, params string[] args)
    {
        harness.ResetOutput();
        var exit = await harness.RunAsync(args);

        return (exit, harness.Out.ToString() + harness.Error);
    }

    // ---- without a WHAT stage --------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_run_without_a_WHAT_stage_records_no_specification_identity_though_the_project_has_specifications()
    {
        using var harness = NewHarness();
        harness.Write(BaseSpec, "### Requirement: Symbol\n");
        harness.Factory.Runtime.Turn = Does(Implement);

        Assert.Equal(0, await harness.RunAsync("run", "task"));

        Assert.Null(Assert.Single((await LoadAsync(harness, harness.PrintedRunId())).ImplementationRevisions).Specification);
    }

    [Theory]
    [InlineData("a file that is not UTF-8")]
    [InlineData("a link")]
    public async Task A_run_without_a_WHAT_stage_is_unaffected_by_what_lies_under_an_unused_specification_tree(string holds)
    {
        using var harness = NewHarness();
        harness.Write(".gitignore", "openspec/\n");
        harness.Git("add", "-A");
        harness.Git("commit", "-q", "-m", "ignore specifications");
        harness.Write(BaseSpec, "### Requirement: Symbol\n");
        var outside = Path.Combine(harness.Home, "elsewhere");
        Directory.CreateDirectory(outside);

        if (holds == "a link")
            Link(Full(harness, "openspec/specs/linked"), outside);
        else
            File.WriteAllBytes(Full(harness, BaseSpec), [0xC3, 0x28]);

        harness.Factory.Runtime.Turn = Does(Implement);

        try
        {
            var exit = await harness.RunAsync("run", "task");

            Assert.True(exit == 0, harness.Out.ToString() + harness.Error);
        }
        finally
        {
            if (Directory.Exists(Full(harness, "openspec/specs/linked")))
                Directory.Delete(Full(harness, "openspec/specs/linked"));
        }
    }

    private static void Link(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var process = Process.Start(new ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, target]) { WorkingDirectory = target, RedirectStandardOutput = true })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    // ---- a decision over an approved WHAT the files no longer say ------------------------------------------------------------

    private sealed record Run(CliHarness Harness, TaskId Id, string Change) : IDisposable
    {
        public string Delta => $"{Change}/specs/feature/spec.md";

        public string Proposal => $"{Change}/proposal.md";

        public Task<WorkflowTask> LoadAsync() => SpecificationSafetyCliTests.LoadAsync(Harness, Id);

        public void Dispose() => Harness.Dispose();
    }

    /// <summary>A run whose WHAT, relative to <see cref="BaseSpec"/>, is proposed. The next turn is the caller's to script.</summary>
    private static async Task<Run> ProposedAsync(string require = "what")
    {
        var harness = NewHarness();
        harness.Write(BaseSpec, "### Requirement: Symbol\n");
        harness.Write(OtherSpec, "### Requirement: Other\n");
        harness.Git("add", "-A");
        harness.Git("commit", "-q", "-m", "current specifications");
        harness.Factory.Signals!.WhatByTurn[1] = ScriptedWhat.Signal() with { BaseSpecs = [BaseSpec] };

        Assert.Equal(20, await harness.RunAsync("run", "task", "--require", require));

        var runId = harness.PrintedRunId();

        return new Run(harness, runId, $"openspec/changes/aw-{runId.Value:N}");
    }

    /// <summary>The WHAT approved and the HOW proposed in the turn after.</summary>
    private static async Task<(Run Run, GateId How)> HowProposedAsync()
    {
        var run = await ProposedAsync("what,how");
        var what = run.Harness.PrintedWhatId();
        run.Harness.Factory.Signals!.HowByTurn[2] = ScriptedHow.Signal("Add it in one place?");

        var (exit, output) = await CommandAsync(run.Harness, "approve", run.Id.ToString(), "--gate", what.ToString());

        Assert.True(exit == 22, output);

        return (run, run.Harness.PrintedWhatId());
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("unreadable")]
    public async Task A_HOW_is_not_approved_over_an_approved_WHAT_the_files_no_longer_say(string files)
    {
        var (run, how) = await HowProposedAsync();
        using var _ = run;
        var path = Full(run.Harness, run.Delta);
        var offered = File.ReadAllBytes(path);
        var before = await run.LoadAsync();
        var prompts = run.Harness.Factory.Runtime.Prompts.Count;

        if (files == "changed")
            File.WriteAllText(path, "## ADDED Requirements\n\nSomething else.\n");
        else
            File.WriteAllBytes(path, [0xC3, 0x28]);

        var (exit, refused) = await CommandAsync(run.Harness, "approve", run.Id.ToString(), "--gate", how.ToString());

        Assert.True(exit == 18, refused);
        Assert.Contains("Nothing was recorded", refused);
        var after = await run.LoadAsync();
        Assert.Equal(before.LastSequence, after.LastSequence);
        Assert.Equal(how, after.PendingGate!.Id);
        Assert.Equal(prompts, run.Harness.Factory.Runtime.Prompts.Count);

        File.WriteAllBytes(path, offered);
        run.Harness.Factory.Runtime.Turn = Does(Implement);

        var (approved, output) = await CommandAsync(run.Harness, "approve", run.Id.ToString(), "--gate", how.ToString());

        Assert.True(approved == 17, output);
    }

    [Fact]
    public async Task A_question_is_not_answered_over_an_approved_WHAT_the_files_no_longer_say()
    {
        using var run = await ProposedAsync();
        run.Harness.Factory.Signals!.ByTurn[2] = new AgentClarificationSignal("Which symbol?", "Two would do.");

        var (asked, question) = await CommandAsync(run.Harness, "approve", run.Id.ToString(), "--gate", run.Harness.PrintedWhatId().ToString());

        Assert.True(asked == 19, question);
        var gate = run.Harness.PrintedQuestionId();
        var before = await run.LoadAsync();
        File.WriteAllText(Full(run.Harness, run.Proposal), "another requirement\n");

        // what the cockpit disables 'Send answer' on says the same as the refusal below
        var (read, status) = await CommandAsync(run.Harness, "status", run.Id.ToString(), "--json");
        Assert.True(read == 0, status);

        using (var document = System.Text.Json.JsonDocument.Parse(status[status.IndexOf('{')..(status.LastIndexOf('}') + 1)]))
            Assert.Equal("drifted", document.RootElement.GetProperty("operational").GetProperty("whatFiles").GetProperty("status").GetString());

        var (exit, refused) = await CommandAsync(run.Harness, "answer", run.Id.ToString(), "--question", gate.ToString(), "--text", "The first.");

        Assert.True(exit == 18, refused);
        Assert.Contains("Nothing was recorded", refused);
        var after = await run.LoadAsync();
        Assert.Equal(before.LastSequence, after.LastSequence);
        Assert.Equal(gate, after.PendingGate!.Id);
    }

    // ---- controller-owned files changed in an interrupted turn -------------------------------------------------------------

    /// <summary>The WHAT approved; the implementing turn then changes <paramref name="path"/> by a route nothing prevented and never ends.</summary>
    private static async Task<(Run Run, string Path)> InterruptedAsync(string what, Func<Run, Task>? beforeTheChange = null)
    {
        var run = await ProposedAsync();
        var path = what switch
        {
            "the approved WHAT" => run.Delta,
            "a base specification" => BaseSpec,
            _ => OtherSpec,
        };
        run.Harness.Factory.Runtime.Turn = async (_, workspace, _) =>
        {
            if (beforeTheChange is not null)
                await beforeTheChange(run);

            Implement(workspace);
            File.WriteAllText(Full(run.Harness, path), "rewritten by the agent\n");

            throw new AgentRuntimeException("the agent process disappeared");
        };

        await CommandAsync(run.Harness, "approve", run.Id.ToString(), "--gate", run.Harness.PrintedWhatId().ToString());

        Assert.Equal(WorkflowState.Blocked, (await run.LoadAsync()).WorkflowState);
        run.Harness.Factory.Runtime.Turn = Does(Implement);

        return (run, path);
    }

    [Theory]
    [InlineData("the approved WHAT")]
    [InlineData("a base specification")]
    [InlineData("a specification outside the base")]
    public async Task Controller_owned_files_changed_in_an_interrupted_turn_block_the_run_before_anyone_works_on(string what)
    {
        var (run, path) = await InterruptedAsync(what);
        using var _ = run;
        var prompts = run.Harness.Factory.Runtime.Prompts.Count;

        var (exit, output) = await CommandAsync(run.Harness, "continue", run.Id.ToString());

        Assert.True(exit == 38, output);
        Assert.Contains(path, output);
        Assert.Equal(prompts, run.Harness.Factory.Runtime.Prompts.Count);
        var task = await run.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Empty(task.Reclassifications);
        Assert.Equal("rewritten by the agent\n", File.ReadAllText(Full(run.Harness, path)));   // nothing is rolled back
        Assert.NotEqual(0, (await CommandAsync(run.Harness, "continue", run.Id.ToString())).Exit);
    }

    [Fact]
    public async Task A_kept_turn_that_cannot_be_trusted_stops_the_continuation_before_anyone_works_on()
    {
        var (run, _) = await InterruptedAsync("the approved WHAT");
        using var __ = run;
        var kept = Assert.Single(Directory.GetFiles(run.Harness.Home, "unjudged-turn.json", SearchOption.AllDirectories));
        File.WriteAllText(kept, "{ not a record");
        var prompts = run.Harness.Factory.Runtime.Prompts.Count;

        var (exit, output) = await CommandAsync(run.Harness, "continue", run.Id.ToString());

        Assert.NotEqual(0, exit);
        Assert.Contains("turn_record_unreadable", output);
        Assert.Equal(prompts, run.Harness.Factory.Runtime.Prompts.Count);
        Assert.Empty((await run.LoadAsync()).ImplementationRevisions);
    }

    /// <summary>The kept turn is rewritten, structurally valid, to say something else than the run does: it must neither choose what is compared nor narrow it.</summary>
    [Theory]
    [InlineData("another change", "the approved WHAT")]
    [InlineData("another root", "a specification outside the base")]
    [InlineData("no approved WHAT", "the approved WHAT")]
    public async Task A_kept_turn_that_does_not_agree_with_the_run_stops_the_continuation_before_anyone_works_on(string says, string changed)
    {
        ImplementationState? elsewhere = null;
        var (run, path) = await InterruptedAsync(changed, async interrupted =>
        {
            var layout = says == "another root"
                ? new SpecificationLayout("specifications", $"aw-{interrupted.Id.Value:N}")
                : new SpecificationLayout("openspec", "aw-another");
            var workspace = (IWorkspaceStateProvider)interrupted.Harness.Services().Workspace;
            elsewhere = await workspace.CaptureWithSpecificationAsync(interrupted.Harness.Workspace, layout);
        });
        using var _ = run;
        var store = new RunUnjudgedTurnStore(new RunStore(run.Harness.Home), run.Harness.Services().Clock);
        var kept = (await store.FindAsync(run.Id))!;
        await store.SaveAsync(run.Id, says == "no approved WHAT" ? new UnjudgedTurn(kept.Before, ApprovedSpecification.Nothing) : new UnjudgedTurn(elsewhere!, ApprovedSpecification.What));
        var file = File.ReadAllBytes(store.PathOf(run.Id));
        var prompts = run.Harness.Factory.Runtime.Prompts.Count;
        var before = await run.LoadAsync();

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (exit, output) = await CommandAsync(run.Harness, "continue", run.Id.ToString());

            Assert.True(exit != 0 && output.Contains("turn_record_untrusted"), $"exit {exit}, {run.Harness.Factory.Runtime.Prompts.Count - prompts} further prompt(s): {output}");
        }

        Assert.Equal(prompts, run.Harness.Factory.Runtime.Prompts.Count);
        Assert.Equal(file, File.ReadAllBytes(store.PathOf(run.Id)));
        var task = await run.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Equal(before.Gates.Length, task.Gates.Length);
        Assert.Equal(before.CurrentSemanticRevisionId, task.CurrentSemanticRevisionId);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Empty(task.Reclassifications);
        Assert.Equal("rewritten by the agent\n", File.ReadAllText(Full(run.Harness, path)));
    }

    [Fact]
    public async Task An_interrupted_turn_that_left_the_controller_owned_files_alone_is_continued()
    {
        using var run = await ProposedAsync();
        run.Harness.Factory.Runtime.Turn = (_, workspace, _) =>
        {
            Implement(workspace);

            throw new AgentRuntimeException("the agent process disappeared");
        };

        await CommandAsync(run.Harness, "approve", run.Id.ToString(), "--gate", run.Harness.PrintedWhatId().ToString());
        run.Harness.Factory.Runtime.Turn = Does(Implement);

        var (exit, output) = await CommandAsync(run.Harness, "continue", run.Id.ToString());

        Assert.True(exit == 17, output);
    }
}
