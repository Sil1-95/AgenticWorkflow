using System.Text;
using System.Text.Json;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Execution.Local;

/// <summary>
/// Promotes and archives on the local file system, rolling only forward.
/// <para>
/// <see cref="PrepareAsync"/> re-reads every destination and refuses unless it still is what the plan was made against, then keeps every file the finalization writes
/// (exact bytes and digests), the archive location and the receipt's content in the journal directory (outside the workspace); <c>plan.json</c> is written last, which
/// makes the journal valid. It changes nothing in the workspace.
/// </para>
/// <para>
/// <see cref="PromoteAsync"/> is the only thing that changes the workspace, and the caller calls it only once the person's ACCEPT is durably recorded. It first checks every
/// destination: one holding its accepted bytes is done, one holding its before-state is to be written, anything else is a conflict that is reported with the file's path
/// before a single file is touched (no third-party edit is ever overwritten, and nothing is rolled back). Then each file is written next to its destination and renamed
/// over it (an atomic replace), the change's directory is renamed to its archive location, the receipt is written in it, and the whole result is verified. Every step
/// recognizes work already done, so a promotion that was interrupted anywhere, even after it had finished, is simply repeated.
/// </para>
/// </summary>
public sealed class LocalSpecificationFinalizer(Action<string>? checkpoint = null) : ISpecificationFinalizer
{
    public const string ReceiptName = ".aw-finalization.json";

    /// <summary>The checkpoint a promotion reports after each file it brought to its accepted bytes: <c>promoted:&lt;path&gt;</c>.</summary>
    public const string PromotedCheckpoint = "promoted:";

    /// <summary>The checkpoint after every file holds its accepted bytes, before the change is archived.</summary>
    public const string AllPromotedCheckpoint = "all-promoted";

    /// <summary>The checkpoint after the change was archived and its receipt written.</summary>
    public const string ArchivedCheckpoint = "archived";

    /// <summary>The checkpoint after the whole accepted result was verified.</summary>
    public const string VerifiedCheckpoint = "verified";

    private const string PlanFile = "plan.json";
    private const string BeforeDirectory = "before";
    private const string AfterDirectory = "after";
    private const string TemporarySuffix = ".aw-finalizing";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public Task<bool> ArchiveExistsAsync(string workspacePath, SpecificationChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);

