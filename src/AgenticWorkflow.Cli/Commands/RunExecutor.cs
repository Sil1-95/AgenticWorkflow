using System.Diagnostics;
using AgenticWorkflow.Application;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Cli.Trust;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>
/// Which stretch of a run is being driven: the first, the one after human input (the human requested changes, or answered the agent's question), or a retry of
/// that one after a runtime failure (<c>aw continue</c>).
/// </summary>
internal enum RunStretch
{
    Initial,
    AfterHumanInput,
    RecoveredContinuation,

    /// <summary>A retry of the evidence-required block of an inconclusive proof: the condition it needed is said to be available, so a fresh prover re-proves the same candidate.</summary>
    ReprovedInconclusive,
}

/// <summary>
/// What one agent-driven stretch of a run needs: a durable run, its recorded settings and definition, which stretch it is, and the workspace state its scope is judged
/// against (<see cref="Baseline"/>: the state before the agent worked; for a retry, the one recorded when the changes were requested).
/// </summary>
internal sealed record RunExecution(
    TaskId RunId,
    RunSettings Settings,
    DirectTaskDefinition Definition,
    WorkflowTaskService Tasks,
    RunStore Store,
    ImplementationState Baseline,
    HumanPresence Presence,
    RunStretch Stretch,
    RunTiming Timing);

/// <summary>
/// A stretch of work that is ready to run: everything that could be refused was refused, any human decision it follows is durably recorded, and the run's live lock is held.
/// Disposing it releases the lock, so whoever holds one owns the run and nobody else can drive it. The CLI runs it in its own process; the controller adopts it and
/// runs it in the background.
/// </summary>
internal sealed class PreparedStretch(RunExecution execution, IDisposable liveLock) : IDisposable
{
    public RunExecution Execution { get; } = execution;

    public TaskId RunId => Execution.RunId;

    public void Dispose() => liveLock.Dispose();
}

/// <summary>
/// Drives one stretch of agent work over the existing <see cref="DirectPathRunner"/> and reports how it ended. Shared by <c>aw run</c> (the first stretch),
/// <c>aw request-changes</c> and <c>aw answer</c> (the stretch after a human asked for changes, or answered the agent's question) and <c>aw continue</c> (a retry of that stretch after a runtime failure): composition
/// and reporting only; there is no loop, verification or completion rule here.
/// </summary>
internal sealed class RunExecutor(CliServices services)
{
    public async Task<int> ExecuteAsync(RunExecution execution, CancellationToken cancellationToken)
    {
        var progress = new RunProgress(services.Out);
        var waitForHuman = PersonIsAttending(execution.Presence);
        var clock = Stopwatch.StartNew();
        DirectRunResult result;

        // The agent is started from what the run recorded when its roles were bound, not from the project's configuration as it is now.
        var bindings = RunBindings.From((await execution.Tasks.LoadAsync(execution.RunId, cancellationToken).ConfigureAwait(false)).Task);

        execution.Timing.SetupDone();

        // Every session, turn and check asks again: trust withdrawn while the task works stops it before the next one.
        var authorization = new TaskCommandAuthorization(services.CommandTrust, execution.Settings);

        // Disposed after the runtime, whatever happens: it removes the native-wait annotation and stops any desktop notification still in flight.
        await using (var interactions = new CliNativeInteractionObserver(execution.RunId, progress, execution.Store, services.Clock, services.Notifier))
        await using (var host = services.RuntimeFactory.Create(execution.Settings, execution.RunId, bindings, execution.Store.ReadDisplay(execution.RunId).Record))
        {
            var runner = new DirectPathRunner(
                execution.Tasks,
                new TrustedAgentRuntime(new ProgressAgentRuntime(host.Runtime, progress, waitForHuman), authorization),
                services.Workspace,
                new TrustedVerificationRunner(new ProgressVerificationRunner(services.Verifier, progress), authorization),
                new DirectRunOptions { WaitForHuman = waitForHuman },
                host.Evidence,
                host.Conversations is { } conversations
                    ? new AgentConversationSupport(new TrustedConversationRuntime(new ProgressConversationRuntime(conversations, progress), authorization), new RunConversationStore(execution.Store, services.Clock))
                    {
                        WorkerStore = new RunConversationStore(execution.Store, services.Clock, RunConversationStore.WorkerFileName),
                    }
                    : null,
                host.Signals is { } signals
                    ? new AgentClarificationSupport(signals, new ContinuationBaselineSink(new ContinuationBaselineStore(execution.Store, services.Clock)), new RunSpecificationSnapshotStore(execution.Store), new RunUnjudgedTurnStore(execution.Store, services.Clock))
                    : null,
                interactions,
                host.Guard,
                host.TaskContext);

            result = execution.Stretch switch
            {
                RunStretch.Initial => await runner.RunAsync(execution.RunId, execution.Definition, cancellationToken).ConfigureAwait(false),
                RunStretch.AfterHumanInput => await runner.ContinueAfterHumanInputAsync(execution.RunId, execution.Definition, execution.Baseline, cancellationToken).ConfigureAwait(false),
                RunStretch.ReprovedInconclusive => await runner.RecoverHumanInputAsync(execution.RunId, execution.Definition, execution.Baseline, cancellationToken, reproveInconclusive: true).ConfigureAwait(false),
                _ => await runner.RecoverHumanInputAsync(execution.RunId, execution.Definition, execution.Baseline, cancellationToken).ConfigureAwait(false),
            };
        }

        clock.Stop();
        execution.Timing.RunDone();

        var interrupted = cancellationToken.IsCancellationRequested;
        var outcome = RunOutcomeClassifier.Classify(result, interrupted);
        var exitCode = ExitCodes.For(outcome);

        var changed = await ChangedPathsAsync(execution.Settings, result.Task?.Task, execution.Baseline).ConfigureAwait(false);

        services.Out.WriteLine();
        var review = result.Task?.Task is { PendingGate: { } pending } pendingTask && pending.Type is Core.Gates.GateType.What or Core.Gates.GateType.How
            ? await RunProposalReviewReader.TryReadAsync(execution.Store, result.Task.Task, pending, cancellationToken).ConfigureAwait(false)
            : null;

        services.Out.Write(RunReportRenderer.Render(new RunReport(outcome, result, execution.RunId, execution.Settings.Workspace, clock.Elapsed, changed, review)));

        TryRecordOutcome(execution.Store, execution.RunId, outcome, exitCode, result, clock.Elapsed);
        execution.Timing.ReportDone();

        if (services.GetEnvironmentVariable(CliEnvironment.TimingVariable) == "1")
            services.Error.WriteLine(execution.Timing.Describe());

        return exitCode;
    }

