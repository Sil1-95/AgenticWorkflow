using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>
/// The run's own immutable copies of the specification files that were offered for approval, outside the project and addressed by the digest of their bytes. A copy
/// is a record of what a decision was about; it is never edited and never what the work is done from.
/// </summary>
public interface ISpecificationSnapshotStore
{
    /// <summary>Keeps the exact bytes of every document. Content already kept intact is left as it is. Throws when any of it cannot be kept.</summary>
    Task PreserveAsync(TaskId taskId, IReadOnlyList<SpecificationDocument> documents, CancellationToken cancellationToken = default);

    /// <summary>
    /// The bytes kept under <paramref name="bytesDigest"/>. Throws <see cref="SpecificationSnapshotUnavailableException"/> when they are missing or are not what the digest
    /// names; nothing else is returned in their place.
    /// </summary>
    Task<byte[]> ReadAsync(TaskId taskId, string bytesDigest, CancellationToken cancellationToken = default);
}

/// <summary>A kept copy that was needed is missing, unreadable or altered.</summary>
public sealed class SpecificationSnapshotUnavailableException(string message, Exception? innerException = null) : Exception(message, innerException);