        return Task.FromResult(Directory.Exists(Full(Path.GetFullPath(workspacePath), change.ArchiveDirectory)));
    }

    public Task<bool> HasJournalAsync(string journalDirectory, CancellationToken cancellationToken = default)
        => Task.FromResult(File.Exists(Path.Combine(journalDirectory, PlanFile)));

    public async Task PrepareAsync(string workspacePath, string journalDirectory, FinalizationPlan plan, string taskId, string gateId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var root = Path.GetFullPath(workspacePath);

        if (plan.IsBlocked)
            throw new FinalizationConflictException($"Finalization is blocked: {string.Join(" ", plan.Blockers)}");

        RequireDestinations(root, plan);

        try
        {
            await StageAsync(root, journalDirectory, plan, taskId, gateId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(journalDirectory);

            throw new FinalizationFailedException($"The finalization could not be prepared ({e.Message}); nothing was changed.", e);
        }
    }

    public Task PromoteAsync(string journalDirectory, CancellationToken cancellationToken = default)
    {
        var journal = Read(journalDirectory);
        var root = journal.Workspace;
        var toWrite = new List<JournalOperation>();

        // Everything is checked before anything is written, so a conflict leaves the workspace exactly as this recovery found it.
        foreach (var operation in journal.Operations)
        {
            var now = Digest(Full(root, operation.Path));

            if (now == operation.AfterBytesDigest)
                continue;

            if (now != operation.BeforeBytesDigest)
            {
                throw new FinalizationConflictException(
                    $"'{operation.Path}' holds neither the accepted specification nor the one it replaces, so it was left as it is and recovery stopped. "
                    + $"The accepted content is kept at '{Path.Combine(journalDirectory, AfterDirectory, operation.Index.ToString())}'. "
                    + "Put the accepted content (or the original) back, or remove your change, and recovery continues the next time the workspace is used.",
                    operation.Path);
            }

            toWrite.Add(operation);
        }

        var active = Full(root, journal.ActiveDirectory);
        var archive = Full(root, journal.ArchiveDirectory);

        if (Directory.Exists(archive) == Directory.Exists(active))
        {
            throw new FinalizationConflictException(
                Directory.Exists(archive)
                    ? $"Both '{journal.ActiveDirectory}' and '{journal.ArchiveDirectory}' exist, so the change cannot be archived; both were left as they are. Remove the one that is not the accepted change."
                    : $"Neither '{journal.ActiveDirectory}' nor '{journal.ArchiveDirectory}' exists, so the accepted change cannot be archived. Put the change's files back.",
                journal.ArchiveDirectory);
        }

        foreach (var operation in toWrite)
        {
            var destination = Full(root, operation.Path);
            var temporary = destination + TemporarySuffix;

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(Path.Combine(journalDirectory, AfterDirectory, operation.Index.ToString()), temporary, overwrite: true);
            File.Move(temporary, destination, overwrite: true);
            checkpoint?.Invoke(PromotedCheckpoint + operation.Path);
        }

        checkpoint?.Invoke(AllPromotedCheckpoint);

        if (Directory.Exists(active))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            Directory.Move(active, archive);
        }

        var receipt = Path.Combine(archive, ReceiptName);

        if (!File.Exists(receipt))
        {
            File.WriteAllText(receipt + TemporarySuffix, Receipt(journal), new UTF8Encoding(false));
            File.Move(receipt + TemporarySuffix, receipt);
        }

        checkpoint?.Invoke(ArchivedCheckpoint);

        Verify(journal);
        checkpoint?.Invoke(VerifiedCheckpoint);

        return Task.CompletedTask;
    }

    public Task DiscardAsync(string journalDirectory, CancellationToken cancellationToken = default)
    {
        if (Directory.Exists(journalDirectory))
            Directory.Delete(journalDirectory, recursive: true);

        return Task.CompletedTask;
    }

    private static void Verify(Journal journal)
    {
        foreach (var operation in journal.Operations)
        {
            if (Digest(Full(journal.Workspace, operation.Path)) != operation.AfterBytesDigest)
                throw new FinalizationConflictException($"'{operation.Path}' does not hold the accepted specification after promotion, so recovery stopped.", operation.Path);
        }

        if (Directory.Exists(Full(journal.Workspace, journal.ActiveDirectory)) || !File.Exists(Path.Combine(Full(journal.Workspace, journal.ArchiveDirectory), ReceiptName)))
            throw new FinalizationConflictException($"The change was not archived at '{journal.ArchiveDirectory}', so recovery stopped.", journal.ArchiveDirectory);
    }

    private static Journal Read(string journalDirectory)
    {
        var planPath = Path.Combine(journalDirectory, PlanFile);

        try
        {
            return JsonSerializer.Deserialize<Journal>(File.ReadAllText(planPath, Encoding.UTF8), Json)
                   ?? throw new FinalizationConflictException("The record of the accepted result is unreadable, so it was left as it is.");
        }
        catch (Exception e) when (e is JsonException or FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FinalizationConflictException($"The record of the accepted result ('{planPath}') is missing or unreadable, so it cannot be completed.");
        }
    }

    private static void RequireDestinations(string root, FinalizationPlan plan)
    {
        foreach (var file in plan.Writes)
        {
            var now = Digest(Full(root, file.Path));

            if (now != file.BeforeBytesDigest)
                throw new FinalizationConflictException($"'{file.Path}' changed after the finalization was planned, so nothing was written.", file.Path);
        }

        if (!Directory.Exists(Full(root, plan.ActiveDirectory)))
            throw new FinalizationConflictException($"The change directory '{plan.ActiveDirectory}' is gone, so nothing was written.", plan.ActiveDirectory);

        if (Directory.Exists(Full(root, plan.ArchiveDirectory)))
            throw new FinalizationConflictException($"'{plan.ArchiveDirectory}' already exists, so nothing was written.", plan.ArchiveDirectory);
    }

    private static async Task StageAsync(string root, string journalDirectory, FinalizationPlan plan, string taskId, string gateId, CancellationToken cancellationToken)
    {
        TryDelete(journalDirectory);

        Directory.CreateDirectory(Path.Combine(journalDirectory, BeforeDirectory));
        Directory.CreateDirectory(Path.Combine(journalDirectory, AfterDirectory));

        var operations = new List<JournalOperation>();
        var index = 0;

        foreach (var file in plan.Writes)
        {
            var hadBefore = file.BeforeBytesDigest is not null;

            if (hadBefore)
                await WriteDurableAsync(Path.Combine(journalDirectory, BeforeDirectory, index.ToString()), await File.ReadAllBytesAsync(Full(root, file.Path), cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

            await WriteDurableAsync(Path.Combine(journalDirectory, AfterDirectory, index.ToString()), file.After.ToArray(), cancellationToken).ConfigureAwait(false);
            operations.Add(new JournalOperation(index, file.Path, hadBefore, file.BeforeBytesDigest, file.AfterBytesDigest));
            index++;
        }

        var files = plan.Files.Select(f => new JournalFile(f.Path, f.Role.ToString().ToLowerInvariant(), f.Kind.ToString().ToLowerInvariant(), f.AfterBytesDigest)).ToList();
        var journal = new Journal(2, root, taskId, gateId, plan.Fingerprint, plan.ActiveDirectory, plan.ArchiveDirectory, operations, files);
        var temporary = Path.Combine(journalDirectory, PlanFile + ".tmp");

        await WriteDurableAsync(temporary, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(journal, Json)), cancellationToken).ConfigureAwait(false);
        File.Move(temporary, Path.Combine(journalDirectory, PlanFile));
    }

    private static string Receipt(Journal journal)
        => JsonSerializer.Serialize(
            new
            {
                version = 1,
                task = journal.TaskId,
                gate = journal.GateId,
                finalization = journal.Fingerprint,
                archivedFrom = journal.ActiveDirectory,
                files = journal.Files.Select(f => new { path = f.Path, role = f.Role, action = f.Action, digest = f.Digest }),
            },
            Json);

    private static void TryDelete(string directory)
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private static string? Digest(string path)
        => File.Exists(path) ? SpecificationContent.Of(File.ReadAllBytes(path)).BytesDigest : null;

    private static string Full(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static async Task WriteDurableAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);

        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    private sealed record Journal(
        int Version,
        string Workspace,
        string TaskId,
        string GateId,
        string Fingerprint,
        string ActiveDirectory,
        string ArchiveDirectory,
        List<JournalOperation> Operations,
        List<JournalFile> Files);

    private sealed record JournalOperation(int Index, string Path, bool HadBefore, string? BeforeBytesDigest, string AfterBytesDigest);

    private sealed record JournalFile(string Path, string Role, string Action, string Digest);
}
