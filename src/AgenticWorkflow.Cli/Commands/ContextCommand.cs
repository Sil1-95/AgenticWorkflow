using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>
/// <c>aw context</c>: the durable context of a run's task, as the run's agents read it (<see cref="TaskContextView"/>): where it stands and the task as given, every
/// change of its meaning since, or its current work, whole or in the pages the agents read (<see cref="TaskContextPages"/>). Projected from the run's history and,
/// for the work, its recorded settings; complete in whatever state the run is. Read-only: nothing is recorded or decided.
/// </summary>
internal sealed class ContextCommand(CliServices services)
{
    public async Task<int> ExecuteAsync(ContextRequest request, CancellationToken cancellationToken)
    {
        var store = new RunStore(RunStore.ResolveRoot(services.GetEnvironmentVariable, services.LocalApplicationData));

        try
        {
            var view = await ReadAsync(store, CommandLine.ParseRunId(request.RunId), request, cancellationToken).ConfigureAwait(false);

            if (request.Page)
                Write(view, request, TaskContextPages.Read(view, request.Section, request.Cursor));
            else if (request.Json)
                services.Out.Write(TaskReadModelJson.Serialize(view));
            else
                services.Out.WriteLine(Readable(Whole(view, request)));

            return ExitCodes.Success;
        }
        catch (ArgumentException e) when (request.Page)
        {
            if (request.Json)
                services.Out.Write(TaskReadModelJson.Serialize(new TaskReadFailure(TaskReadFailureCodes.InvalidCursor, e.Message)));
            else
                services.Error.WriteLine(e.Message);

            return ExitCodes.UsageOrConfiguration;
        }
        catch (UsageException e) when (request.Json)
        {
            services.Out.Write(TaskReadModelJson.Serialize(new TaskReadFailure(TaskReadFailureCodes.InvalidTaskId, e.Message)));

            return ExitCodes.UsageOrConfiguration;
        }
        catch (RunStateException e) when (request.Json)
        {
            services.Out.Write(TaskReadModelJson.Serialize(new TaskReadFailure(
                e.Problem == RunStateProblem.NotFound ? TaskReadFailureCodes.NotFound : TaskReadFailureCodes.StateUnreadable,
                e.Message)));

            return e.Problem == RunStateProblem.NotFound ? ExitCodes.RunNotFound : ExitCodes.RunStateUnreadable;
        }
        catch (RunStateException e)
        {
            return GateCommandErrors.Report(services, "CONTEXT", e);
        }
    }

    /// <summary>
    /// The task context, with its current work only where that is asked for: the task's meaning stays readable for a run whose recorded settings cannot be used.
    /// </summary>
    private static async Task<TaskContextView> ReadAsync(RunStore store, TaskId runId, ContextRequest request, CancellationToken cancellationToken)
    {
        var task = await store.ReplayAsync(runId, cancellationToken).ConfigureAwait(false);
        var work = request.Section == TaskContextPages.WorkSection || (request.Json && !request.Page);

        if (!work)
            return TaskContextProjector.Project(task);

        var (metadata, problem) = store.ReadMetadata(runId);

        var settings = metadata is null
            ? throw RunStore.UnusableSettings(runId, problem!)
            : store.ReadSettings(runId, metadata);

        return TaskContextProjector.Project(task, settings.ToDefinition(task));
    }

    private void Write(TaskContextView view, ContextRequest request, TaskContextPage page)
    {
        if (!request.Json)
        {
            services.Out.WriteLine(Readable(page.Text));
            return;
        }

        services.Out.Write(TaskReadModelJson.Serialize(new TaskContextPageView
        {
            SchemaVersion = TaskContextView.CurrentSchemaVersion,
            TaskId = view.TaskId,
            View = request.Section,
            SemanticRevision = view.SemanticRevision.Ordinal,
            Text = page.Text,
            NextCursor = page.NextCursor,
        }));
    }

    private static string Whole(TaskContextView view, ContextRequest request)
        => request.Section switch
        {
            TaskContextPages.HistorySection => TaskContextText.History(view, request.After),
            TaskContextPages.WorkSection => TaskContextText.Work(view),
            _ => Current(view),
        };

    private static string Current(TaskContextView view)
    {
        var text = $"{TaskContextText.Current(view)}{Environment.NewLine}{Environment.NewLine}";

        if (view.History.Count > 0)
            text += $"Read the changes: aw context {view.TaskId} --history{Environment.NewLine}";

        return $"{text}Read the current work: aw context {view.TaskId} --work";
    }

    /// <summary>Recorded words keep their line breaks and tabs; every other control character (a terminal escape sequence an agent could have written) is shown as <c>?</c>.</summary>
    private static string Readable(string text)
        => new(text.Select(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t') ? '?' : c).ToArray());
}
