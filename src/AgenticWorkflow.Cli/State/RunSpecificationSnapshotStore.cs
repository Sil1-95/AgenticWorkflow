using System.Security.Cryptography;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// <c>runs/&lt;run-id&gt;/approved-artifacts/&lt;sha-256&gt;</c>: the exact bytes of every specification file a WHAT gate of the run offered, each under the digest of
/// those bytes. A copy is written beside its final name and moved into place, so a name never holds part of a file; one already there and intact is left alone.
/// A copy nothing refers to (an offer that was never recorded) is harmless and is never taken as anything.
/// </summary>
internal sealed class RunSpecificationSnapshotStore(RunStore store) : ISpecificationSnapshotStore
{
    public const string DirectoryName = "approved-artifacts";

    private const string DigestPrefix = "sha256:";
    private const int HexLength = 64;

    public async Task PreserveAsync(TaskId taskId, IReadOnlyList<SpecificationDocument> documents, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documents);

        var directory = DirectoryOf(taskId);
        Directory.CreateDirectory(directory);

        foreach (var document in documents)
        {
            var digest = document.Content.BytesDigest;
            var path = PathOf(taskId, digest);

            // The name is a promise about the content, so it is checked against the bytes that are about to be kept under it.
            if (!Names(digest, document.Bytes.Span))
                throw new InvalidDataException($"The content read for '{document.Path}' is not what its digest names.");

            if (File.Exists(path) && Names(digest, await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)))
                continue;

            var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");

            try
            {
                await File.WriteAllBytesAsync(temporary, document.Bytes.ToArray(), cancellationToken).ConfigureAwait(false);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }

    public async Task<byte[]> ReadAsync(TaskId taskId, string bytesDigest, CancellationToken cancellationToken = default)
    {
        var path = PathOf(taskId, bytesDigest);
        byte[] content;

        try
        {
            content = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new SpecificationSnapshotUnavailableException($"the preserved copy of {bytesDigest} is missing or cannot be read", e);
        }

        return Names(bytesDigest, content)
            ? content
            : throw new SpecificationSnapshotUnavailableException($"the preserved copy of {bytesDigest} no longer holds what that digest names");
    }

    private string DirectoryOf(TaskId taskId) => Path.Combine(store.RunDirectory(taskId), DirectoryName);

    /// <summary>The file a digest is kept in. Only a well-formed digest names one, so a digest can never lead outside the directory.</summary>
    private string PathOf(TaskId taskId, string digest)
    {
        if (digest is null
            || digest.Length != DigestPrefix.Length + HexLength
            || !digest.StartsWith(DigestPrefix, StringComparison.Ordinal)
            || digest.AsSpan(DigestPrefix.Length).IndexOfAnyExcept("0123456789abcdef") >= 0)
        {
            throw new ArgumentException($"'{digest}' is not a '{DigestPrefix}' digest.", nameof(digest));
        }

        return Path.Combine(DirectoryOf(taskId), digest[DigestPrefix.Length..]);
    }

    private static bool Names(string digest, ReadOnlySpan<byte> content)
        => digest == DigestPrefix + Convert.ToHexStringLower(SHA256.HashData(content));
}
