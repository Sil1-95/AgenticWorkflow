using System.Text;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>
/// <c>aw spec show</c>: reads the WHAT a run offered for approval. What a gate is about is shown from the run's preserved copies, byte for byte what was offered and
/// so what a decision on it was about; <c>--working</c> shows what the project files hold now instead. Either way it says whether the two still agree. Read-only:
/// it records nothing, decides nothing and writes nothing.
/// </summary>
internal sealed class SpecShowCommand(CliServices services)
{
    public async Task<int> ExecuteAsync(SpecShowRequest request, CancellationToken cancellationToken)
    {
        var runId = CommandLine.ParseRunId(request.RunId);
        var gateId = CommandLine.ParseGateId(request.Gate);
        var store = new RunStore(RunStore.ResolveRoot(services.GetEnvironmentVariable, services.LocalApplicationData));

        try
        {
            var task = await store.ReplayAsync(runId, cancellationToken).ConfigureAwait(false);
            var gate = Select(task, gateId);
            var recorded = gate.What!.Artifacts;
            var workspace = Workspace(store, runId);
            var selected = Selected(recorded, request);

            if (selected is null)
                await WriteSummaryAsync(task, gate, workspace, cancellationToken).ConfigureAwait(false);
            else if (request.Working)
                await WriteWorkingAsync(recorded, selected, workspace, request.All, cancellationToken).ConfigureAwait(false);
            else
                await WriteOfferedAsync(new RunWhatSnapshotStore(store), runId, selected, request.All, cancellationToken).ConfigureAwait(false);

            return ExitCodes.Success;
        }
        catch (WhatSnapshotUnavailableException e)
        {
            services.Error.WriteLine($"PRESERVED COPY UNAVAILABLE: {e.Message}.");
            services.Error.WriteLine("Nothing is shown in its place; 'aw spec show <run-id> --all --working' reads what the project holds now, which may differ from what was offered.");

            return ExitCodes.RunStateUnreadable;
        }
        catch (RunStateException e)
        {
            return GateCommandErrors.Report(services, "SPEC", e);
        }
    }

    /// <summary>The named WHAT gate; else the one awaiting a decision, else the approved one, else the latest.</summary>
    private static Gate Select(WorkflowTask task, GateId? gateId)
    {
        if (gateId is { } named)
        {
            return task.Gates.FirstOrDefault(g => g.Id == named && g.What is not null)
                   ?? throw new UsageException($"The run has no WHAT gate {named}; 'aw status {task.Id}' lists its gates.");
        }

        return task.PendingGate is { Type: GateType.What } pending
            ? pending
            : task.LatestWhatGate ?? throw new UsageException($"The run has proposed no WHAT, so it has no specification to show; 'aw status {task.Id}' shows where it stands.");
    }

    /// <summary>The files whose content was asked for, or null when only the description was.</summary>
    private static IReadOnlyList<WhatArtifact>? Selected(WhatArtifactSet recorded, SpecShowRequest request)
    {
        if (request.All)
            return recorded.Artifacts;

        if (request.Artifact is not { } path)
            return null;

        var normalized = path.Replace('\\', '/');

        return recorded.Find(normalized) is { } artifact
            ? [artifact]
            : throw new UsageException($"'{path}' is not a file of that WHAT; it holds: {string.Join(", ", recorded.Artifacts.Select(a => a.Path))}.");
    }

    private static string Workspace(RunStore store, TaskId runId)
    {
        var (metadata, problem) = store.ReadMetadata(runId);

        return metadata?.Workspace ?? throw new RunStateException(RunStateProblem.Unreadable, $"The run's workspace is unknown ({problem}).");
    }

