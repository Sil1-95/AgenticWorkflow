using System.Text.Json;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Execution.Local;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// The crash model of finalization through the real CLI composition over a real workspace. The central rule: once the person's ACCEPT of the exact finalization is
/// durably recorded, recovery only moves the workspace forward to exactly that accepted state before anything else may proceed; and until it is, nothing in the workspace
/// ever changes. A crash is an exception that nothing catches, thrown between two steps of the real code.
/// </summary>
public sealed partial class FinalizationCliTests
{
    private const int AnotherTaskExit = 37;

    private const string OtherSpecPath = "openspec/specs/other/spec.md";

    private sealed class SimulatedCrash : Exception;

    /// <summary>The real finalizer, with a crash injected after it prepared, or before it forgets a journal.</summary>
    private sealed class FaultingFinalizer(ISpecificationFinalizer inner) : ISpecificationFinalizer
    {
        public bool CrashAfterPrepare { get; init; }

        /// <summary>The journal is deleted and then the process dies, as if cleanup was interrupted between its two steps.</summary>
        public bool CrashAfterJournalDeleted { get; init; }

        public bool CrashBeforeJournalDeleted { get; init; }

        /// <summary>Runs when promotion is about to begin: the first moment the workspace can change.</summary>
        public Action? BeforePromote { get; init; }

        public Task<bool> ArchiveExistsAsync(string workspacePath, AgenticWorkflow.Core.Specifications.SpecificationChange change, CancellationToken cancellationToken = default)
            => inner.ArchiveExistsAsync(workspacePath, change, cancellationToken);

        public Task<bool> HasJournalAsync(string journalDirectory, CancellationToken cancellationToken = default) => inner.HasJournalAsync(journalDirectory, cancellationToken);

        public async Task PrepareAsync(string workspacePath, string journalDirectory, FinalizationPlan plan, string taskId, string gateId, CancellationToken cancellationToken = default)
        {
            await inner.PrepareAsync(workspacePath, journalDirectory, plan, taskId, gateId, cancellationToken);

            if (CrashAfterPrepare)
                throw new SimulatedCrash();
        }

        public Task PromoteAsync(PendingFinalization record, CancellationToken cancellationToken = default)
        {
            BeforePromote?.Invoke();

            return inner.PromoteAsync(record, cancellationToken);
        }

        public async Task DiscardAsync(string journalDirectory, CancellationToken cancellationToken = default)
        {
            if (CrashBeforeJournalDeleted)
                throw new SimulatedCrash();

            await inner.DiscardAsync(journalDirectory, cancellationToken);

            if (CrashAfterJournalDeleted)
                throw new SimulatedCrash();
        }
    }

    /// <summary>The real record, with a crash injected right after (or, for <paramref name="crashBefore"/>, right before) one of its writes, and something that happens elsewhere right after one.</summary>
    private sealed class FaultingPendingStore(
        IPendingFinalizationStore inner,
        Func<PendingFinalization, bool> crashAfter,
        Func<PendingFinalization, bool>? crashBefore = null,
        Action<PendingFinalization>? afterWrite = null) : IPendingFinalizationStore
    {
        public PendingFinalization? Find(string workspacePath) => inner.Find(workspacePath);

        public IReadOnlyList<PendingFinalization> List() => inner.List();

        public IDisposable? TryAcquireOwnership(string workspacePath) => inner.TryAcquireOwnership(workspacePath);

        public void Write(PendingFinalization record)
        {
            if (crashBefore?.Invoke(record) == true)
                throw new SimulatedCrash();

            inner.Write(record);
            afterWrite?.Invoke(record);

            if (crashAfter(record))
                throw new SimulatedCrash();
        }

        public void Clear(string workspacePath) => inner.Clear(workspacePath);
    }

    private static LocalSpecificationFinalizer CrashingAt(string checkpoint)
        => new(reached =>
        {
            if (reached == checkpoint)
                throw new SimulatedCrash();
        });

    /// <summary>Two WHAT capabilities and one HOW design: three current files are promoted, in path order <c>feature/design.md</c>, <c>feature/spec.md</c>, <c>other/spec.md</c>.</summary>
    private static async Task<(TaskId RunId, GateId Gate)> SeveralAtAcceptAsync(CliHarness harness)
        => await WhatAndHowAtAcceptAsync(
            harness,
            [SpecPath, OtherSpecPath],
            [],
            [.. ChangeFiles(), ("specs/other/spec.md", "## MODIFIED Requirements\n\n### Requirement: Other\n\nOther SHALL hold, and be logged.\n")]);

