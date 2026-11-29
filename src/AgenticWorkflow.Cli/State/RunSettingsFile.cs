using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// The format of <c>runs/&lt;run-id&gt;/execution-settings.json</c>, the immutable record of a run's <see cref="RunSettings"/>. It is written once, and the run's
/// metadata keeps its digest. It is read strictly: a file that is not exactly what was written, is of another version or run, or holds anything this build does not
/// understand is refused whole, and nothing is filled in from elsewhere. The same settings always serialize to the same bytes.
/// </summary>
internal static class RunSettingsFile
{
    private const int CurrentVersion = 2;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static byte[] Serialize(TaskId runId, RunSettings settings)
        => JsonSerializer.SerializeToUtf8Bytes(
            new Document(
                CurrentVersion,
                runId.ToString(),
                settings.Workspace,
                settings.ConfigPath,
                settings.Toolchain,
                settings.MaxTurns,
                [.. settings.Checks.Select(c => new Check(c.Id.Value, c.Description, c.Executable, [.. c.Arguments], c.Timeout, c.WorkingDirectory, c.ExpectedExitCode))],
                [.. settings.Scope.AllowedPaths],
                [.. settings.Scope.ProtectedPaths],
                [.. settings.AllowedTools],
                [.. settings.AdditionalDeniedTools],
                settings.OperatingNotes,
                settings.Specification is { ActiveChange: { } change } layout
                    ? new Specification(layout.Root, change)
                    : throw new ArgumentException("A run records the specification layout of its task, with its active change.", nameof(settings))),
            Json);

    public static string Digest(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>The settings <paramref name="content"/> records for <paramref name="runId"/>. Throws <see cref="InvalidDataException"/> saying why they cannot be trusted.</summary>
    public static RunSettings Parse(ReadOnlySpan<byte> content, TaskId runId)
    {
        try
        {
            var document = JsonSerializer.Deserialize<Document>(content, Json) ?? throw new InvalidDataException("it is empty");

            if (document.SettingsVersion != CurrentVersion)
                throw new InvalidDataException($"it has version {document.SettingsVersion}, which this build does not read");

            if (!string.Equals(document.RunId, runId.ToString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"it belongs to run '{document.RunId}'");

            return Settings(document);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or NotSupportedException)
        {
            throw new InvalidDataException($"it is malformed ({e.Message.Split(" (Parameter", 2)[0]})", e);
        }
    }

    private static RunSettings Settings(Document document)
    {
        Require(Path.IsPathFullyQualified(document.Workspace), "workspace");
        Require(Path.IsPathFullyQualified(document.ConfigPath), "configPath");
        Require(!string.IsNullOrWhiteSpace(document.Toolchain), "toolchain");
        Require(document.MaxTurns is >= 1 and <= DirectTaskDefinition.MaxAllowedTurns, "maxTurns");
        Require(document.Checks.All(c => c is not null && NamesOnly(c.Arguments, allowBlank: true)), "checks");
        Require(document.Checks.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() == document.Checks.Count, "checks");
        Require(NamesOnly(document.Writable), "writable");
        Require(NamesOnly(document.Protected), "protected");
        Require(NamesOnly(document.AllowedTools), "allowedTools");
        Require(NamesOnly(document.AdditionalDeniedTools), "additionalDeniedTools");
        Require(document.Specification.Change is not null, "specification");

        return new RunSettings(
            document.Workspace,
            document.ConfigPath,
            document.Toolchain,
            document.MaxTurns,
            [.. document.Checks.Select(c => new VerificationCheckSpec(new VerificationCheckId(c.Id), c.Description, c.Executable, c.Arguments, c.Timeout, c.WorkingDirectory, c.ExpectedExitCode))],
            new WorkspaceScope(document.Writable, document.Protected),
            document.AllowedTools,
            document.AdditionalDeniedTools,
            document.OperatingNotes)
        {
            Specification = new SpecificationLayout(document.Specification.Root, document.Specification.Change),
        };
    }

    private static bool NamesOnly(IReadOnlyList<string> values, bool allowBlank = false) => values.All(v => v is not null && (allowBlank || !string.IsNullOrWhiteSpace(v)));

    private static void Require(bool valid, string member)
    {
        if (!valid)
            throw new InvalidDataException($"its '{member}' is not valid");
    }

    private sealed record Document(
        int SettingsVersion,
        string RunId,
        string Workspace,
        string ConfigPath,
        string Toolchain,
        int MaxTurns,
        IReadOnlyList<Check> Checks,
        IReadOnlyList<string> Writable,
        IReadOnlyList<string> Protected,
        IReadOnlyList<string> AllowedTools,
        IReadOnlyList<string> AdditionalDeniedTools,
        string OperatingNotes,
        Specification Specification);

    private sealed record Specification(string Root, string Change);

    private sealed record Check(
        string Id,
        string Description,
        string Executable,
        IReadOnlyList<string> Arguments,
        TimeSpan Timeout,
        string? WorkingDirectory,
        int ExpectedExitCode);
}
