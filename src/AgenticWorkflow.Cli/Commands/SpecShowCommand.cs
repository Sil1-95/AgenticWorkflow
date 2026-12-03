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
/// <c>aw spec show</c>: reads the WHAT or HOW a run offered for approval. What a gate is about is shown from the run's preserved copies, byte for byte what was offered and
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
            var workspace = Workspace(store, runId);
            var selected = Selected(gate, request);

            if (request.Changes)
                await WriteChangesAsync(store, task, gate, cancellationToken).ConfigureAwait(false);
            else if (selected is null)
                await WriteSummaryAsync(store, task, gate, workspace, cancellationToken).ConfigureAwait(false);
            else if (request.Working)
                await WriteWorkingAsync(ChangeOf(gate), selected, workspace, request.All, cancellationToken).ConfigureAwait(false);
            else
                await WriteOfferedAsync(new RunSpecificationSnapshotStore(store), runId, selected, request.All, cancellationToken).ConfigureAwait(false);

            return ExitCodes.Success;
        }
        catch (SpecificationSnapshotUnavailableException e)
        {
            services.Error.WriteLine($"PRESERVED COPY UNAVAILABLE: {e.Message}.");
            services.Error.WriteLine("Nothing is shown in its place; 'aw spec show <run-id> --all --working' reads what the project holds now, which may differ from what was offered.");

            return ExitCodes.RunStateUnreadable;
        }
        catch (SpecificationAuthorityUnavailableException e)
        {
            services.Error.WriteLine(e.Message);

            return ExitCodes.RunStateUnreadable;
        }
        catch (RunStateException e)
        {
            return GateCommandErrors.Report(services, "SPEC", e);
        }
    }

    /// <summary>The named WHAT or HOW gate; else the one awaiting a decision, else the latest.</summary>
    private static Gate Select(WorkflowTask task, GateId? gateId)
    {
        if (gateId is { } named)
        {
            return task.Gates.FirstOrDefault(g => g.Id == named && NamesFiles(g))
                   ?? throw new UsageException($"The run has no WHAT or HOW gate {named}; 'aw status {task.Id}' lists its gates.");
        }

        return task.PendingGate is { } pending && NamesFiles(pending)
            ? pending
            : task.Gates.LastOrDefault(NamesFiles)
              ?? throw new UsageException($"The run has proposed no WHAT or HOW, so it has no specification to show; 'aw status {task.Id}' shows where it stands.");
    }

    private static bool NamesFiles(Gate gate) => gate.What is not null || gate.How is not null;

    /// <summary>The files a WHAT or HOW gate names, each with the digest of the bytes that were preserved.</summary>
    private static IReadOnlyList<OfferedFile> FilesOf(Gate gate)
        => gate.What is { } what
            ? [.. what.Artifacts.Artifacts.Select(a => new OfferedFile(a.Path, a.BytesDigest))]
            : [.. gate.How!.Artifacts.Artifacts.Select(a => new OfferedFile(a.Path, a.BytesDigest))];

    private static SpecificationChange ChangeOf(Gate gate) => gate.What?.Artifacts.Change ?? gate.How!.Artifacts.Change;

    private static string StageOf(Gate gate) => gate.What is null ? "HOW" : "WHAT";

    /// <summary>The files whose content was asked for, or null when only the description was.</summary>
    private static IReadOnlyList<OfferedFile>? Selected(Gate gate, SpecShowRequest request)
    {
        var offered = FilesOf(gate);

        if (request.All)
            return offered;

        if (request.Artifact is not { } path)
            return null;

        var normalized = path.Replace('\\', '/');

        return offered.FirstOrDefault(f => SpecificationLayout.PathComparer.Equals(f.Path, normalized)) is { } file
            ? [file]
            : throw new UsageException($"'{path}' is not a file of that {StageOf(gate)}; it holds: {string.Join(", ", offered.Select(f => f.Path))}.");
    }

    private static string Workspace(RunStore store, TaskId runId)
    {
        var (metadata, problem) = store.ReadMetadata(runId);

        return metadata?.Workspace ?? throw new RunStateException(RunStateProblem.Unreadable, $"The run's workspace is unknown ({problem}).");
    }

    /// <summary>What changed, from the preserved copies alone. A copy that cannot be read is said so for its section and not guessed at.</summary>
    private async Task WriteChangesAsync(RunStore store, WorkflowTask task, Gate gate, CancellationToken cancellationToken)
    {
        var review = await ProposalReviewer.BuildAsync(task, gate, new RunSpecificationSnapshotStore(store), cancellationToken).ConfigureAwait(false);

        services.Out.Write(ProposalReviewText.Render(review, task.Id));
    }

    private async Task WriteSummaryAsync(RunStore store, WorkflowTask task, Gate gate, string workspace, CancellationToken cancellationToken)
    {
        var stage = StageOf(gate);
        var text = new StringBuilder();

        text.AppendLine($"Run: {task.Id}");
        text.AppendLine($"Gate: {gate.Id}: {Describe(task, gate)}");
        text.AppendLine($"Identity: {gate.What?.Artifacts.Identity.Value ?? gate.How!.Artifacts.Identity.Value}");
        await AppendCurrencyAsync(text, "Project files", stage, task, gate, workspace, cancellationToken).ConfigureAwait(false);

        // A design made against a WHAT also stands or falls with that WHAT's files.
        if (gate.How?.Artifacts.Basis.What is { } basis)
        {
            var against = task.Gates.First(g => g.Id == basis.Gate);

            await AppendCurrencyAsync(text, "Files of its WHAT", "WHAT", task, against, workspace, cancellationToken).ConfigureAwait(false);
        }

        text.AppendLine();

        if (gate.What is not null)
            RunReportRenderer.AppendWhat(text, task, gate, indent: string.Empty);
        else
            RunReportRenderer.AppendHow(text, task, gate, indent: string.Empty);

        if (await RunProposalReviewReader.TryReadAsync(store, task, gate, cancellationToken).ConfigureAwait(false) is { } review)
            ProposalReviewText.Append(text, review, task.Id, indent: string.Empty);

        services.Out.Write(text.ToString());
    }

    private async Task AppendCurrencyAsync(StringBuilder text, string label, string stage, WorkflowTask task, Gate gate, string workspace, CancellationToken cancellationToken)
    {
        var currency = await SpecificationCurrency.ObserveAsync(services.SpecificationDocuments, workspace, task, gate, cancellationToken).ConfigureAwait(false);

        text.AppendLine(currency.Status switch
        {
            SpecificationCurrencyStatus.Current => $"{label}: match this {stage}",
            SpecificationCurrencyStatus.Drifted => $"{label}: DIFFER from this {stage}: {Format.Bounded(currency.Describe(), 400)}",
            _ => $"{label}: not checked ({Format.Bounded(currency.Describe(), 400)})",
        });
    }

    /// <summary>
    /// The preserved copies. Every one asked for is read, and checked against its digest, before anything is written, so a damaged copy never leaves half an answer.
    /// </summary>
    private async Task WriteOfferedAsync(ISpecificationSnapshotStore snapshots, TaskId runId, IReadOnlyList<OfferedFile> selected, bool headed, CancellationToken cancellationToken)
    {
        var contents = new List<(string Path, string Text)>();

        foreach (var artifact in selected)
            contents.Add((artifact.Path, Decode(await snapshots.ReadAsync(runId, artifact.BytesDigest, cancellationToken).ConfigureAwait(false))));

        Write(contents, headed);
    }

    private async Task WriteWorkingAsync(SpecificationChange change, IReadOnlyList<OfferedFile> selected, string workspace, bool headed, CancellationToken cancellationToken)
    {
        IReadOnlyList<SpecificationDocument> documents;

        try
        {
            documents = await services.SpecificationDocuments.ReadDocumentsAsync(workspace, SpecificationLayout.For(change), cancellationToken).ConfigureAwait(false);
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
    private static string Decode(ReadOnlySpan<byte> content) => SpecificationText.Decode(content);

    private static string Describe(WorkflowTask task, Gate gate)
    {
        if (task.PendingGate?.Id == gate.Id)
            return task.IsCurrent(gate) ? "awaiting your decision" : "STALE; it no longer describes the run and cannot be approved";

        return task.StatusOf(gate) switch
        {
            GateStatus.Approved => "approved",
            GateStatus.Invalidated => $"approved earlier, no longer current: {Format.Bounded(task.InvalidationOf(gate)!.Reason, 200)}",
            GateStatus.ChangesRequested => "changes were requested; not approved",
            var other => $"{other.ToString().ToLowerInvariant()}; not approved",
        };
    }

    private sealed record OfferedFile(string Path, string BytesDigest);
}
