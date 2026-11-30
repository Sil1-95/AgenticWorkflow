using System.Text.Json;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// <c>aw context</c> through the real CLI composition: a person reads, in a later process, the same task context the run's agent is given, in any state of the run;
/// and a run whose runtime cannot give an agent its task context stops instead of working without it. Only the agent runtime is scripted.
/// </summary>
public sealed class ContextCliTests
{
    private const string TaskText = "Expose the scripted symbol.";
    private const string Question = "Which symbol should the feature expose?";
    private const string Why = "The symbol is not named in the repository.";
    private const string Answer = "Use AW_SCRIPTED_SYMBOL.\nKeep the old file.";

    private static Func<int, string, CancellationToken, Task<AgentTurnOutcome>> Writes()
        => (_, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), CliHarness.Symbol + "\n");
            return Task.FromResult(AgentTurnOutcome.Done);
        };

    /// <summary>A run whose first turn asked the question.</summary>
    private static async Task<(CliHarness Harness, TaskId RunId, GateId QuestionId)> AskedAsync()
    {
        var harness = new CliHarness(CliHarness.ValidConfig(acceptance: "none"));
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();
        harness.Factory.Signals.ByTurn[1] = new AgentClarificationSignal(Question, Why);

        Assert.Equal(19, await harness.RunAsync("run", TaskText));

        var result = (harness, harness.PrintedRunId(), harness.PrintedQuestionId());
        harness.ResetOutput();

        return result;
    }

    private static async Task<string> ReadAsync(CliHarness harness, params string[] args)
    {
        var (exit, output, error) = await harness.RunSeparatelyAsync(args);
        Assert.True(exit == 0, error);

        return output;
    }

    [Fact]
    public async Task The_current_context_and_the_history_are_read_while_a_question_waits_and_after_the_run_completed()
    {
        var (harness, runId, questionId) = await AskedAsync();
        using var _ = harness;

        var waiting = await ReadAsync(harness, "context", runId.ToString());
        Assert.Contains($"Authoritative task context of task {runId}.", waiting);
        Assert.Contains("Workflow state: AwaitingHuman.", waiting);
        Assert.Contains("A person's decision is awaited at a CLARIFY gate", waiting);
        Assert.Contains(TaskText, waiting);
        Assert.DoesNotContain("--history", waiting);

        harness.Factory.Runtime.Turn = Writes();
        Assert.Equal(0, await harness.RunAsync("answer", runId.ToString(), "--question", questionId.ToString(), "--text", Answer));

        var done = await ReadAsync(harness, "context", runId.ToString());
        Assert.Contains("Workflow state: Completed.", done);
        Assert.Contains("Semantic revision 2 (human_clarification).", done);
        Assert.Contains($"aw context {runId} --history", done);
        Assert.DoesNotContain(CliHarness.Symbol, done);   // a change is read in the history

        var history = await ReadAsync(harness, "context", runId.ToString(), "--history");
        Assert.Contains(Question, history);
        Assert.Contains(Why, history);
        Assert.Contains("Use AW_SCRIPTED_SYMBOL.", history);
        Assert.Contains("Keep the old file.", history);

        Assert.Contains("Nothing changed the meaning", await ReadAsync(harness, "context", runId.ToString(), "--history", "--after", "2"));
        Assert.Contains(Question, await ReadAsync(harness, "context", runId.ToString(), "--history", "--after=1"));
    }

    [Fact]
    public async Task The_structured_context_is_what_the_agent_was_given_and_reading_records_nothing()
    {
        var (harness, runId, questionId) = await AskedAsync();
        using var _ = harness;
        harness.Factory.Runtime.Turn = Writes();
        await harness.RunAsync("answer", runId.ToString(), "--question", questionId.ToString(), "--text", Answer);
        var given = harness.Factory.TaskContext!.Published[^1].Context;

        var first = await ReadAsync(harness, "context", runId.ToString(), "--json");
        var second = await ReadAsync(harness, "context", runId.ToString(), "--json");

        var view = TaskReadModelJson.DeserializeContext(first);
        Assert.Equal(first, second);
        Assert.Equal(runId.Value, view.TaskId);
        Assert.Equal(TaskText, view.OriginalTask);
        Assert.Equal(WorkflowState.Completed, view.State);
        Assert.Equal(given.History.Single(), view.History.Single());
        Assert.Equal(Answer, view.History.Single().Text);
        Assert.Equal(given.SemanticRevision.Id, view.SemanticRevision.Id);
    }

    [Fact]
    public async Task A_blocked_run_is_read_like_any_other()
    {
        var (harness, runId, questionId) = await AskedAsync();
        using var _ = harness;
        harness.Factory.TaskContext = null;

        var exit = await harness.RunAsync("answer", runId.ToString(), "--question", questionId.ToString(), "--text", Answer);

        // The task changed and the runtime cannot let the agent read it: nothing is sent, and the work stays where it can be retried.
        Assert.NotEqual(0, exit);
        Assert.Contains("task_context_unavailable", harness.Out.ToString() + harness.Error.ToString());
        Assert.Single(harness.Factory.Runtime.Prompts);

        var current = await ReadAsync(harness, "context", runId.ToString());
        Assert.Contains("Workflow state: Blocked.", current);
        Assert.Contains("Keep the old file.", await ReadAsync(harness, "context", runId.ToString(), "--history"));

        harness.Factory.TaskContext = new ScriptedTaskContext();
        harness.Factory.Runtime.Turn = Writes();
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));
    }

    // ---- the current work, and pages ------------------------------------------------------------------------------------------------------

    private static async Task<(CliHarness Harness, TaskId RunId)> CompletedAsync(string task = TaskText)
    {
        var harness = new CliHarness(CliHarness.ValidConfig(acceptance: "none"));
        harness.Factory.Runtime.Turn = Writes();
        Assert.Equal(0, await harness.RunAsync("run", task));
        var runId = harness.PrintedRunId();
        harness.ResetOutput();

        return (harness, runId);
    }

    /// <summary>Every page of a part, following the cursors the command gives, each read in a process of its own.</summary>
    private static async Task<List<TaskContextPageView>> PagesAsync(CliHarness harness, TaskId runId, params string[] part)
    {
        var pages = new List<TaskContextPageView>();
        string[] from = [];

        do
        {
            var json = await ReadAsync(harness, ["context", runId.ToString(), .. part, "--page", .. from, "--json"]);
            pages.Add(JsonSerializer.Deserialize<TaskContextPageView>(json, JsonSerializerOptions.Web)!);
            from = pages[^1].NextCursor is { } next ? ["--cursor", next] : [];
        }
        while (from.Length > 0);

        return pages;
    }

    [Fact]
    public async Task The_current_work_a_person_reads_is_the_work_record_the_agent_was_given()
    {
        var (harness, runId) = await CompletedAsync();
        using var _ = harness;
        var given = harness.Factory.TaskContext!.Published[^1].Context;

        var text = await ReadAsync(harness, "context", runId.ToString(), "--work");
        var view = TaskReadModelJson.DeserializeContext(await ReadAsync(harness, "context", runId.ToString(), "--json"));

        Assert.Contains($"Current work of task {runId}", text);
        Assert.Contains("The task has ended: nobody holds its work.", text);
        Assert.Contains("symbol_present", text);
        Assert.Contains(view.Work!.Implementation!.Fingerprint, text);
        Assert.Contains(view.Work.Verification!.Id.ToString(), text);
        Assert.DoesNotContain("This session is", text);
        Assert.Null(view.Session);
        Assert.Equivalent(given.Work!.Rules, view.Work.Rules, strict: true);
        Assert.NotNull(given.Session);
        Assert.Equal(AgentSessionPurpose.Primary, given.Session.Role);
    }

    [Fact]
    public async Task Each_part_is_read_a_bounded_page_at_a_time_and_whole_by_its_cursors()
    {
        var task = $"{TaskText}\n{string.Join('\n', Enumerable.Range(1, 900).Select(n => $"Requirement {n:0000} of the scripted task."))}";
        var (harness, runId) = await CompletedAsync(task);
        using var _ = harness;

        var current = await PagesAsync(harness, runId);
        var work = await PagesAsync(harness, runId, "--work");
        var history = await PagesAsync(harness, runId, "--history");

        Assert.True(current.Count > 1, $"{current.Count} page(s)");
        Assert.All(current, p => Assert.True(p.Text.Length <= TaskContextPages.PageCharacters + 500, $"a page of {p.Text.Length} characters"));
        var read = string.Concat(current.Select(p => p.Text));
        Assert.All([1, 450, 900], n => Assert.Equal(read.IndexOf($"Requirement {n:0000} ", StringComparison.Ordinal), read.LastIndexOf($"Requirement {n:0000} ", StringComparison.Ordinal)));
        Assert.Contains("Requirement 0900 ", read);
        Assert.All(current.Concat(work).Concat(history), p => Assert.Equal((runId.Value, 1), (p.TaskId, p.SemanticRevision)));
        Assert.Contains("symbol_present", string.Concat(work.Select(p => p.Text)));
        Assert.Contains("Nothing has changed", Assert.Single(history).Text);

        var printed = await ReadAsync(harness, "context", runId.ToString(), "--page");
        Assert.Equal(current[0].Text, printed.TrimEnd('\r', '\n'));
    }

    [Fact]
    public async Task A_cursor_that_was_not_given_is_refused_in_the_asked_form()
    {
        var (harness, runId) = await CompletedAsync();
        using var _ = harness;

        var json = await harness.RunSeparatelyAsync("context", runId.ToString(), "--work", "--page", "--cursor", "work:1@000000000000", "--json");
        var text = await harness.RunSeparatelyAsync("context", runId.ToString(), "--page", "--cursor", "nowhere");

        Assert.Equal(2, json.Exit);
        Assert.Contains($"\"{TaskReadFailureCodes.InvalidCursor}\"", json.Out);
        Assert.Equal(2, text.Exit);
        Assert.Contains("nowhere", text.Error);
        Assert.Empty(text.Out);
    }

    [Fact]
    public async Task A_run_whose_settings_cannot_be_used_still_shows_what_its_task_means_but_not_its_work()
    {
        var (harness, runId) = await CompletedAsync();
        using var _ = harness;
        File.WriteAllText(Path.Combine(new RunStore(harness.Home).RunDirectory(runId), RunStore.SettingsFileName), "{}");

        Assert.Contains(TaskText, await ReadAsync(harness, "context", runId.ToString()));
        Assert.Contains(TaskText, await ReadAsync(harness, "context", runId.ToString(), "--page"));
        await ReadAsync(harness, "context", runId.ToString(), "--history", "--page", "--json");

        var work = await harness.RunSeparatelyAsync("context", runId.ToString(), "--work", "--page", "--json");

        Assert.NotEqual(0, work.Exit);
        Assert.Contains($"\"{TaskReadFailureCodes.StateUnreadable}\"", work.Out);
    }

    [Fact]
    public async Task What_cannot_be_read_is_said_in_the_asked_form()
    {
        using var harness = new CliHarness(CliHarness.ValidConfig(acceptance: "none"));
        var unknown = Guid.NewGuid().ToString();

        Assert.Equal(3, (await harness.RunSeparatelyAsync("context", unknown)).Exit);
        Assert.Equal(2, (await harness.RunSeparatelyAsync("context", "not-a-run")).Exit);
        Assert.Equal(2, (await harness.RunSeparatelyAsync("context")).Exit);
        Assert.Equal(2, (await harness.RunSeparatelyAsync("context", unknown, "--json", "--history")).Exit);
        Assert.Equal(2, (await harness.RunSeparatelyAsync("context", unknown, "--after", "1")).Exit);
        Assert.Equal(2, (await harness.RunSeparatelyAsync("context", unknown, "--history", "--after", "-1")).Exit);
        Assert.Equal(2, (await harness.RunSeparatelyAsync("context", unknown, "--history", "--work")).Exit);
        Assert.Equal(2, (await harness.RunSeparatelyAsync("context", unknown, "--cursor", "task:1")).Exit);
        Assert.Equal(2, (await harness.RunSeparatelyAsync("context", unknown, "--work", "--json")).Exit);
        Assert.Equal(2, (await harness.RunSeparatelyAsync("context", unknown, "--history", "--page", "--after", "1")).Exit);

        var missing = await harness.RunSeparatelyAsync("context", unknown, "--json");
        Assert.Equal(3, missing.Exit);
        Assert.Contains($"\"{TaskReadFailureCodes.NotFound}\"", missing.Out);

        var malformed = await harness.RunSeparatelyAsync("context", "not-a-run", "--json");
        Assert.Equal(2, malformed.Exit);
        Assert.Contains($"\"{TaskReadFailureCodes.InvalidTaskId}\"", malformed.Out);

        var help = await harness.RunSeparatelyAsync("context", "--help");
        Assert.Equal(0, help.Exit);
        Assert.Contains("--history", help.Out);
    }
}
