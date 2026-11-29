namespace AgenticWorkflow.Application.Specifications;

/// <summary>A specification artifact as it was read: its exact bytes and the identities taken from those same bytes.</summary>
/// <param name="Path">Relative to the workspace and '/'-separated.</param>
/// <param name="Role">What the artifact is for.</param>
/// <param name="Bytes">What the file held, byte for byte.</param>
/// <param name="Content">The identities of <paramref name="Bytes"/>.</param>
public sealed record SpecificationDocument(string Path, SpecificationArtifactRole Role, ReadOnlyMemory<byte> Bytes, SpecificationContent Content);

/// <summary>Reads a task's specification artifacts, without modifying anything.</summary>
public interface ISpecificationDocumentReader
{
    /// <summary>
    /// Every artifact of <paramref name="layout"/> that is there, whether or not the project ignores it, each read once. Throws
    /// <see cref="InvalidOperationException"/> when the artifacts cannot be listed or read as what they are (a link in their place, content that is not UTF-8 text).
    /// </summary>
    Task<IReadOnlyList<SpecificationDocument>> ReadDocumentsAsync(string workspacePath, SpecificationLayout layout, CancellationToken cancellationToken = default);
}
