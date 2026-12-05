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

/// <summary>Says whether the current specification files of a workspace can be trusted as the project's specifications right now.</summary>
public interface ISpecificationAuthority
{
    /// <summary>Returns when they can. Throws <see cref="SpecificationAuthorityUnavailableException"/> while a finalization is interrupted and recovery is pending.</summary>
    void RequireAvailable(string workspacePath);
}

/// <summary>The current specification files are not authoritative: a finalization was interrupted and must be recovered first. Nothing was read.</summary>
public sealed class SpecificationAuthorityUnavailableException(string owner, string message) : InvalidOperationException(message)
{
    /// <summary>The run that owns the interrupted finalization.</summary>
    public string Owner { get; } = owner;

    public static string Describe(string owner, string? blockedPath, string? blockedReason)
        => "Specification finalization was interrupted. Current specification files are not authoritative yet. "
           + (blockedReason is null
               ? "AgenticWorkflow must finish recovery before work can continue. The controller does so by itself while it runs. "
               : $"Automatic recovery stopped{(blockedPath is null ? string.Empty : $" at '{blockedPath}'")}: {blockedReason} "
                 + $"Automatic retries have stopped: once that is repaired, 'aw continue {owner}' tries again. ")
           + $"Owner: {owner}";
}
