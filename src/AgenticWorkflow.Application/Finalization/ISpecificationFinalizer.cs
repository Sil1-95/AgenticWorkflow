using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Finalization;

/// <summary>
/// The controller's one way to change the specification workspace once a task is accepted: it promotes the accepted files into the current specifications and
/// archives the change, so that the project is never left half-finalized.
/// <para>
/// The crash model is roll-forward only. Before anything in the workspace changes, <see cref="PrepareAsync"/> keeps the exact accepted result (every file's bytes and
/// digests, the archive location) in a journal directory outside the workspace. Only once the person's ACCEPT of exactly that result is recorded in the run's history is
/// <see cref="PromoteAsync"/> called, and it is the only thing that changes the workspace: it brings every file to its accepted bytes and moves the change to its
/// archive, and it can be repeated after a crash at any point because every step recognizes work that is already done. Nothing is ever restored to the state before: a
/// destination that holds neither its before-state nor its accepted state is a conflict, and is left exactly as it is.
/// </para>
/// </summary>
public interface ISpecificationFinalizer
{
    /// <summary>Whether the change's archive location is already taken.</summary>
    Task<bool> ArchiveExistsAsync(string workspacePath, SpecificationChange change, CancellationToken cancellationToken = default);

    /// <summary>Whether <paramref name="journalDirectory"/> holds a prepared finalization.</summary>
    Task<bool> HasJournalAsync(string journalDirectory, CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-checks that every destination of <paramref name="plan"/> still is what the plan says, then keeps the accepted result in <paramref name="journalDirectory"/>.
    /// Changes nothing in the workspace. Throws <see cref="FinalizationConflictException"/> when a destination is not as planned and
    /// <see cref="FinalizationFailedException"/> when the journal could not be written.
    /// </summary>
    Task PrepareAsync(string workspacePath, string journalDirectory, FinalizationPlan plan, string taskId, string gateId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Brings the workspace to the accepted result the journal of <paramref name="record"/> keeps (every remaining file, then the archive and its receipt) and verifies it.
    /// Idempotent: what is already done is recognized and left. Throws <see cref="FinalizationConflictException"/>, naming the file, where a destination holds neither its
    /// before-state nor its accepted state, or where the journal is not the record's own or does not hold exactly the accepted bytes still to be written; nothing is written
    /// then. An I/O failure leaves the work to be repeated.
    /// </summary>
    Task PromoteAsync(PendingFinalization record, CancellationToken cancellationToken = default);

    /// <summary>Forgets a journal: one that was prepared but never accepted, or one whose finalization is complete. Does nothing when there is none.</summary>
    Task DiscardAsync(string journalDirectory, CancellationToken cancellationToken = default);
}

/// <summary>A destination of the finalization is not in a state the finalization can continue from.</summary>
/// <param name="Path">The workspace-relative path of the conflicting file or directory, when it is one.</param>
public sealed class FinalizationConflictException(string message, string? path = null) : Exception(message)
{
    public string? Path { get; } = path;
}

/// <summary>The finalization failed while it was applied (an I/O failure, say).</summary>
public sealed class FinalizationFailedException(string message, Exception? innerException = null) : Exception(message, innerException);
