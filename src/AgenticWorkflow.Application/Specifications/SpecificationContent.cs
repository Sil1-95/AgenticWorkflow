using System.Security.Cryptography;
using System.Text.Unicode;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>
/// The two identities of a specification artifact's content, which answer different questions and are never interchangeable:
/// <list type="bullet">
/// <item><see cref="BytesDigest"/> says whether the file on disk changed at all. It is a SHA-256 over the bytes exactly as they are.</item>
/// <item><see cref="NormalizedTextDigest"/> says whether the file still says the same. It is a SHA-256 over the UTF-8 bytes with every <c>CRLF</c> and lone
/// <c>CR</c> read as <c>LF</c>, so a checkout's line endings change nothing. Nothing else is normalized: no trimming, reordering, Unicode normalization or
/// reading of the text, and a byte order mark counts.</item>
/// </list>
/// Both are always taken from the same bytes.
/// </summary>
public sealed record SpecificationContent
{
    private const byte CarriageReturn = (byte)'\r';
    private const byte LineFeed = (byte)'\n';

    private SpecificationContent(string bytesDigest, string normalizedTextDigest)
    {
        BytesDigest = bytesDigest;
        NormalizedTextDigest = normalizedTextDigest;
    }

    /// <summary>For detecting writes: any byte counts.</summary>
    public string BytesDigest { get; }

    /// <summary>For comparing what is said: line endings do not count.</summary>
    public string NormalizedTextDigest { get; }

    /// <summary>Throws <see cref="InvalidDataException"/> when <paramref name="bytes"/> are not UTF-8 text.</summary>
    public static SpecificationContent Of(ReadOnlySpan<byte> bytes)
    {
        if (!Utf8.IsValid(bytes))
            throw new InvalidDataException("The content is not valid UTF-8 text.");

        return new SpecificationContent(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)),
            "text-sha256:" + Convert.ToHexStringLower(SHA256.HashData(WithLineFeeds(bytes))));
    }

    /// <summary>Works on bytes: in UTF-8 the two line-ending bytes never occur inside another character.</summary>
    private static ReadOnlySpan<byte> WithLineFeeds(ReadOnlySpan<byte> bytes)
    {
        var normalized = new byte[bytes.Length];
        var length = 0;

        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != CarriageReturn)
                normalized[length++] = bytes[i];
            else if (i + 1 >= bytes.Length || bytes[i + 1] != LineFeed)
                normalized[length++] = LineFeed;
        }

        return normalized.AsSpan(0, length);
    }
}