    private static CliHarness SeededHarness() => NewHarness(SeedSpec);

    /// <summary>What an uninterrupted acceptance of the same task leaves: every interrupted one must end exactly like it.</summary>
    private static async Task<SortedDictionary<string, string>> CleanResultAsync()
    {
        using var clean = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(clean);

        Assert.Equal(0, await AcceptShownAsync(clean, runId, gate));

        return Snapshot(clean, runId);
    }

    /// <summary>
    /// Accepts the task with the given faults armed; the "process died" leaves the state a death at that point would. What the CLI still manages to report follows what the
    /// history holds by then: an internal error before the ACCEPT, a recorded ACCEPT naming the failure until the COMPLETED, and a completed task after it.
    /// </summary>
    private static async Task CrashDuringAcceptAsync(CliHarness harness, TaskId runId, GateId gate)
    {
        var shown = await FingerprintAsync(harness, runId);
        harness.ResetOutput();

        var exit = await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown);

        var task = await LoadAsync(harness, runId);

        if (task.WorkflowState == WorkflowState.Completed)
        {
            Assert.Equal(ExitCodes.Success, exit);
        }
        else if (task.AcceptedPendingCompletion is not null)
        {
            Assert.Equal(ExitCodes.AcceptedNotCompleted, exit);
            Assert.Contains("Your ACCEPT is recorded and stands.", harness.Out.ToString());
            Assert.Contains(nameof(SimulatedCrash), harness.Out.ToString());
        }
        else
        {
            Assert.Equal(ExitCodes.InternalError, exit);
            Assert.Contains(nameof(SimulatedCrash), harness.Error.ToString());
        }

