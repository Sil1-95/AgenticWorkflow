using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Persistence.Sqlite;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>
/// <c>aw bind &lt;run-id&gt; --role &lt;role&gt; --profile &lt;profile&gt;</c>: binds a role of one task to a profile the project defines, and records the execution configuration the profile resolves to now.
/// It adds a binding the task lacks, or replaces one while that role never materialized (<see cref="WorkflowTask.HasMaterialized"/>); once it has, the binding is immutable.
/// It is a person's decision, recorded as one: it never chooses a profile, changes only this task and only the named role, and starts nothing (the person continues the run
/// afterwards with <c>aw continue</c>). A role that already has exactly this binding is left as it is.
/// </summary>
internal sealed class BindCommand(CliServices services)
{
    public async Task<int> ExecuteAsync(BindRequest request, CancellationToken cancellationToken)
    {
        var runId = CommandLine.ParseRunId(request.RunId);

        try
        {
            var recorded = await RecordAsync(runId, request.Role, request.Profile, cancellationToken).ConfigureAwait(false);

            services.Out.WriteLine($"Run: {runId}");
            var described = $"profile '{request.Profile}' ({RunCommand.Describe(recorded.Binding.Execution)})";
            var replaced = recorded.Replaced is { } previous ? $", replacing profile '{previous.Profile.Id}' ({RunCommand.Describe(previous.Execution)}) for this task only" : string.Empty;

            services.Out.WriteLine(recorded.Changed
                ? $"Role '{request.Role}' is now bound to {described}{replaced}. Nothing was started; continue the run with 'aw continue {runId}'."
                : $"Role '{request.Role}' was already bound to {described}. Nothing was changed.");

            return ExitCodes.Success;
        }
        catch (BindingRefusedException e)
        {
            services.Error.WriteLine($"BINDING REFUSED ({e.Code}): {e.Message}");
            services.Error.WriteLine("Nothing was recorded.");

            return e.Code is ControllerErrorCodes.AlreadyBound ? ExitCodes.GateDecisionRefused : ExitCodes.UsageOrConfiguration;
        }
        catch (RunStateException e)
        {
            services.Error.WriteLine($"{(e.Problem == RunStateProblem.NotFound ? "RUN NOT FOUND" : "RUN STATE UNREADABLE")}: {e.Message}");

            return e.Problem == RunStateProblem.NotFound ? ExitCodes.RunNotFound : ExitCodes.RunStateUnreadable;
        }
        catch (Exception e) when (e is EventStoreException or DomainException or Microsoft.Data.Sqlite.SqliteException)
        {
            services.Error.WriteLine($"RUN STATE UNREADABLE: {e.Message}");
            services.Error.WriteLine("Nothing was repaired or guessed; the run's files were left untouched.");

            return ExitCodes.RunStateUnreadable;
        }
    }

    /// <summary>
    /// Resolves <paramref name="profile"/> against the run's project as it is configured now (refusing what the harness cannot honour), then records the binding or its replacement,
    /// holding the run's lock so that nobody is working on it meanwhile: no agent of the run exists while its roles change. Throws <see cref="BindingRefusedException"/> or
    /// <see cref="UsageException"/>; nothing was recorded then.
    /// </summary>
    public async Task<BindOutcome> RecordAsync(TaskId runId, RoleId roleId, ProfileId profile, CancellationToken cancellationToken)
    {
        var store = new RunStore(RunStore.ResolveRoot(services.GetEnvironmentVariable, services.LocalApplicationData));
        var tasks = await store.OpenExistingAsync(runId, cancellationToken).ConfigureAwait(false);

        var role = BindableRoles.Find(roleId.Value) ?? throw new BindingRefusedException(ControllerErrorCodes.InvalidArgument, $"Role '{roleId}' cannot be bound (known: {string.Join(", ", BindableRoles.All)}).");

        using var liveLock = TryAcquireLiveLock(store, runId);

        var snapshot = await tasks.FindAsync(runId, cancellationToken).ConfigureAwait(false)
                       ?? throw new RunStateException(RunStateProblem.Unreadable, $"The run's event stream holds no history for '{runId}'.");

        if (snapshot.Task.IsTerminal)
            throw new UsageException($"Run {runId} is {Format.State(snapshot.Task.WorkflowState)}; a finished run's roles are not bound.");

        // The one thing a person's later choice is made among: the profiles the project defines now. The run's execution settings are its own and are not read or changed.
        var resolved = RoleBindingResolver.Named(CurrentProject(store, runId), role, profile);

        var existing = snapshot.Task.RoleBindings.GetValueOrDefault(roleId);
        var unchanged = existing is not null && existing.Profile.Id == profile && existing.Execution == resolved.Execution;

        // Said before asking whether the new profile could be launched: no profile could take this role's place.
        if (existing is not null && !unchanged && snapshot.Task.HasMaterialized(roleId))
        {
            throw new BindingRefusedException(
                ControllerErrorCodes.AlreadyBound,
                $"Role '{roleId}' has already materialized for this task and its binding is immutable. It stays bound to profile '{existing.Profile.Id}' ({RunCommand.Describe(existing.Execution)}).");
        }

        RoleBindingResolver.RequireLaunchable(resolved, services.RuntimeFactory);

        if (unchanged)
            return new BindOutcome(resolved, Changed: false);

        if (existing is null)
            await tasks.BindRoleAsync(snapshot, role, resolved.CoreProfile, resolved.Execution, cancellationToken).ConfigureAwait(false);
        else
            await tasks.RebindRoleAsync(snapshot, role, resolved.CoreProfile, BindingChangeOrigin.Human, resolved.Execution, cancellationToken).ConfigureAwait(false);

        return new BindOutcome(resolved, Changed: true, existing);
    }

    private ResolvedProject CurrentProject(RunStore store, TaskId runId)
    {
        var (metadata, metadataProblem) = store.ReadMetadata(runId);

        return metadata is null
            ? throw new ConfigurationException($"The run's metadata is unavailable ({metadataProblem}), so its project's profiles cannot be found.")
            : ProjectResolver.Resolve(metadata.Workspace, services.CurrentDirectory);
    }

    private static IDisposable TryAcquireLiveLock(RunStore store, TaskId runId)
    {
        try
        {
            return store.AcquireLiveLock(runId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UsageException("This run is still live in another process; bind the role when it has stopped.");
        }
    }
}

/// <summary>
/// The result of a binding: the resolved role and profile, whether this call recorded it (false when the role already had exactly this binding) and the binding it
/// replaced, if it replaced one.
/// </summary>
internal sealed record BindOutcome(ResolvedRoleBinding Binding, bool Changed, RoleBinding? Replaced = null);
