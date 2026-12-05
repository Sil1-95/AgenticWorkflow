using System.Diagnostics;
using System.Text.Json;
using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Cli.Controller;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Execution.Local;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// What is left behind around a finalization: leftovers of a completed one, damaged or lost recovery material, who recovers, and what a list of tasks says about it.
/// </summary>
public sealed partial class FinalizationCliTests
{
    private static string RecordOf(CliHarness harness)
        => Path.Combine(harness.Home, "projects", WorkspaceIdentity.KeyOf(harness.Workspace), "pending-finalization.json");

    private static Task<TaskListing> ListAsync(CliHarness harness, int limit = 50)
        => new RunTaskCatalog(harness.Services(), new RunStore(harness.Home)).ListAsync(limit, harness.Workspace, CancellationToken.None);

    private static async Task<TaskSummary> SummaryAsync(CliHarness harness, TaskId runId)
        => (await ListAsync(harness)).Tasks.Single(t => t.TaskId == runId.Value);

    private static async Task<JsonElement> StatusJsonAsync(CliHarness harness, TaskId runId)
    {
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));

        using var document = JsonDocument.Parse(harness.Out.ToString());

        return document.RootElement.Clone();
    }

    private static async Task<string> StatusAsync(CliHarness harness, TaskId runId)
    {
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));

        return harness.Out.ToString();
    }

    /// <summary>An acceptance that died after the design was promoted and nothing else.</summary>
    private static async Task<(TaskId RunId, GateId Gate)> InterruptedAfterOnePromotionAsync(CliHarness harness)
    {
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, runId, gate);

        return (runId, gate);
    }

    /// <summary>The kept copy of the accepted content of the file promoted last (<see cref="OtherSpecPath"/>).</summary>
    private static string LastKeptCopyOf(CliHarness harness, TaskId runId) => Path.Combine(JournalOf(harness, runId), "after", "2");

    // ---- leftovers of a completed finalization ---------------------------------------------------------------------------------

    private static async Task<(TaskId RunId, GateId Gate)> CompletedWithLeftoversAsync(CliHarness harness)
    {
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = new FaultingFinalizer(new LocalSpecificationFinalizer()) { CrashBeforeJournalDeleted = true };
        await CrashDuringAcceptAsync(harness, runId, gate);

        return (runId, gate);
    }

    [Fact]
    public async Task The_leftovers_of_a_completed_run_are_said_to_be_leftovers_and_ask_for_nothing()
    {
        using var harness = SeededHarness();
        var (runId, _) = await CompletedWithLeftoversAsync(harness);

        var status = await StatusAsync(harness, runId);
        var json = await StatusJsonAsync(harness, runId);

        Assert.Contains("Specification finalization finished", status);
        Assert.DoesNotContain("was interrupted", status);
        var recovery = json.GetProperty("operational").GetProperty("finalizationRecovery");
        Assert.True(recovery.GetProperty("completed").GetBoolean());
        Assert.False(recovery.GetProperty("needsPerson").GetBoolean());
        var listing = await ListAsync(harness);
        Assert.Null(listing.UnlistedRecovery);
        Assert.Null(listing.Tasks.Single().RecoveryConflict);
    }

    [Fact]
    public async Task After_COMPLETED_the_cleanup_never_touches_the_workspace_again_even_with_a_damaged_journal_and_files_that_moved_on()
    {
        using var harness = SeededHarness();
        var (runId, _) = await CompletedWithLeftoversAsync(harness);
        File.WriteAllBytes(Path.Combine(JournalOf(harness, runId), "plan.json"), new byte[64]);

        // the person puts the replaced specification back after the run completed: that is theirs to do
        harness.Write(SpecPath, BaseSpec);
        var moved = Snapshot(harness);

        Assert.Equal(AnotherTaskExit, await StartAnotherTaskAsync(harness));

        Assert.Null(PendingOf(harness));
        Assert.False(Directory.Exists(JournalOf(harness, runId)));
        Assert.Equal(moved[SpecPath], Snapshot(harness)[SpecPath]);
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    [Fact]
    public async Task A_run_completed_by_recovery_no_longer_reports_that_it_ended_awaiting_the_ACCEPT()
    {
        using var harness = SeededHarness();
        var (runId, _) = await InterruptedAfterOnePromotionAsync(harness);

        await StartAnotherTaskAsync(harness);

        var status = await StatusAsync(harness, runId);
        Assert.Contains("completed by recovery", status);
        Assert.DoesNotContain("disagrees with the event stream", status);
    }

    [Fact]
    public async Task Requesting_changes_removes_what_a_crash_had_prepared_for_the_gate_it_closes()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = new FaultingFinalizer(new LocalSpecificationFinalizer()) { CrashAfterPrepare = true };
        await CrashDuringAcceptAsync(harness, runId, gate);
        Assert.True(Directory.Exists(JournalOf(harness, runId)));
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

        await harness.RunAsync("request-changes", runId.ToString(), "--gate", gate.ToString(), "--feedback", "Not this.");

        Assert.False(Directory.Exists(JournalOf(harness, runId)));
    }

    // ---- aw continue -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Continuing_an_accepted_run_completes_its_finalization_without_an_agent_or_a_new_decision()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, _) = await InterruptedAfterOnePromotionAsync(harness);
        var decisions = (await LoadAsync(harness, runId)).GateDecisions.Length;
        var starts = harness.Factory.Runtime.StartRequests.Count;

        Assert.Contains($"'aw continue {runId}' completes the accepted finalization", await StatusAsync(harness, runId));
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));

        Assert.Contains("its finalization is now complete", harness.Out.ToString());
        Assert.Equal(starts, harness.Factory.Runtime.StartRequests.Count);
        Assert.Equal(decisions, (await LoadAsync(harness, runId)).GateDecisions.Length);
        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task While_a_finalization_waits_to_be_recovered_the_status_does_not_call_the_run_unaccepted_or_beyond_recovery()
    {
        using var harness = SeededHarness();
        var (runId, _) = await InterruptedAfterOnePromotionAsync(harness);

        var status = await StatusAsync(harness, runId);

        Assert.Contains("your ACCEPT is recorded", status);
        Assert.DoesNotContain("no_pending_accept_gate", status);
        Assert.DoesNotContain("No in-place recovery command", status);

        var summary = await SummaryAsync(harness, runId);
        Assert.Null(summary.RecoveryConflict);
        Assert.Null((await ListAsync(harness)).UnlistedRecovery);
    }

    [Fact]
    public async Task The_list_of_runs_says_that_an_ACCEPT_is_required_to_finalize_and_that_an_accepted_run_is_finalizing()
    {
        using var harness = NewHarness(SeedSpec, acceptance: "none");
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("runs"));
        Assert.Contains("acceptance none (ACCEPT required to finalize specifications)", harness.Out.ToString());

        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, runId, gate);

        Assert.Equal(0, await harness.RunAsync("runs"));
        Assert.Contains("(accepted, finalizing)", harness.Out.ToString());
    }

    // ---- damaged or lost recovery material ------------------------------------------------------------------------------------

    [Fact]
    public async Task A_damaged_kept_copy_stops_recovery_is_listed_as_needing_the_person_and_is_never_written()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, _) = await InterruptedAfterOnePromotionAsync(harness);
        var kept = File.ReadAllBytes(LastKeptCopyOf(harness, runId));
        File.WriteAllBytes(LastKeptCopyOf(harness, runId), new byte[kept.Length]);
        var stopped = Snapshot(harness);

        Assert.Equal(ExitCodes.UsageOrConfiguration, await StartAnotherTaskAsync(harness));

        Assert.Contains("missing or damaged, so nothing was written", harness.Error.ToString());
        Assert.Contains(SpecificationFinalization.UnrestorableGuidance, harness.Error.ToString());
        Assert.Equal(stopped, Snapshot(harness));
        var summary = await SummaryAsync(harness, runId);
        Assert.Equal(new RecoveryAttention(runId.ToString(), OtherSpecPath), summary.RecoveryConflict);
        Assert.Null((await ListAsync(harness)).UnlistedRecovery);

        File.WriteAllBytes(LastKeptCopyOf(harness, runId), kept);
        await StartAnotherTaskAsync(harness);

        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_damaged_or_missing_journal_after_ACCEPT_fails_closed_every_time_and_names_what_to_restore(bool damaged)
    {
        using var harness = SeededHarness();
        var (runId, gate) = await InterruptedAfterOnePromotionAsync(harness);
        var plan = Path.Combine(JournalOf(harness, runId), "plan.json");

        if (damaged)
            File.WriteAllText(plan, "{ not json");
        else
            Directory.Delete(JournalOf(harness, runId), recursive: true);

        var stopped = Snapshot(harness);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.Equal(ExitCodes.UsageOrConfiguration, await StartAnotherTaskAsync(harness));
            Assert.Contains(JournalOf(harness, runId), harness.Error.ToString());
            Assert.Contains(SpecificationFinalization.UnrestorableGuidance, harness.Error.ToString());
        }

        Assert.Equal(stopped, Snapshot(harness));
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);
        Assert.NotNull(PendingOf(harness));
        Assert.NotNull((await SummaryAsync(harness, runId)).RecoveryConflict);
    }

    [Fact]
    public async Task An_accepted_run_whose_workspace_record_is_gone_is_said_to_need_the_person_and_is_never_completed_by_guessing()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await InterruptedAfterOnePromotionAsync(harness);
        File.Delete(RecordOf(harness));
        var stopped = Snapshot(harness);

        var status = await StatusAsync(harness, runId);
        Assert.Contains("workspace record of its finalization is missing", status);
        Assert.Contains($"Restore the missing record. {SpecificationFinalization.UnrestorableGuidance}", status);
        Assert.Equal(new RecoveryAttention(runId.ToString(), null), (await SummaryAsync(harness, runId)).RecoveryConflict);
        harness.ResetOutput();

        Assert.NotEqual(0, await harness.RunAsync("continue", runId.ToString()));

        Assert.Contains("nothing is guessed", harness.Error.ToString());
        Assert.Equal(stopped, Snapshot(harness));
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"version\":1,\"record\":{\"workspace\":\"x\",\"runId\":\"nonsense\",\"gateId\":\"nonsense\",\"fingerprint\":\"f\",\"journalDirectory\":\"j\",\"accepted\":true}}")]
    public async Task A_damaged_workspace_record_fails_closed_is_kept_and_is_listed_for_the_project(string content)
    {
        using var harness = SeededHarness();
        var (runId, _) = await InterruptedAfterOnePromotionAsync(harness);
        File.WriteAllText(RecordOf(harness), content);
        var stopped = Snapshot(harness);

        // Such a record names no task, so the project says it, once.
        var listing = await ListAsync(harness);
        Assert.Equal(new RecoveryAttention(RunFinalizationReader.UnknownOwner, null), listing.UnlistedRecovery);
        Assert.Null(listing.Tasks.Single().RecoveryConflict);
        harness.ResetOutput();

        Assert.Equal(ExitCodes.UsageOrConfiguration, await StartAnotherTaskAsync(harness));

        Assert.Contains("nothing is discarded or completed from a damaged record", harness.Error.ToString());
        Assert.Contains($"Restore or repair that record. {SpecificationFinalization.UnrestorableGuidance}", harness.Error.ToString());
        Assert.DoesNotContain("removing it", harness.Error.ToString());
        Assert.Equal(stopped, Snapshot(harness));
        Assert.Equal(content, File.ReadAllText(RecordOf(harness)));
    }

    [Fact]
    public async Task A_recovery_conflict_of_a_run_the_list_does_not_hold_is_still_said_for_the_project()
    {
        using var harness = SeededHarness();
        var (runId, _) = await InterruptedAfterOnePromotionAsync(harness);
        harness.Write(OtherSpecPath, "# someone else's version\n");
        await StartAnotherTaskAsync(harness);

        var none = await ListAsync(harness, limit: 0);

        Assert.Equal(new RecoveryAttention(runId.ToString(), OtherSpecPath), none.UnlistedRecovery);
    }

    [Fact]
    public async Task A_run_that_can_no_longer_be_read_stops_recovery_with_its_name()
    {
        using var harness = SeededHarness();
        var (runId, _) = await InterruptedAfterOnePromotionAsync(harness);
        File.Delete(Path.Combine(new RunStore(harness.Home).RunDirectory(runId), RunStore.DatabaseFileName));
        var stopped = Snapshot(harness);

        Assert.Equal(ExitCodes.UsageOrConfiguration, await StartAnotherTaskAsync(harness));

        Assert.Contains("could not be read", harness.Error.ToString());
        Assert.Contains($"Owner: {runId}", harness.Error.ToString());
        Assert.Equal(stopped, Snapshot(harness));
        Assert.True(PendingOf(harness)!.IsBlocked);
        Assert.Equal(runId.ToString(), (await ListAsync(harness)).UnlistedRecovery?.Owner ?? (await SummaryAsync(harness, runId)).RecoveryConflict?.Owner);
    }

    // ---- controller restart ----------------------------------------------------------------------------------------------------

    private static async Task EventuallyAsync(Func<Task<bool>> condition, string what)
    {
        var clock = Stopwatch.StartNew();

        while (!await condition())
        {
            if (clock.Elapsed > ControllerTestSupport.Patience)
                throw new TimeoutException($"Timed out waiting for: {what}.");

            await Task.Delay(25);
        }
    }

    [Fact]
    public async Task A_starting_controller_rolls_an_accepted_finalization_forward()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, _) = await InterruptedAfterOnePromotionAsync(harness);
        var starts = harness.Factory.Runtime.StartRequests.Count;

        await using var controller = await SupervisedController.StartAsync(harness);
        await EventuallyAsync(() => Task.FromResult(!File.Exists(RecordOf(harness))), "the recovery");

        Assert.Equal(starts, harness.Factory.Runtime.StartRequests.Count);
        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task A_starting_controller_records_a_recovery_that_cannot_continue_and_never_blocks_or_resumes_the_accepted_run()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await InterruptedAfterOnePromotionAsync(harness);
        harness.Write(OtherSpecPath, "# someone else's version\n");
        var stopped = Snapshot(harness);

        await using var controller = await SupervisedController.StartAsync(harness);
        await EventuallyAsync(async () => (await SummaryAsync(harness, runId)).RecoveryConflict is not null, "the recorded conflict");

        var reply = await controller.SendAsync(new ContinueTaskRequest { TaskId = runId.ToString() });

        Assert.Equal(ControllerErrorCodes.PreconditionFailed, reply.Error!.Code);
        Assert.Equal(stopped, Snapshot(harness));
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);
    }

    [Fact]
    public async Task Continuing_through_the_controller_completes_an_accepted_run_and_schedules_no_work()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        await using var controller = await SupervisedController.StartAsync(harness, retry: NotDuringThisTest);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringDirectAcceptAsync(harness, runId, gate);

        var reply = await controller.SendAsync(new ContinueTaskRequest { TaskId = runId.ToString() });

        Assert.False(Assert.IsType<WorkflowAcceptedResult>(reply.Result).WorkScheduled);
        await AssertRolledForwardAsync(harness, runId, clean);
    }

    /// <summary>An acceptance that dies in this process while a controller runs elsewhere: the command is run directly, not handed over.</summary>
    private static async Task CrashDuringDirectAcceptAsync(CliHarness harness, TaskId runId, GateId gate)
    {
        var shown = await FingerprintAsync(harness, runId);
        harness.ResetOutput();

        Assert.Equal(ExitCodes.AcceptedNotCompleted, await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown, "--direct"));
        Assert.Contains(nameof(SimulatedCrash), harness.Out.ToString());

        harness.Finalizer = null;
        harness.ResetOutput();
    }
}