        harness.Finalizer = null;
        harness.PendingFinalizations = null;
        harness.ResetOutput();
    }

    /// <summary>The person's ACCEPT stands in the run's history while the task is not completed: running, accepted, asking for nothing.</summary>
    private static async Task AssertAcceptedNotCompletedAsync(CliHarness harness, TaskId runId, GateId gate)
    {
        var task = await LoadAsync(harness, runId);

        Assert.Equal(WorkflowState.Running, task.WorkflowState);
        Assert.Equal(gate, task.AcceptedPendingCompletion!.Id);
        Assert.Equal(GateAction.Accept, task.DecisionFor(gate)!.Action);
        Assert.Null(task.PendingGate);
    }

    private static PendingFinalization? PendingOf(CliHarness harness) => harness.Services().PendingFinalizations.Find(harness.Workspace);

    private static string JournalOf(CliHarness harness, TaskId runId) => Path.Combine(new RunStore(harness.Home).RunDirectory(runId), "finalization");

    /// <summary>Another task starts in the same project: the first thing that happens is the recovery.</summary>
    private static async Task<int> StartAnotherTaskAsync(CliHarness harness)
    {
        harness.Factory.Runtime.Turn = Implements();
        harness.ResetOutput();

        return await harness.RunAsync("run", "another task");
    }

    // ---- 1. before ACCEPT ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_crash_after_preparation_but_before_any_record_changes_nothing_and_the_acceptance_can_simply_be_repeated()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var before = Snapshot(harness);
        harness.Finalizer = new FaultingFinalizer(new LocalSpecificationFinalizer()) { CrashAfterPrepare = true };

        await CrashDuringAcceptAsync(harness, runId, gate);

        Assert.Equal(before, Snapshot(harness));
        Assert.Null(PendingOf(harness));
        Assert.Equal(WorkflowState.AwaitingHuman, (await LoadAsync(harness, runId)).WorkflowState);

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));

        Assert.Equal(clean, Snapshot(harness, runId));
    }

    [Fact]
    public async Task A_crash_after_the_guard_but_before_the_ACCEPT_is_discarded_and_no_accepted_file_is_ever_promoted()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var before = Snapshot(harness);
        harness.PendingFinalizations = new FaultingPendingStore(harness.Services().PendingFinalizations, record => !record.Accepted);

        await CrashDuringAcceptAsync(harness, runId, gate);

        var pending = PendingOf(harness)!;
        Assert.False(pending.Accepted);
        Assert.Equal(before, Snapshot(harness));

        // another task starts: the unaccepted finalization is simply discarded, the workspace never moves, and the run is still waiting for its decision
        Assert.Equal(AnotherTaskExit, await StartAnotherTaskAsync(harness));

        Assert.Null(PendingOf(harness));
        Assert.False(Directory.Exists(JournalOf(harness, runId)));
        Assert.Equal(before.Where(f => !f.Key.Contains("aw-", StringComparison.Ordinal)), Snapshot(harness).Where(f => !f.Key.Contains("aw-", StringComparison.Ordinal)));
        Assert.True(Exists(harness, ChangeOf(runId)));
        Assert.False(Exists(harness, ArchiveOf(runId)));
        Assert.Equal(WorkflowState.AwaitingHuman, (await LoadAsync(harness, runId)).WorkflowState);

        // and the person's acceptance still gives exactly the uninterrupted result
        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));
        Assert.Equal(clean, SnapshotWithoutOtherRuns(harness, runId));
    }

    private static SortedDictionary<string, string> SnapshotWithoutOtherRuns(CliHarness harness, TaskId runId)
        => new(Snapshot(harness, runId).Where(f => !f.Key.Contains("/changes/aw-", StringComparison.Ordinal) || f.Key.Contains("{change}", StringComparison.Ordinal)).ToDictionary(f => f.Key, f => f.Value), StringComparer.Ordinal);

    // ---- 2-6. after ACCEPT -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_crash_right_after_the_durable_ACCEPT_but_before_the_first_promotion_is_rolled_forward_by_the_next_task()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var before = Snapshot(harness);
        harness.PendingFinalizations = new FaultingPendingStore(harness.Services().PendingFinalizations, record => record.Accepted);

        await CrashDuringAcceptAsync(harness, runId, gate);

        Assert.True(PendingOf(harness)!.Accepted);
        Assert.Equal(before, Snapshot(harness));   // nothing was promoted yet
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);

        await StartAnotherTaskAsync(harness);

        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task A_crash_after_one_of_several_promotions_is_rolled_forward_before_the_next_task_reads_any_specification()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);

        await CrashDuringAcceptAsync(harness, runId, gate);

        // the temporary state: one of the three promoted, the others still the old ones, nothing archived, nothing completed
        Assert.Contains("Detail only the design file states", Read(harness, DesignPath));
        Assert.Equal(BaseSpec, Read(harness, SpecPath).Replace("\r\n", "\n"));
        Assert.True(Exists(harness, ChangeOf(runId)));
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);

        // a second task starts: it is the recovery that completes the remaining promotions and the archive, then verifies, and only then does the task begin
        var exit = await StartAnotherTaskAsync(harness);

        Assert.Equal(AnotherTaskExit, exit);
        await AssertRolledForwardAsync(harness, runId, clean);
        Assert.Contains("be logged", Read(harness, OtherSpecPath));
        Assert.Contains("### Requirement: Logging", Read(harness, SpecPath));
    }

    [Fact]
    public async Task A_crash_after_all_promotions_but_before_the_archive_is_rolled_forward()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.AllPromotedCheckpoint);

        await CrashDuringAcceptAsync(harness, runId, gate);

        Assert.Contains("be logged", Read(harness, OtherSpecPath));
        Assert.True(Exists(harness, ChangeOf(runId)));
        Assert.False(Exists(harness, ArchiveOf(runId)));

        await StartAnotherTaskAsync(harness);

        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task A_crash_after_the_archive_but_before_COMPLETED_is_rolled_forward_and_only_then_is_the_task_completed()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.VerifiedCheckpoint);

        await CrashDuringAcceptAsync(harness, runId, gate);

        // everything is on disk, yet the task is not completed: ACCEPT and COMPLETED are different facts
        Assert.True(Exists(harness, ArchiveOf(runId)));
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);

        await StartAnotherTaskAsync(harness);

        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task A_crash_after_COMPLETED_but_before_the_journal_cleanup_is_cleaned_up_without_rolling_anything_back()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = new FaultingFinalizer(new LocalSpecificationFinalizer()) { CrashBeforeJournalDeleted = true };

        await CrashDuringAcceptAsync(harness, runId, gate);

        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
        Assert.NotNull(PendingOf(harness));
        Assert.True(Directory.Exists(JournalOf(harness, runId)));
        Assert.Equal(clean, Snapshot(harness, runId));

        await StartAnotherTaskAsync(harness);

        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task A_record_whose_journal_is_already_gone_after_COMPLETED_is_simply_cleared()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = new FaultingFinalizer(new LocalSpecificationFinalizer()) { CrashAfterJournalDeleted = true };

        await CrashDuringAcceptAsync(harness, runId, gate);

        Assert.NotNull(PendingOf(harness));
        Assert.False(Directory.Exists(JournalOf(harness, runId)));

        await StartAnotherTaskAsync(harness);

        await AssertRolledForwardAsync(harness, runId, clean);
    }

    /// <summary>The workspace is exactly the accepted finalization, the task completed, and no trace of the interrupted finalization is left.</summary>
    private static async Task AssertRolledForwardAsync(CliHarness harness, TaskId runId, SortedDictionary<string, string> clean)
    {
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
        Assert.Null(PendingOf(harness));
        Assert.False(Directory.Exists(JournalOf(harness, runId)));
        Assert.Equal(clean, SnapshotWithoutOtherRuns(harness, runId));
        Assert.False(Exists(harness, ChangeOf(runId)));
        Assert.True(Exists(harness, ArchiveOf(runId)));
    }

    // ---- authority: the ACCEPT is the run's own history ---------------------------------------------------------------------------

    [Fact]
    public async Task The_ACCEPT_is_already_in_the_runs_history_when_the_first_current_specification_can_change()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var before = Snapshot(harness);
        var seen = new List<string>();
        harness.Finalizer = new FaultingFinalizer(new LocalSpecificationFinalizer())
        {
            BeforePromote = () =>
            {
                var task = LoadAsync(harness, runId).GetAwaiter().GetResult();

                seen.Add($"{task.WorkflowState}:{task.AcceptedPendingCompletion?.Id == gate}:{Snapshot(harness).SequenceEqual(before)}");
            },
        };

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));

        Assert.Equal([$"{WorkflowState.Running}:True:True"], seen);
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    [Fact]
    public async Task When_the_ACCEPT_cannot_be_recorded_nothing_in_the_specifications_changes_and_everything_prepared_is_forgotten()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var before = Snapshot(harness);

        // between the guard and the ACCEPT the run moves on (someone else requested changes), so the ACCEPT is refused
        harness.PendingFinalizations = new FaultingPendingStore(
            harness.Services().PendingFinalizations,
            _ => false,
            afterWrite: record =>
            {
                if (record.Accepted)
                    return;

                var tasks = new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None).GetAwaiter().GetResult();
                var snapshot = tasks.LoadAsync(runId).GetAwaiter().GetResult();

                tasks.RequestChangesAsync(snapshot, gate, "Not this.").GetAwaiter().GetResult();
            });
        var shown = await FingerprintAsync(harness, runId);
        harness.ResetOutput();

        var exit = await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown);

        Assert.NotEqual(0, exit);
        Assert.Equal(before, Snapshot(harness));
        Assert.Null((await LoadAsync(harness, runId)).AcceptedPendingCompletion);
        Assert.False(Directory.Exists(JournalOf(harness, runId)));
        Assert.Null(harness.Services().PendingFinalizations.Find(harness.Workspace));
    }

    [Fact]
    public async Task A_crash_after_the_ACCEPT_is_recorded_but_before_the_workspace_record_notes_it_still_rolls_forward()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var before = Snapshot(harness);
        harness.PendingFinalizations = new FaultingPendingStore(harness.Services().PendingFinalizations, _ => false, crashBefore: record => record.Accepted);

        await CrashDuringAcceptAsync(harness, runId, gate);

        // the history is the authority: the record does not yet say it, the run does
        Assert.False(PendingOf(harness)!.Accepted);
        await AssertAcceptedNotCompletedAsync(harness, runId, gate);
        Assert.Equal(before, Snapshot(harness));

        await StartAnotherTaskAsync(harness);

        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task A_record_that_says_ACCEPT_where_the_runs_history_holds_none_stops_recovery_and_names_the_run_and_gate()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var before = Snapshot(harness);
        harness.PendingFinalizations = new FaultingPendingStore(harness.Services().PendingFinalizations, record => !record.Accepted);
        await CrashDuringAcceptAsync(harness, runId, gate);
        harness.Services().PendingFinalizations.Write(PendingOf(harness)! with { Accepted = true });

        var exit = await StartAnotherTaskAsync(harness);

        Assert.Equal(ExitCodes.UsageOrConfiguration, exit);
        var error = harness.Error.ToString();
        Assert.Contains("holds no such acceptance", error);
        Assert.Contains(SpecificationFinalization.UnrestorableGuidance, error);
        Assert.Contains(gate.ToString(), error);
        Assert.Contains($"Owner: {runId}", error);
        Assert.Equal(before, Snapshot(harness));      // nothing was guessed: not promoted, not discarded
        Assert.NotNull(PendingOf(harness));
        Assert.Equal(WorkflowState.AwaitingHuman, (await LoadAsync(harness, runId)).WorkflowState);
    }

    [Fact]
    public async Task Aborting_after_a_recorded_ACCEPT_cannot_revoke_it_the_finalization_is_completed_first()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, runId, gate);

        var exit = await harness.RunAsync("abort", runId.ToString());

        Assert.NotEqual(0, exit);
        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task While_the_accepted_finalization_is_interrupted_the_status_says_ACCEPT_is_approved_the_workflow_is_not_completed_and_asks_for_nothing()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, runId, gate);

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();
        Assert.Contains("ACCEPT: approved.", status);
        Assert.Contains("Workflow: not completed yet.", status);
        Assert.DoesNotContain("awaiting your ACCEPT", status, StringComparison.OrdinalIgnoreCase);
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));
        using var document = JsonDocument.Parse(harness.Out.ToString());
        var root = document.RootElement;

        Assert.Equal("running", root.GetProperty("state").GetString());
        Assert.Equal("accepted_awaiting_completion", root.GetProperty("stageReason").GetString());
        Assert.Equal("accepted", root.GetProperty("completion").GetProperty("accept").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("pendingRequest").ValueKind);
        Assert.True(root.GetProperty("operational").GetProperty("finalizationRecovery").GetProperty("accepted").GetBoolean());
    }

    // ---- 7. reads fail closed --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task While_a_finalization_is_interrupted_the_specifications_are_not_readable_and_reading_repairs_nothing()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, runId, gate);
        var halfWay = Snapshot(harness);
        var layout = SpecificationLayout.ForTask(runId);

        var refused = await Assert.ThrowsAsync<SpecificationAuthorityUnavailableException>(
            () => harness.Services().SpecificationDocuments.ReadDocumentsAsync(harness.Workspace, layout));

        Assert.Equal(runId.ToString(), refused.Owner);
        Assert.Contains("Specification finalization was interrupted.", refused.Message);
        Assert.Contains("Current specification files are not authoritative yet.", refused.Message);
        Assert.Contains("AgenticWorkflow must finish recovery before work can continue.", refused.Message);
        Assert.Contains($"Owner: {runId}", refused.Message);

        // inspecting from every read-only command says so and neither shows the half-applied files nor repairs anything
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();
        Assert.Contains("Specification finalization was interrupted.", status);
        Assert.Contains("Current specification files are not authoritative yet.", status);
        Assert.Contains("completed exactly as accepted", status);
        Assert.Contains($"Owner: {runId}", status);
        Assert.DoesNotContain("On ACCEPT", status);
        harness.ResetOutput();

        Assert.NotEqual(0, await harness.RunAsync("spec", "show", runId.ToString(), "--all", "--working"));
        Assert.Contains("not authoritative", harness.Error.ToString());
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));
        using (var document = JsonDocument.Parse(harness.Out.ToString()))
        {
            var recovery = document.RootElement.GetProperty("operational").GetProperty("finalizationRecovery");

            Assert.Equal(runId.ToString(), recovery.GetProperty("owner").GetString());
            Assert.True(recovery.GetProperty("accepted").GetBoolean());
            Assert.False(recovery.GetProperty("needsPerson").GetBoolean());
            Assert.False(document.RootElement.GetProperty("operational").TryGetProperty("finalization", out var preview) && preview.ValueKind == JsonValueKind.Object);
        }

        Assert.Equal(halfWay, Snapshot(harness));
        Assert.NotNull(PendingOf(harness));
    }

    // ---- accept and request-changes recover too --------------------------------------------------------------------------------

    [Fact]
    public async Task Accepting_again_after_a_crash_recovers_first_and_then_says_the_acceptance_was_already_final()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, runId, gate);

        Assert.Equal(ExitCodes.GateDecisionRefused, await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString()));

        Assert.Contains("already decided", harness.Error.ToString());
        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task Requesting_changes_after_a_durable_ACCEPT_cannot_undo_it_the_finalization_is_completed_first()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, runId, gate);
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

        var exit = await harness.RunAsync("request-changes", runId.ToString(), "--gate", gate.ToString(), "--feedback", "Not this.");

        Assert.Equal(ExitCodes.GateDecisionRefused, exit);
        await AssertRolledForwardAsync(harness, runId, clean);
    }

    [Fact]
    public async Task Requesting_changes_while_nothing_was_accepted_discards_the_preparation_and_proceeds()
    {
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        var before = Snapshot(harness);
        harness.PendingFinalizations = new FaultingPendingStore(harness.Services().PendingFinalizations, record => !record.Accepted);
        await CrashDuringAcceptAsync(harness, runId, gate);
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

        await harness.RunAsync("request-changes", runId.ToString(), "--gate", gate.ToString(), "--feedback", "Not this.");

        Assert.Null(PendingOf(harness));
        Assert.Equal(before, Snapshot(harness));
        Assert.NotEqual(WorkflowState.AwaitingHuman, (await LoadAsync(harness, runId)).WorkflowState);
    }

    // ---- 9. repeated recovery --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_recovery_that_is_itself_interrupted_is_repeated_and_repeating_it_again_changes_nothing()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, runId, gate);

        foreach (var checkpoint in new[] { LocalSpecificationFinalizer.PromotedCheckpoint + SpecPath, LocalSpecificationFinalizer.AllPromotedCheckpoint, LocalSpecificationFinalizer.ArchivedCheckpoint, LocalSpecificationFinalizer.VerifiedCheckpoint })
        {
            harness.Finalizer = CrashingAt(checkpoint);

            Assert.Equal(ExitCodes.InternalError, await StartAnotherTaskAsync(harness));
            Assert.NotNull(PendingOf(harness));
        }

        harness.Finalizer = null;
        Assert.Equal(AnotherTaskExit, await StartAnotherTaskAsync(harness));
        await AssertRolledForwardAsync(harness, runId, clean);

        // nothing is left to recover: another start does not touch the specifications
        var done = Snapshot(harness);

        Assert.Equal(AnotherTaskExit, await StartAnotherTaskAsync(harness));
        Assert.Equal(done, Snapshot(harness));
    }

    // ---- 10. conflicts ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_destination_edited_by_someone_else_stops_recovery_names_the_file_and_is_never_overwritten()
    {
        var clean = await CleanResultAsync();
        using var harness = SeededHarness();
        var (runId, gate) = await SeveralAtAcceptAsync(harness);
        harness.Finalizer = CrashingAt(LocalSpecificationFinalizer.PromotedCheckpoint + DesignPath);
        await CrashDuringAcceptAsync(harness, runId, gate);
        var original = Read(harness, OtherSpecPath);
        harness.Write(OtherSpecPath, "# someone else's version\n");
        var stopped = Snapshot(harness);

        var exit = await StartAnotherTaskAsync(harness);

        Assert.Equal(ExitCodes.UsageOrConfiguration, exit);
        var error = harness.Error.ToString();
        Assert.Contains("Automatic recovery stopped", error);
        Assert.Contains(OtherSpecPath, error);
        Assert.Contains("holds neither the accepted specification nor the one it replaces", error);
        Assert.Contains($"Owner: {runId}", error);
        Assert.Equal(stopped, Snapshot(harness));    // no rollback, no overwrite, no further promotion
        Assert.Equal("# someone else's version\n", Read(harness, OtherSpecPath).Replace("\r\n", "\n"));
        Assert.NotNull(PendingOf(harness));

        // the cockpit and status say that a person is needed and where
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains("Automatic recovery stopped and needs you", harness.Out.ToString());
        Assert.Contains($"Conflicting file: {OtherSpecPath}", harness.Out.ToString());
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));
        using (var document = JsonDocument.Parse(harness.Out.ToString()))
        {
            var recovery = document.RootElement.GetProperty("operational").GetProperty("finalizationRecovery");

            Assert.True(recovery.GetProperty("needsPerson").GetBoolean());
            Assert.Equal(OtherSpecPath, recovery.GetProperty("conflictPath").GetString());
        }

        // putting the file back is all it takes: the next start finishes the recovery
        harness.Write(OtherSpecPath, original);
        await StartAnotherTaskAsync(harness);

        await AssertRolledForwardAsync(harness, runId, clean);
    }
}
