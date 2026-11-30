namespace AgenticWorkflow.Core.Specifications;

/// <summary>The two digests a specification file is identified by, and the one form each is accepted in.</summary>
internal static class ArtifactDigests
{
    private const string BytesPrefix = "sha256:";
    private const string TextPrefix = "text-sha256:";
    private const int HexLength = 64;

    /// <summary>A digest of exact bytes.</summary>
    public static string Bytes(string value, string name) => Require(value, BytesPrefix, name);

    /// <summary>A digest of text with line endings normalized.</summary>
    public static string Text(string value, string name) => Require(value, TextPrefix, name);

    private static string Require(string value, string prefix, string name)
        => value is not null
           && value.Length == prefix.Length + HexLength
           && value.StartsWith(prefix, StringComparison.Ordinal)
           && value.AsSpan(prefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0
            ? value
            : throw new ArgumentException($"'{value}' is not a '{prefix}' digest.", name);
}
