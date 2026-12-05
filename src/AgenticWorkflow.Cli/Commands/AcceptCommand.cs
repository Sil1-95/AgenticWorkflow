using System.Text;
using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>
/// <c>aw accept &lt;run-id&gt; [--gate &lt;gate-id&gt;]</c>: the person's explicit ACCEPT of the run's workflow-owned gate. It works from a fresh process, long after the
/// run's process and its agent session ended: it needs only the durable event stream and the working tree. It makes no model call and starts no agent.
/// The decision is the command itself; no text is read as approval. Completion is recorded by the controller (Core) in the same atomic append as the
/// acceptance, and only if the gate is the open one, still current, and the working tree is still exactly the state the gate describes.
/// </summary>
internal sealed class AcceptCommand(CliServices services)
{
    public async Task<int> ExecuteAsync(AcceptRequest request, CancellationToken cancellationToken)
    {
        var runId = CommandLine.ParseRunId(request.RunId);
        var gateId = CommandLine.ParseGateId(request.Gate);

        GateOutcome outcome;

        try
        {
            outcome = await RecordAsync(runId, gateId, cancellationToken, request.Finalization).ConfigureAwait(false);
        }
        catch (Exception e) when (GateCommandErrors.Handles(e))
        {
            return GateCommandErrors.Report(services, "ACCEPT", e);
        }

        // From here on the ACCEPT is recorded: whatever fails, nothing may say or suggest otherwise.
        try
        {
            return Report(runId, outcome);
        }
        catch (Exception e)
        {
            services.Error.WriteLine($"Your ACCEPT is recorded and stands. An unexpected failure occurred while reporting it ({e.GetType().Name}: {e.Message}).");
            services.Error.WriteLine($"'aw status {runId}' shows where the run stands.");

            return outcome.Unfinished is null ? ExitCodes.InternalError : ExitCodes.AcceptedNotCompleted;
        }
    }

    /// <summary>Tells how a recorded ACCEPT ended.</summary>
    private int Report(AgenticWorkflow.Core.Identity.TaskId runId, GateOutcome outcome)
    {
        if (outcome.Unfinished is { } unfinished)
        {
            // This process ends with the command, so nothing is promised that only a running controller does.
            services.Out.Write(FinalizationText.AcceptedNotCompleted(runId.ToString(), unfinished, answeredByController: false));

            return ExitCodes.AcceptedNotCompleted;
        }

        var task = outcome.Change.Task;
        var implementation = task.ImplementationRevisions.First(r => r.Id == outcome.Gate.ImplementationRevisionId);

        var verification = task.Verifications.First(v => v.Id == outcome.Gate.VerificationRunId);

        services.Out.WriteLine("COMPLETED");
        services.Out.WriteLine();
        var noChange = task.NoChangeFor(implementation.Id);

        services.Out.WriteLine(verification.Outcome == VerificationOutcome.Unavailable
            ? "You accepted a result the controller could not verify (the project defines no check). No agent or model was involved."
            : noChange is null
                ? "You accepted the verified result. No agent or model was involved."
                : "You accepted the conclusion that no project change is required; nothing was implemented. No agent or model was involved.");
        services.Out.WriteLine($"Run: {runId}");
        services.Out.WriteLine($"State: {Format.State(task.WorkflowState)}");
        services.Out.WriteLine($"Accepted gate: {outcome.Gate.Id}");
        services.Out.WriteLine($"Implementation: {(noChange is null ? Format.ShortFingerprint(implementation.Fingerprint.Value) : RunReportRenderer.NoImplementation(implementation))}");

        if (noChange is not null)
        {
            var section = new StringBuilder();
            NoChangeSection.Append(section, task, noChange, current: true);
            services.Out.Write(section.ToString());
        }

        services.Out.WriteLine($"Verification: {verification.Outcome.ToString().ToUpperInvariant()}");

        if (outcome.Finalization is { } finalization)
            services.Out.Write(FinalizationText.Result(finalization));

        return ExitCodes.Success;
    }

    /// <summary>
    /// Accepts the run's gate and records the outcome. Throws the refusals of <see cref="GateCommandErrors"/>; nothing was recorded when it does. Once the ACCEPT is
    /// recorded it returns, with <see cref="GateOutcome.Unfinished"/> set when the finalization did not finish. Starts no agent and makes no
    /// model call, so it needs no run lock: the acceptance is one atomic append that is refused unless the gate is still the open, current one.
    /// </summary>
    /// <param name="expectedFinalization">The fingerprint of the finalization preview the person was shown; the acceptance is refused unless it still is what accepting would do.</param>
    public async Task<GateOutcome> RecordAsync(
        AgenticWorkflow.Core.Identity.TaskId runId,
        AgenticWorkflow.Core.Identity.GateId? gateId,
        CancellationToken cancellationToken,
        string? expectedFinalization = null)
    {
        var store = new RunStore(RunStore.ResolveRoot(services.GetEnvironmentVariable, services.LocalApplicationData));
        var tasks = await store.OpenExistingAsync(runId, cancellationToken).ConfigureAwait(false);

        // Finalizing a change moves files, so one process at a time does it: the run's lock, which is held by whoever works on the run. A task without a specification change
        // moves nothing, and needs none.
        using var liveLock = FinalizationPlanner.ChangeOf((await tasks.LoadAsync(runId, cancellationToken).ConfigureAwait(false)).Task) is null
            ? null
            : TryAcquireLiveLock(store, runId);

        // The workspace is a descriptive fact from the run's metadata. Without it the working tree cannot be confirmed, so nothing can be accepted.
        var (metadata, metadataProblem) = store.ReadMetadata(runId);
        if (metadata is null)
        {
            throw new GateRefusedException(
                GateRefusal.WorkspaceUnavailable,
                $"The run's workspace is unknown ({metadataProblem}), so the working tree cannot be confirmed to be the state the gate describes.");
        }

        var outcome = await new AcceptGateService(tasks, services.Workspace, services.FinalizationFor(store))
            .AcceptAsync(runId, gateId, metadata.Workspace, cancellationToken, expectedFinalization)
            .ConfigureAwait(false);

        if (outcome.Unfinished is null)
            TryRecordOutcome(store, runId);

        return outcome;
    }

    private static IDisposable TryAcquireLiveLock(RunStore store, AgenticWorkflow.Core.Identity.TaskId runId)
    {
        try
        {
            return store.AcquireLiveLock(runId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GateRefusedException(GateRefusal.StateMoved, "The run is in use by another process, so its change cannot be finalized now. Nothing was recorded; try again when it has finished.");
        }
    }

    private void TryRecordOutcome(RunStore store, AgenticWorkflow.Core.Identity.TaskId runId)
    {
        try
        {
            store.WriteOutcome(runId, new RunOutcomeRecord(
                RunOutcomeRecord.CurrentVersion,
                nameof(RunOutcome.Completed),
                ExitCodes.Success,
                "accepted: the human accepted the result with 'aw accept'",
                services.Clock.UtcNow,
                0));
        }
        catch (Exception e)
        {
            // A note about the run, written after the decision stands: no failure of it may become the decision's.
            services.Error.WriteLine($"warning: the run outcome could not be recorded ({services.Describe(e)}).");
        }
    }
}
