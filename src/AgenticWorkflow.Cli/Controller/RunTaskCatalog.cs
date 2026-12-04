using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Cli.Controller;

/// <summary>
/// What the controller knows about tasks: the runs in the state root, read through the same replay and projection as <c>aw status --json</c>. It only reads. A run is
/// opened read-only for the moment it is read; nothing is cached, so what a client sees is always the run's durable state, and nothing here can take a run's lock or
/// append to its stream.
/// </summary>
internal sealed class RunTaskCatalog(CliServices services, RunStore store) : ITaskCatalog
{
    private readonly RunReadModelReader _reader = new(services, store);

    public async Task<TaskListing> ListAsync(int limit, string? workspace, CancellationToken cancellationToken)
    {
        var all = store.ListRunIds()
            .Select(id => (Id: id, Metadata: store.ReadMetadata(id).Metadata))
            .ToList();

        if (workspace is not null)
        {
            // Filtered before the limit: another project's newer tasks never push this one's out of its own list.
            var belongs = OfProject(workspace);
            all = [.. all.Where(run => run.Metadata is { } metadata && belongs(metadata.Workspace))];
        }

        var recent = all
            .OrderByDescending(run => run.Metadata?.CreatedAt ?? DateTimeOffset.MinValue)
            .ThenByDescending(run => run.Id.ToString(), StringComparer.Ordinal)
            .Take(limit)
            .ToList();

        var summaries = new List<TaskSummary>(recent.Count);

        foreach (var (id, metadata) in recent)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var model = await _reader.ReadAsync(id, cancellationToken).ConfigureAwait(false);

                summaries.Add(TaskSummary.From(model, metadata?.Workspace));
            }
            catch (RunStateException e)
            {
                summaries.Add(TaskSummary.Unreadable(id.Value, e.Message, metadata?.CreatedAt, metadata?.Workspace));
            }
        }

        var unlisted = workspace is null ? null : await UnlistedRecoveryAsync(workspace, summaries, cancellationToken).ConfigureAwait(false);

        return new TaskListing(all.Count, summaries, unlisted);
    }

    /// <summary>
    /// A recovery of the project that needs a person and that no listed task says: its record cannot be read, or the run that owns it is not among the listed ones or
    /// cannot be read itself.
    /// </summary>
    private async Task<RecoveryAttention?> UnlistedRecoveryAsync(string workspace, IReadOnlyList<TaskSummary> listed, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(workspace))
            return null;

        var recovery = await new RunFinalizationReader(services, store).ReadRecoveryAsync(workspace, task: null, cancellationToken).ConfigureAwait(false);

        return recovery is { NeedsPerson: true } && !listed.Any(s => s.RecoveryConflict?.Owner == recovery.Owner)
            ? new RecoveryAttention(recovery.Owner, recovery.ConflictPath)
            : null;
    }

    /// <summary>Whether a recorded workspace is the project <paramref name="workspace"/> is, asking the file system once for each directory named.</summary>
    private static Func<string, bool> OfProject(string workspace)
    {
        var project = WorkspaceIdentity.Of(workspace);
        var known = new Dictionary<string, bool>(StringComparer.Ordinal);

        return recorded =>
        {
            if (!known.TryGetValue(recorded, out var same))
                known[recorded] = same = Path.IsPathFullyQualified(recorded) && WorkspaceIdentity.Of(recorded) == project;

            return same;
        };
    }

    public async Task<TaskReadOutcome> ReadAsync(TaskId taskId, CancellationToken cancellationToken)
    {
        try
        {
            return TaskReadOutcome.Found(await _reader.ReadAsync(taskId, cancellationToken).ConfigureAwait(false));
        }
        catch (RunStateException e)
        {
            return TaskReadOutcome.Failed(
                e.Problem == RunStateProblem.NotFound ? ControllerErrorCodes.NotFound : ControllerErrorCodes.StateUnreadable,
                e.Message);
        }
    }
}