    /// <summary>
    /// Whether a person is expected to act in the agent's own session (its native permission prompt, through Herdr) while this run waits for it. aw never
    /// asks the question itself; this only decides whether the run waits for that person or stops with exit 15. Told so (<c>--interactive</c>), or attached
    /// to a terminal, a person is assumed; <c>--non-interactive</c> says nobody is. Unrelated to the ACCEPT gate, which is answered later, from any process.
    /// </summary>
    private bool PersonIsAttending(HumanPresence presence)
        => presence == HumanPresence.Interactive || (presence == HumanPresence.Auto && services.IsTerminal);

    /// <summary>
    /// The paths this stretch changed: the difference between the working tree before and after, including the task's specification files, where they are in force,
    /// even if the project ignores them. Best effort; it never fails the run.
    /// </summary>
    private async Task<IReadOnlyList<string>> ChangedPathsAsync(RunSettings settings, WorkflowTask? task, ImplementationState baseline)
    {
        try
        {
            var layout = task is null ? null : settings.Specification?.InForceFor(task);
            var after = await ContinuationPreflight.CaptureWorkspaceAsync(services, settings.Workspace, layout, CancellationToken.None).ConfigureAwait(false);

            return [.. WorkspaceChanges.Between(baseline, after).Where(path => path != WorkspaceChanges.RepositoryHistory)];
        }
        catch (Exception e) when (e is ConfigurationException or IOException)
        {
            return [];
        }
    }

    /// <summary>The outcome file only annotates the run for <c>aw status</c>; failing to write it must not change what the run reports.</summary>
    private void TryRecordOutcome(RunStore store, TaskId runId, RunOutcome outcome, int exitCode, DirectRunResult result, TimeSpan elapsed)
    {
        try
        {
            store.WriteOutcome(
                runId,
                new RunOutcomeRecord(RunOutcomeRecord.CurrentVersion, outcome.ToString(), exitCode, result.Reason, services.Clock.UtcNow, Math.Round(elapsed.TotalSeconds, 1))
                {
                    Continuation = RunReportRenderer.DescribeContinuation(result.Continuation),
                });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            services.Error.WriteLine($"warning: the run outcome could not be recorded ({services.Describe(e)}).");
        }
    }
}

/// <summary>Where the process's own time went, for the optional timing diagnostic (<c>AGENTICWORKFLOW_TIMING=1</c>).</summary>
internal sealed class RunTiming
{
    private readonly DateTime _begunAt = DateTime.UtcNow;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _setup;
    private TimeSpan _run;
    private TimeSpan _report;

    public void SetupDone() => _setup = _clock.Elapsed;

    public void RunDone() => _run = _clock.Elapsed - _setup;

    public void ReportDone() => _report = _clock.Elapsed - _setup - _run;

    public string Describe()
    {
        using var self = Process.GetCurrentProcess();
        var startup = _begunAt - self.StartTime.ToUniversalTime();

        return $"timing: process start to command {Format.Duration(startup)}, setup {Format.Duration(_setup)}, run {Format.Duration(_run)}, reporting {Format.Duration(_report)}";
    }
}