    private async Task WriteSummaryAsync(WorkflowTask task, Gate gate, string workspace, CancellationToken cancellationToken)
    {
        var recorded = gate.What!.Artifacts;
        var currency = await WhatCurrency.ObserveAsync(services.SpecificationDocuments, workspace, recorded, cancellationToken).ConfigureAwait(false);
        var text = new StringBuilder();

        text.AppendLine($"Run: {task.Id}");
        text.AppendLine($"Gate: {gate.Id}: {Describe(task, gate)}");
        text.AppendLine($"Identity: {recorded.Identity}");
        text.AppendLine(currency.Status switch
        {
            WhatCurrencyStatus.Current => "Project files: match this WHAT",
            WhatCurrencyStatus.Drifted => $"Project files: DIFFER from this WHAT: {Format.Bounded(currency.Describe(), 400)}",
            _ => $"Project files: not checked ({Format.Bounded(currency.Describe(), 400)})",
        });
        text.AppendLine();
        RunReportRenderer.AppendWhat(text, task, gate, indent: string.Empty);

        services.Out.Write(text.ToString());
    }

    /// <summary>
    /// The preserved copies. Every one asked for is read, and checked against its digest, before anything is written, so a damaged copy never leaves half an answer.
    /// </summary>
    private async Task WriteOfferedAsync(IWhatSnapshotStore snapshots, TaskId runId, IReadOnlyList<WhatArtifact> selected, bool headed, CancellationToken cancellationToken)
    {
        var contents = new List<(string Path, string Text)>();

        foreach (var artifact in selected)
            contents.Add((artifact.Path, Decode(await snapshots.ReadAsync(runId, artifact.BytesDigest, cancellationToken).ConfigureAwait(false))));

        Write(contents, headed);
    }

    private async Task WriteWorkingAsync(WhatArtifactSet recorded, IReadOnlyList<WhatArtifact> selected, string workspace, bool headed, CancellationToken cancellationToken)
    {
        IReadOnlyList<SpecificationDocument> documents;

        try
        {
            documents = await services.SpecificationDocuments.ReadDocumentsAsync(workspace, SpecificationLayout.For(recorded.Change), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new UsageException($"The project's specification files cannot be read: {e.Message}");
        }

        var contents = new List<(string Path, string Text)>();

        foreach (var artifact in selected)
        {
            var document = documents.FirstOrDefault(d => SpecificationLayout.PathComparer.Equals(d.Path, artifact.Path))
                           ?? throw new UsageException($"'{artifact.Path}' is not in the project now.");

            contents.Add((artifact.Path, Decode(document.Bytes.Span)));
        }

        Write(contents, headed);
    }

    /// <summary>One file is written as it is, so it can be redirected; several are each written under their path.</summary>
    private void Write(IReadOnlyList<(string Path, string Text)> contents, bool headed)
    {
        foreach (var (path, content) in contents)
        {
            if (!headed)
            {
                services.Out.Write(content);
                continue;
            }

            services.Out.WriteLine($"===== {Format.Printable(path)} =====");
            services.Out.Write(content);

            if (!content.EndsWith('\n'))
                services.Out.WriteLine();
        }
    }

    /// <summary>
    /// The text of a file: without a byte order mark, with its line breaks and tabs as they are and every other control character (a terminal escape sequence an
    /// agent could have written) shown as <c>?</c>.
    /// </summary>
    private static string Decode(ReadOnlySpan<byte> content)
    {
        var text = Encoding.UTF8.GetString(content.StartsWith(Encoding.UTF8.Preamble) ? content[Encoding.UTF8.Preamble.Length..] : content);

        return new string(text.Select(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t') ? '?' : c).ToArray());
    }

    private static string Describe(WorkflowTask task, Gate gate)
    {
        if (task.PendingGate?.Id == gate.Id)
            return task.IsCurrent(gate) ? "awaiting your decision" : "STALE; it was proposed under an earlier semantic revision and cannot be approved";

        return task.StatusOf(gate) switch
        {
            GateStatus.Approved => "approved",
            GateStatus.Invalidated => $"approved earlier, no longer current: {Format.Bounded(task.InvalidationOf(gate)!.Reason, 200)}",
            GateStatus.ChangesRequested => "changes were requested; not approved",
            var other => $"{other.ToString().ToLowerInvariant()}; not approved",
        };
    }
}
