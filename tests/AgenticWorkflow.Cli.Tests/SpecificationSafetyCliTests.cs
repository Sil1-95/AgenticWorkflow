using System.Diagnostics;
using System.Text.Json;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Finalization;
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

    [Theory]
    [InlineData("changed", "no longer matches")]
    [InlineData("unreadable", "cannot be checked against")]
    public async Task Status_offers_no_answer_that_is_certain_to_be_refused_and_offers_it_again_once_the_files_are_restored(string files, string why)
    {
        using var run = await ProposedAsync();
        run.Harness.Factory.Signals!.ByTurn[2] = new AgentClarificationSignal("Which symbol?", "Two would do.");
        var (asked, question) = await CommandAsync(run.Harness, "approve", run.Id.ToString(), "--gate", run.Harness.PrintedWhatId().ToString());
        Assert.True(asked == 19, question);
        var answer = $"aw answer {run.Id} --question {run.Harness.PrintedQuestionId()}";
        var path = Full(run.Harness, run.Proposal);
        var approved = File.ReadAllBytes(path);
        Assert.Contains(answer, (await CommandAsync(run.Harness, "status", run.Id.ToString())).Out);

        File.WriteAllBytes(path, files == "changed" ? "another requirement\n"u8.ToArray() : [0xC3, 0x28]);
        var (_, status) = await CommandAsync(run.Harness, "status", run.Id.ToString());

        Assert.DoesNotContain(answer, status);
        Assert.Contains($"aw abort {run.Id}", status);
        Assert.Contains($"'aw answer' is not available: the approved WHAT {why} the project files, so an answer would be refused and nothing recorded.", status);
        Assert.Contains("Restore the approved files and then answer, or abort and start the task again from the specifications as they are now.", status);

        File.WriteAllBytes(path, approved);
        var (_, restored) = await CommandAsync(run.Harness, "status", run.Id.ToString());

        Assert.Contains(answer, restored);
        Assert.DoesNotContain("'aw answer' is not available", restored);
    }

    [Fact]
    public async Task Status_does_not_judge_files_that_only_an_unfinished_finalization_keeps_from_being_read()
    {
        using var run = await ProposedAsync();
        run.Harness.Factory.Signals!.ByTurn[2] = new AgentClarificationSignal("Which symbol?", "Two would do.");
        var (asked, question) = await CommandAsync(run.Harness, "approve", run.Id.ToString(), "--gate", run.Harness.PrintedWhatId().ToString());
        Assert.True(asked == 19, question);
        var gate = run.Harness.PrintedQuestionId();
        // another run's finalization guards the workspace; 'aw answer' would recover it before comparing anything
        run.Harness.Services().PendingFinalizations.Write(new PendingFinalization(run.Harness.Workspace, Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), "finalization-sha256:0", run.Harness.Home, Accepted: false));

        var (_, status) = await CommandAsync(run.Harness, "status", run.Id.ToString());

        Assert.Contains("WHAT files: not checked", status);
        Assert.Contains($"aw answer {run.Id} --question {gate}", status);
        Assert.DoesNotContain("'aw answer' is not available", status);
    }

    // ---- what is legal and what can be done now, in the read model -----------------------------------------------------------

    private static async Task<JsonElement> ReadModelAsync(Run run)
    {
        var (exit, output) = await CommandAsync(run.Harness, "status", run.Id.ToString(), "--json");
        Assert.True(exit == 0, output);

        using var document = JsonDocument.Parse(output[output.IndexOf('{')..(output.LastIndexOf('}') + 1)]);

        return document.RootElement.Clone();
    }

    private static string[] Allowed(JsonElement model) => [.. model.GetProperty("pendingRequest").GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()!)];

    private static JsonElement[] Unavailable(JsonElement model) => [.. model.GetProperty("operational").GetProperty("unavailableActions").EnumerateArray()];

    /// <summary>A question open over an approved WHAT, or over an approved WHAT and HOW.</summary>
    private static async Task<(Run Run, GateId Question)> AskedAsync(string over)
    {
        Run run;
        GateId approve;
        int turn;

        if (over == "HOW")
        {
            (run, approve) = await HowProposedAsync();
            turn = 3;
        }
        else
        {
            run = await ProposedAsync();
            approve = run.Harness.PrintedWhatId();
            turn = 2;
        }

        run.Harness.Factory.Signals!.ByTurn[turn] = new AgentClarificationSignal("Which symbol?", "Two would do.");
        var (exit, output) = await CommandAsync(run.Harness, "approve", run.Id.ToString(), "--gate", approve.ToString());
        Assert.True(exit == 19, output);

        return (run, run.Harness.PrintedQuestionId());
    }

    [Theory]
    [InlineData("WHAT", "changed", "WHAT", "approved_specifications_changed", "no longer matches")]
    [InlineData("HOW", "changed", "HOW", "approved_specifications_changed", "no longer matches")]
    [InlineData("WHAT", "unreadable", "WHAT", "approved_specifications_unavailable", "cannot be checked against")]
    [InlineData("HOW", "unreadable", "WHAT", "approved_specifications_unavailable", "cannot be checked against")]   // nothing can be read then, so the first approval compared is the one named
    public async Task An_answer_over_approved_files_that_do_not_stand_stays_legal_and_is_listed_as_unavailable(string stage, string files, string named, string reason, string why)
    {
        var (run, question) = await AskedAsync(stage);
        using var _ = run;
        var path = Full(run.Harness, stage == "WHAT" ? run.Delta : $"{run.Change}/specs/feature/design.md");
        var approved = File.ReadAllBytes(path);
        var answer = $"aw answer {run.Id} --question {question}";

        var healthy = await ReadModelAsync(run);

        Assert.Equal(["answer", "abort"], Allowed(healthy));
        Assert.Empty(Unavailable(healthy));

        File.WriteAllBytes(path, files == "changed" ? "something else\n"u8.ToArray() : [0xC3, 0x28]);
        var before = await run.LoadAsync();
        var model = await ReadModelAsync(run);

        Assert.Equal(["answer", "abort"], Allowed(model));
        var entry = Assert.Single(Unavailable(model));
        Assert.Equal(("answer", reason), (entry.GetProperty("action").GetString(), entry.GetProperty("reason").GetString()));
        Assert.Equal($"The approved {named} {why} the project files, so an answer would be refused and nothing recorded. {AnswerAvailability.StaleRemedy}", entry.GetProperty("explanation").GetString());

        // the human status and the command itself say the same
        var (_, status) = await CommandAsync(run.Harness, "status", run.Id.ToString());
        Assert.DoesNotContain(answer, status);
        Assert.Contains($"'aw answer' is not available: the approved {named} {why} the project files", status);
        var (exit, refused) = await CommandAsync(run.Harness, "answer", run.Id.ToString(), "--question", question.ToString(), "--text", "The first.");
        Assert.True(exit == 18, refused);
        Assert.Equal(before.LastSequence, (await run.LoadAsync()).LastSequence);

        File.WriteAllBytes(path, approved);

        Assert.Empty(Unavailable(await ReadModelAsync(run)));
    }

    [Fact]
    public async Task An_answer_is_not_listed_as_unavailable_while_only_a_finalization_that_recovers_by_itself_keeps_the_files_from_being_read()
    {
        var (run, question) = await AskedAsync("WHAT");
        using var _ = run;
        var journal = Path.Combine(run.Harness.Home, "never-accepted");
        // prepared for a decision that was never recorded: recovery finds no ACCEPT in the history of the run and forgets it
        run.Harness.Services().PendingFinalizations.Write(new PendingFinalization(run.Harness.Workspace, run.Id.ToString(), Guid.NewGuid().ToString(), "finalization-sha256:0", journal, Accepted: false));

        var model = await ReadModelAsync(run);

        Assert.Equal("unavailable", model.GetProperty("operational").GetProperty("whatFiles").GetProperty("status").GetString());
        Assert.Equal(["answer", "abort"], Allowed(model));
        Assert.Empty(Unavailable(model));

        // and the command bears that out: it finishes the recovery first and then records the answer
        var (_, output) = await CommandAsync(run.Harness, "answer", run.Id.ToString(), "--question", question.ToString(), "--text", "The first.");
        Assert.True((await run.LoadAsync()).DecisionFor(question) is not null, output);
    }

    [Fact]
    public async Task An_answer_is_listed_as_unavailable_while_a_recovery_of_the_project_is_blocked()
    {
        var (run, question) = await AskedAsync("WHAT");
        using var _ = run;
        var journal = Path.Combine(run.Harness.Home, "never-accepted");
        run.Harness.Services().PendingFinalizations.Write(new PendingFinalization(run.Harness.Workspace, Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), "finalization-sha256:0", journal, Accepted: true, BlockedReason: "a file was changed"));

        var model = await ReadModelAsync(run);

        Assert.Equal(["answer", "abort"], Allowed(model));
        var entry = Assert.Single(Unavailable(model));
        Assert.Equal(("answer", "specification_recovery_blocked"), (entry.GetProperty("action").GetString(), entry.GetProperty("reason").GetString()));
        var before = await run.LoadAsync();
        var (_, status) = await CommandAsync(run.Harness, "status", run.Id.ToString());
        Assert.Contains("Actions: none while the project's specification recovery is blocked.", status);
        var (exit, refused) = await CommandAsync(run.Harness, "answer", run.Id.ToString(), "--question", question.ToString(), "--text", "The first.");
        Assert.True(exit != 0, refused);
        Assert.Equal(before.LastSequence, (await run.LoadAsync()).LastSequence);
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
