using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Core.Proofs;

/// <summary>
/// The id of one recorded observation. It is minted by whatever records the observation, never by the agent: it carries no order and no meaning, so nothing about it can be
/// counted or guessed.
/// </summary>
public static class ProofEvidenceId
{
    private const string Prefix = "ev-";
    private const int RandomBytes = 6;

    public static string New() => Prefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(RandomBytes));

    public static bool IsValid(string? text)
        => text is { Length: 3 + (RandomBytes * 2) }
           && text.StartsWith(Prefix, StringComparison.Ordinal)
           && text.AsSpan(Prefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;
}

/// <summary>A path a file observation or a <c>file:</c> requirement may name: relative to the workspace, inside it, in one normal form.</summary>
public static class ProofFilePath
{
    public const int MaxLength = 300;

    /// <summary>The path with forward slashes and no leading <c>./</c>.</summary>
    /// <exception cref="ArgumentException">It is blank, too long, rooted, or has a segment that could leave the workspace or name something other than a plain file.</exception>
    public static string Normalize(string? path)
    {
        var text = (path ?? string.Empty).Trim().Replace('\\', '/');

        while (text.StartsWith("./", StringComparison.Ordinal))
            text = text[2..];

        if (text.Length is 0 or > MaxLength
            || text.Contains(':')
            || text.Any(char.IsControl)
            || text.Split('/').Any(segment => segment.Length == 0 || segment is "." or ".."))
        {
            throw new ArgumentException($"A file path is a relative path inside the workspace, at most {MaxLength} characters, without '..', drive letters or empty segments (was '{path}').", nameof(path));
        }

        return text;
    }
}

/// <summary>
/// One observation a prover made, exactly as it was recorded when it was made, and what a <c>command:</c> or <c>file:</c> reference resolves to. A command observation holds the
/// command, how the harness reported it and its output (an excerpt when long, with the digest and length of the whole); a file observation holds the path and the exact content
/// read, with its digest. It is bound to the implementation revision it was made against, and nothing about the project changing later changes it.
/// </summary>
public sealed record ProofObservation
{
    public const int MaxCommandLength = 4000;
    public const int MaxOutputLength = 4200;
    public const int MaxFileBytes = 64 * 1024;

    public ProofObservation(
        ProofEvidenceRefKind kind,
        string id,
        ImplementationRevisionId implementationRevisionId,
        DateTimeOffset observedAt,
        string subject,
        string content,
        string digest,
        long length,
        bool reportedFailure,
        long? durationMilliseconds)
    {
        if (kind is not (ProofEvidenceRefKind.Command or ProofEvidenceRefKind.File))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only a command or a file is observed.");

        if (!ProofEvidenceId.IsValid(id))
            throw new ArgumentException($"'{id}' is not an evidence id.", nameof(id));

        Guard.NotBlank(subject, nameof(subject));
        Guard.NotNull(content, nameof(content));
        Guard.NotBlank(digest, nameof(digest));

        if (length < 0 || durationMilliseconds < 0)
            throw new ArgumentOutOfRangeException(nameof(length), length, "A length or duration cannot be negative.");

        if (digest.Length != 64 || digest.AsSpan().IndexOfAnyExcept("0123456789abcdef") >= 0)
            throw new ArgumentException($"A digest is a lowercase SHA-256 (was '{digest}').", nameof(digest));

        if (kind == ProofEvidenceRefKind.Command)
        {
            if (subject.Length > MaxCommandLength || content.Length > MaxOutputLength)
                throw new ArgumentException($"A command observation keeps at most {MaxCommandLength} characters of the command and {MaxOutputLength} of its output.", nameof(content));
        }
        else
        {
            var bytes = Encoding.UTF8.GetBytes(content);

            if (ProofFilePath.Normalize(subject) != subject)
                throw new ArgumentException($"A file observation names a normalized path (was '{subject}').", nameof(subject));

            if (bytes.Length > MaxFileBytes)
                throw new ArgumentException($"A file observation holds at most {MaxFileBytes} bytes (was {bytes.Length}).", nameof(content));

            if (bytes.Length != length || DigestOf(bytes) != digest)
                throw new InvalidProofException($"Observation {id} of '{subject}' records a digest or length its content does not have.");
        }

        Kind = kind;
        Id = id;
        ImplementationRevisionId = implementationRevisionId;
        ObservedAt = observedAt;
        Subject = subject;
        Content = content;
        Digest = digest;
        Length = length;
        ReportedFailure = reportedFailure;
        DurationMilliseconds = durationMilliseconds;
    }

    public ProofEvidenceRefKind Kind { get; }

    public string Id { get; }

    public ImplementationRevisionId ImplementationRevisionId { get; }

    public DateTimeOffset ObservedAt { get; }

    /// <summary>The command as run, or the workspace-relative path of the file read.</summary>
    public string Subject { get; }

    /// <summary>The command's output (an excerpt when long), or the file's exact content.</summary>
    public string Content { get; }

    /// <summary>SHA-256 (lowercase hex) of the whole output, or of the file's bytes.</summary>
    public string Digest { get; }

    /// <summary>The length of the whole output in characters, or of the file in bytes.</summary>
    public long Length { get; }

    /// <summary>True when the harness reported the command as failed. False says only that no failure was reported, not that it exited with 0. Always false for a file.</summary>
    public bool ReportedFailure { get; }

    public long? DurationMilliseconds { get; }

    public ProofEvidenceRef Reference => new(Kind, Id);

    public static string DigestOf(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
