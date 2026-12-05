using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Application.Finalization;

/// <summary>
/// The workspace-level record that a specification finalization has begun and is not finished: it is durable before the first current specification file can change and
/// stays until the finalization is safely complete. While it exists the specification files are not authoritative (<see cref="ISpecificationAuthority"/>). It is a guard and
/// a link to the run, gate and journal that recovery rolls forward; it is never the authority for the person's ACCEPT, which is only the run's own history.
/// </summary>
/// <param name="Workspace">The project the finalization works on.</param>
/// <param name="RunId">The run that owns the finalization.</param>
/// <param name="GateId">The ACCEPT gate being finalized.</param>
/// <param name="Fingerprint">The finalization preview the person accepted.</param>
/// <param name="JournalDirectory">Where the accepted result is kept.</param>
/// <param name="Accepted">A note that the run's history holds the person's ACCEPT of this finalization, for recovery to cross-check against that history. Only a cache: it can lag
/// the history (never lead it), and when the two disagree recovery stops.</param>
/// <param name="BlockedPath">The file recovery stopped at, when it could not continue safely.</param>
/// <param name="BlockedReason">Why recovery stopped.</param>
public sealed record PendingFinalization(
    string Workspace,
    string RunId,
    string GateId,
    string Fingerprint,
    string JournalDirectory,
    bool Accepted,
    string? BlockedPath = null,
    string? BlockedReason = null)
{
    public bool IsBlocked => BlockedReason is not null;
}

/// <summary>Where <see cref="PendingFinalization"/> records are kept: under the controller's state root, one per workspace, outside the project.</summary>
public interface IPendingFinalizationStore
{
    /// <summary>The workspace's record, or null when there is none. Throws <see cref="FinalizationConflictException"/> when there is one that cannot be read.</summary>
    PendingFinalization? Find(string workspacePath);

    /// <summary>Every workspace's record that can be read, in no particular order. One that cannot be read is left out: nothing is done about it without a person.</summary>
    IReadOnlyList<PendingFinalization> List();

    /// <summary>Takes the workspace's finalization ownership, held until disposed (and released by the operating system if the process dies); null while another process holds it.</summary>
    IDisposable? TryAcquireOwnership(string workspacePath);

    /// <summary>Durably replaces the workspace's record: when this returns, the record survives a crash.</summary>
    void Write(PendingFinalization record);

    /// <summary>Removes the workspace's record.</summary>
    void Clear(string workspacePath);
}
