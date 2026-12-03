using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Cli.Trust;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>
/// <c>aw run</c>: resolves the project, creates one durable run, and hands it to the existing <see cref="DirectPathRunner"/> through <see cref="RunExecutor"/>.
/// This class composes and reports; it contains no execution logic of its own (no turn loop, no verification, no completion rule). A run's acceptance requirement is
/// explicit (<c>--acceptance</c>, else the project's default) and persisted with the run: with none a verified run is completed by the controller (exit 0), with
/// <c>human</c> it ends AWAITING_HUMAN at the ACCEPT gate (exit 17) and only <c>aw accept</c> completes it.
/// <para>
/// Order matters: everything that can be refused is refused first (usage, configuration, prerequisites, a workspace Git cannot fingerprint, a
/// state root inside the repository), so a mistake never creates a run or starts an agent.
/// </para>
/// <para>
/// The command is two steps so that one definition serves both owners of a run: <see cref="PrepareAsync"/> (refuse, create, hold the run's lock) and the executor. The CLI
/// runs both; the controller prepares, then supervises the executor in the background.
/// </para>
/// </summary>
internal sealed class RunCommand(CliServices services)
{
    public async Task<int> ExecuteAsync(RunRequest request, CancellationToken cancellationToken)
    {
        using var stretch = await PrepareAsync(request, services.Out, cancellationToken).ConfigureAwait(false);

        // ---- 3. the existing direct path, over this run's own runtime, then the report ----------------------------------------
        return await new RunExecutor(services).ExecuteAsync(stretch.Execution, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Everything of <c>aw run</c> up to the agent starting: the refusals, the durable run, and the run's live lock, which the returned stretch holds until it is disposed.
    /// <paramref name="banner"/> receives the lines that describe the new run.
    /// </summary>
    public async Task<PreparedStretch> PrepareAsync(RunRequest request, TextWriter banner, CancellationToken cancellationToken)
    {
        var timing = new RunTiming();

        // ---- 1. refuse what can be refused before anything exists ---------------------------------------------------------
        var objective = ReadObjective(request);
        var project = ProjectResolver.Resolve(request.Workspace, services.CurrentDirectory);

        // The one place each of these is decided: the command line wins over the project's default. From here on it is the run's own semantics, persisted in its first
        // event; later configuration changes cannot reach it. The same holds for the execution settings, recorded beside it below.
        var strategy = request.Execution ?? project.Config.ExecutionStrategy;
        var strategySource = request.Execution is null ? "project default" : "--execution";

        // Every role the run starts with is bound to a profile that was named for it (by the request, else by the project's configuration). A role the task cannot do without
        // and nobody named a profile for is refused: another role's profile is never substituted.
        var selections = RoleBindingResolver.SelectForStart(
            project,
            request.Bindings ?? new Dictionary<RoleId, ProfileId>(),
            strategy,
            request.RequireReview,
            request.RequireProve);

        var store = new RunStore(RunStore.ResolveRoot(services.GetEnvironmentVariable, services.LocalApplicationData));
        if (RunStore.IsInside(store.Root, project.Workspace))
            throw new ConfigurationException($"The state root '{store.Root}' is inside the workspace '{project.Workspace}'. Run state must live outside the repository the agent edits; set {CliEnvironment.HomeVariable}.");

        // The project's commands run only once a person trusted them here. Asked before anything is started for the task and before it exists.
        services.CommandTrust.RequireForNewTask(project.Workspace, CommandPolicy.Of(project.Settings));

        // Only what the task cannot start without is asked whether it can be launched; any other selection is asked when a session of it is first wanted.
        var needed = selections.Where(s => s.IsRequired).Select(s => s.Binding).ToList();
        var unmet = services.RuntimeFactory.CheckPrerequisites([.. needed.Select(b => b.Profile.Harness).Distinct(StringComparer.Ordinal)]).Where(p => !p.IsMet).ToList();

        if (unmet.Count > 0)
            throw new ConfigurationException([.. unmet.Select(p => $"{p.Name}: {p.Problem}")]);

        // The task's identity reserves its own specification change from the start; nothing is created or looked at for it unless the task has a WHAT or a HOW stage,
        // which from the start only a requirement gives it.
        // An interrupted finalization of this workspace is completed first: a new task never starts from specifications that are not authoritative.
        try
        {
            await services.FinalizationFor(store).RecoverAsync(project.Workspace, cancellationToken).ConfigureAwait(false);
        }
        catch (GateRefusedException e)
        {
            throw new ConfigurationException(e.Message);
        }

        var runId = new TaskId(services.Ids.Next());
        var executionSettings = project.Settings with { Specification = SpecificationLayout.ForTask(runId) };
        var inForce = request.RequireWhat || request.RequireHow ? executionSettings.Specification : null;
        var baseline = await ContinuationPreflight.CaptureWorkspaceAsync(services, executionSettings.Workspace, inForce, cancellationToken).ConfigureAwait(false);

        // Checked now, before any state exists or any agent starts.
        foreach (var binding in needed)
            RoleBindingResolver.RequireLaunchable(binding, services.RuntimeFactory);

        var resolved = selections.Select(s => s.Binding).ToList();

        // The acceptance requirement is decided the same way as the execution strategy.
        var acceptance = request.Acceptance ?? project.Config.Acceptance;
        var acceptanceSource = request.Acceptance is null ? "project default" : "--acceptance";

        if (project.Checks.Count == 0 && acceptance != AcceptanceRequirement.HumanRequired)
            throw new ConfigurationException($"The project defines no verification check, so the controller cannot decide that the work is complete: this run needs the human's ACCEPT (acceptance '{AcceptancePolicy.Human}'). Define a check to allow completion without it.");

        // ---- 2. one durable run: state outside the repository, task and role binding in the event stream ----------------------
        // Recorded before any agent exists, and read back: the first stretch works from exactly what every later one will.
        var metadata = new RunMetadata(RunMetadata.CurrentVersion, runId.ToString(), project.Workspace, services.Clock.UtcNow, project.ConfigPath, project.ConfigSha256);
        store.Create(runId, metadata, executionSettings);
        var settings = store.ReadSettings(runId, store.ReadMetadata(runId).Metadata!);
        var definition = settings.ToDefinition(resolved);

        // Held until the stretch ends: while it is, the run's agent session (if one is waiting for a person) can still be answered natively.
        var liveLock = store.AcquireLiveLock(runId);

        try
        {
            var tasks = await store.OpenNewAsync(runId, cancellationToken).ConfigureAwait(false);
            var created = await tasks.CreateAsync(runId, objective, CompletionBoundary.WorkingTree, acceptance, cancellationToken, whatRequired: request.RequireWhat, howRequired: request.RequireHow, reviewRequired: request.RequireReview, proveRequired: request.RequireProve, strategy: strategy).ConfigureAwait(false);

            // The resolved bindings are part of the run's history from the first moment, each with the execution configuration it was resolved to: what the run launches, and what it
            // resumes with, never the project's configuration as it may be later.
            var snapshot = created.Snapshot;

            foreach (var binding in resolved)
                snapshot = (await tasks.BindRoleAsync(snapshot, binding.Role, binding.CoreProfile, binding.Execution, cancellationToken).ConfigureAwait(false)).Snapshot;

            banner.WriteLine($"Run: {runId}");
            banner.WriteLine($"Workspace: {project.Workspace}");

            banner.WriteLine($"Execution: {ExecutionStrategyWords.Describe(strategy)} ({strategySource})");

            foreach (var binding in resolved)
                banner.WriteLine($"{Label(binding.Role)} profile: {binding.Profile.Id} ({Describe(binding.Execution)}){Note(binding.Role, strategy)}");

            banner.WriteLine($"Acceptance: {AcceptancePolicy.Describe(acceptance)} ({acceptanceSource})");

            if (request.RequireWhat)
                banner.WriteLine("Required: WHAT approval (--require what): the agent must propose the WHAT and you must approve it before anything is implemented");

            if (request.RequireHow)
                banner.WriteLine($"Required: HOW approval (--require how): {(request.RequireWhat ? "after the WHAT is approved, " : string.Empty)}the agent must write its design and you must approve it before anything is implemented");

            if (request.RequireReview)
                banner.WriteLine($"Required: independent REVIEW (--require review): after verification passes, a fresh reviewer session ({resolved.First(b => b.Role.Id == DirectPathRoles.ReviewerRoleId).Profile.Id}) judges the implementation before the run completes");

            if (request.RequireProve)
                banner.WriteLine($"Required: formal PROVE (--require prove): the agent must submit a Proof Contract; after verification passes{(request.RequireReview ? " and the review passes" : string.Empty)}, a fresh prover session ({resolved.First(b => b.Role.Id == DirectPathRoles.ProverRoleId).Profile.Id}) proves it before the run completes");

            banner.WriteLine($"State: {Format.State(WorkflowState.Running)}");
            banner.WriteLine();

            return new PreparedStretch(new RunExecution(runId, settings, definition, tasks, store, baseline, request.Presence, RunStretch.Initial, timing), liveLock);
        }
        catch
        {
            liveLock.Dispose();

            throw;
        }
    }

    /// <summary>How a binding launches, in words: the harness, then the model and reasoning it asks for (or that it asks for none, so the harness's own setting applies).</summary>
    internal static string Describe(ExecutionConfiguration execution)
        => $"{execution.Harness}, model {execution.Model ?? "not set (harness default)"}, reasoning {execution.Reasoning ?? "not set (harness default)"}";

    private static string Label(Role role) => $"{char.ToUpperInvariant(role.Id.Value[0])}{role.Id.Value[1..]}";

    /// <summary>Says of a Worker's selection what a selection does not: whether a session will exist for it.</summary>
    private static string Note(Role role, ExecutionStrategy strategy)
    {
        if (role.Id != DirectPathRoles.WorkerRoleId)
            return string.Empty;

        return strategy.DelegationOrigin() is null ? "; not used, this task never delegates" : "; starts only if execution is delegated";
    }

    private string ReadObjective(RunRequest request)
    {
        if (request.TaskFile is null)
            return request.TaskText!.Trim();

        var path = Path.GetFullPath(request.TaskFile, services.CurrentDirectory);

        if (!File.Exists(path))
            throw new UsageException($"The task file '{path}' does not exist.");

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UsageException($"The task file '{path}' could not be read: {e.Message}");
        }

        return string.IsNullOrWhiteSpace(text) ? throw new UsageException($"The task file '{path}' is empty.") : text.Trim();
    }
}
