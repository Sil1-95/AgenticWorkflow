using System.Text.Json;
using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Execution.Local;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// What a recovery that needs a person lets happen and what it is called: nothing that rests on the specifications is recorded, no action that must fail is advertised, an
/// accepted run is never said to be progressing, and an older process result never says it still awaits the ACCEPT.
/// </summary>
public sealed partial class FinalizationCliTests
{
    private const string BlockedList = "(accepted, not completed; specification recovery blocked)";

    /// <summary>A task waiting for an answer beside one at its ACCEPT gate, whose acceptance then dies after the design was promoted.</summary>
    private static async Task<(TaskId Accepted, TaskId Waiting, GateId Question)> QuestionBesideInterruptedAcceptanceAsync(CliHarness harness)
    {
        var (accepted, gate) = await SeveralAtAcceptAsync(harness);

        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();
        harness.Factory.Signals.ByTurn[1] = new AgentClarificationSignal("Verify earlier bytes?", "The repository does not say.");
        harness.Factory.Runtime.Prompts.Clear();
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);
        harness.ResetOutput();
        Assert.Equal(19, await harness.RunAsync("run", "a task with a question"));
        var waiting = harness.PrintedRunId();
        var question = harness.PrintedQuestionId();

        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, accepted, gate);

        return (accepted, waiting, question);
    }

    private static void EditSomeoneElses(CliHarness harness) => harness.Write(OtherSpecPath, "# someone else's version\n");

    private static void DamageRecord(CliHarness harness) => File.WriteAllText(RecordOf(harness), "{ damaged");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task While_recovery_is_blocked_another_task_can_be_neither_answered_continued_nor_aborted_and_nothing_is_recorded(bool damagedRecord)
    {
        using var harness = SeededHarness();
        var (accepted, waiting, question) = await QuestionBesideInterruptedAcceptanceAsync(harness);
        Action<CliHarness> block = damagedRecord ? DamageRecord : EditSomeoneElses;
        block(harness);
        var before = await LoadAsync(harness, waiting);
        var files = Snapshot(harness);
        var starts = harness.Factory.Runtime.StartRequests.Count;

        foreach (var command in new[]
        {
            new[] { "answer", waiting.ToString(), "--question", question.ToString(), "--text", "Yes." },
            ["continue", waiting.ToString()],
            ["abort", waiting.ToString()],
        })
        {
            harness.ResetOutput();
            Assert.NotEqual(0, await harness.RunAsync(command));
        }

        var after = await LoadAsync(harness, waiting);
        Assert.Equal(before.LastSequence, after.LastSequence);
        Assert.Equal(question, after.PendingGate!.Id);
        Assert.Equal(starts, harness.Factory.Runtime.StartRequests.Count);
        Assert.Equal(files, Snapshot(harness));

        var status = await StatusAsync(harness, waiting);
        Assert.Contains("Current specification files are not authoritative yet.", status);
        Assert.Contains("the decisions, 'aw continue' and 'aw abort' of this run are refused and record nothing", status);
        Assert.NotNull((await LoadAsync(harness, accepted)).AcceptedPendingCompletion);
    }

    [Fact]
    public async Task While_recovery_is_blocked_the_controller_refuses_an_answer_and_records_nothing()
    {
        using var harness = SeededHarness();
        var (_, waiting, question) = await QuestionBesideInterruptedAcceptanceAsync(harness);
        EditSomeoneElses(harness);
        var before = await LoadAsync(harness, waiting);
        var starts = harness.Factory.Runtime.StartRequests.Count;
        await using var controller = await SupervisedController.StartAsync(harness);

        var reply = await controller.SendAsync(new AnswerClarificationRequest
        {
            TaskId = waiting.ToString(),
            GateId = question.ToString(),
            SemanticRevisionId = before.CurrentSemanticRevisionId.ToString(),
            Answer = "Yes.",
        });

        Assert.False(reply.Ok);
        Assert.Contains("Automatic recovery stopped", reply.Error!.Message);
        Assert.Equal(before.LastSequence, (await LoadAsync(harness, waiting)).LastSequence);
        Assert.Equal(starts, harness.Factory.Runtime.StartRequests.Count);
    }

    [Fact]
    public async Task The_status_of_a_conflicted_accepted_run_asks_for_the_repair_first_and_does_not_offer_a_continue_that_must_fail()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, _) = await InterruptedAfterOnePromotionAsync(harness);
        var original = Read(harness, OtherSpecPath);

        // Until something tries and stops, it is an interruption like any other: continuing is how it is finished.
        Assert.Contains($"Action: 'aw continue {runId}' completes the accepted finalization", await StatusAsync(harness, runId));

        EditSomeoneElses(harness);
        harness.ResetOutput();
        Assert.NotEqual(0, await harness.RunAsync("continue", runId.ToString()));

        var status = await StatusAsync(harness, runId);
        Assert.Contains($"Action: repair first. Recovery is blocked at '{OtherSpecPath}'", status);
        Assert.Contains($"Only then can 'aw continue {runId}' complete the accepted finalization", status);
        Assert.DoesNotContain($"Action: 'aw continue {runId}' completes", status);
        Assert.Contains("your ACCEPT is recorded; specification recovery is blocked and needs you", status);
        Assert.DoesNotContain("completes the run once the accepted result is finalized", status);

        harness.Write(OtherSpecPath, original);
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));
        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task A_damaged_record_is_the_projects_conflict_and_the_accepted_run_is_nowhere_said_to_be_finalizing()
    {
        using var harness = SeededHarness();
        var (runId, _) = await InterruptedAfterOnePromotionAsync(harness);
        DamageRecord(harness);

        var status = await StatusAsync(harness, runId);
        Assert.Contains("ACCEPT: approved. Your ACCEPT is recorded and stands.", status);
        Assert.Contains("Accepted, not completed; specification recovery is blocked.", status);
        Assert.Contains("Action: repair first. Recovery is blocked:", status);
        Assert.Contains("Owner: unknown", status);
        AssertNoWorkaroundOffered(status);
        Assert.DoesNotContain($"Action: 'aw continue {runId}' completes", status);
        Assert.DoesNotContain("completes the run once the accepted result is finalized", status);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("runs"));
        Assert.Contains(BlockedList, harness.Out.ToString());
        Assert.DoesNotContain("finalizing", harness.Out.ToString());

        Assert.Null((await SummaryAsync(harness, runId)).RecoveryConflict);
        Assert.Equal("unknown", (await ListAsync(harness)).UnlistedRecovery!.Owner);

        harness.ResetOutput();
        Assert.NotEqual(0, await harness.RunAsync("continue", runId.ToString()));
        AssertNoWorkaroundOffered(harness.Error.ToString());
    }

    /// <summary>Whatever is said of damaged or lost recovery material: restore it, never delete the record or reconstruct what was accepted, and where that leaves it.</summary>
    private static void AssertNoWorkaroundOffered(string told)
    {
        Assert.Contains(SpecificationFinalization.UnrestorableGuidance, told);
        Assert.DoesNotContain("removing it", told);
    }

    [Fact]
    public async Task Once_the_ACCEPT_is_recorded_an_older_process_result_no_longer_says_the_run_awaits_it()
    {
        using var harness = SeededHarness();
        var (accepted, gate) = await SeveralAtAcceptAsync(harness);
        var outcome = Path.Combine(new RunStore(harness.Home).RunDirectory(accepted), "outcome.json");
        var recorded = File.ReadAllText(outcome);
        Assert.Contains("awaiting the human ACCEPT", await StatusAsync(harness, accepted));

        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, accepted, gate);

        var status = await StatusAsync(harness, accepted);
        Assert.DoesNotContain("awaiting the human ACCEPT", status);
        Assert.DoesNotContain("AwaitingAcceptance", status);
        Assert.Contains("Last run result: superseded by your ACCEPT", status);

        var operational = (await StatusJsonAsync(harness, accepted)).GetProperty("operational");
        Assert.False(operational.TryGetProperty("lastProcess", out var process) && process.ValueKind != JsonValueKind.Null);
        Assert.Equal(recorded, File.ReadAllText(outcome));
    }
}
