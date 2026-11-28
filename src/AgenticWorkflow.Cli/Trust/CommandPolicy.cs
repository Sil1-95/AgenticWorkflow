using System.Security.Cryptography;
using System.Text.Json;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Runtime.Herdr;

namespace AgenticWorkflow.Cli.Trust;

/// <summary>One command the controller itself runs: the program, its arguments in order and where it starts (null is the project folder).</summary>
internal sealed record PolicyCommand(string Executable, IReadOnlyList<string> Arguments, string? WorkingDirectory);

/// <summary>
/// The command authority a project's settings give, which is what a person trusts: the checks the controller runs, what the agent may run without asking beyond what every
/// task has (the read-only Git inspection), and what the toolchain refuses beyond the product's own denials (dropping one of those widens what can be run). Nothing else of
/// the settings is part of it. It is derived from <see cref="RunSettings"/> alone, so a project as it is configured now and a task's recorded settings are judged by one
/// definition.
/// </summary>
internal sealed class CommandPolicy
{
    private const string Format = "agenticworkflow/command-policy/v1";

    private CommandPolicy(IReadOnlyList<PolicyCommand> checks, IReadOnlyList<string> allowedTools, IReadOnlyList<string> deniedTools)
    {
        Checks = checks;
        AllowedTools = allowedTools;
        DeniedTools = deniedTools;
        Fingerprint = FingerprintOf(this);
    }

    /// <summary>The checks, in the order they run.</summary>
    public IReadOnlyList<PolicyCommand> Checks { get; }

    /// <summary>The tool rules pre-approved beyond the product's baseline, sorted and without repeats: their order gives nothing.</summary>
    public IReadOnlyList<string> AllowedTools { get; }

    /// <summary>The toolchain's own denials, sorted and without repeats.</summary>
    public IReadOnlyList<string> DeniedTools { get; }

    /// <summary>The identity of exactly this authority: <c>sha256:</c> and the digest of its canonical form.</summary>
    public string Fingerprint { get; }

    /// <summary>True when the project gives nothing to run and nothing to approve, so there is nothing to trust.</summary>
    public bool IsEmpty => Checks.Count == 0 && AllowedTools.Count == 0;

    public static CommandPolicy Of(RunSettings settings)
        => new(
            [.. settings.Checks.Select(c => new PolicyCommand(c.Executable, [.. c.Arguments], c.WorkingDirectory))],
            Canonical(settings.AllowedTools.Except(ClaudeCodeToolPolicy.ReadOnlyGitTools, StringComparer.Ordinal)),
            Canonical(settings.AdditionalDeniedTools));

    private static IReadOnlyList<string> Canonical(IEnumerable<string> rules) => [.. rules.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>A digest over a JSON document with a fixed member order, so every value is delimited and no two policies are written alike.</summary>
    private static string FingerprintOf(CommandPolicy policy)
    {
        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("format", Format);
            writer.WriteStartArray("checks");

            foreach (var check in policy.Checks)
            {
                writer.WriteStartObject();
                writer.WriteString("executable", check.Executable);
                WriteList(writer, "arguments", check.Arguments);
                writer.WriteString("workingDirectory", check.WorkingDirectory);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            WriteList(writer, "allowed", policy.AllowedTools);
            WriteList(writer, "denied", policy.DeniedTools);
            writer.WriteEndObject();
        }

        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));
    }

    private static void WriteList(Utf8JsonWriter writer, string name, IReadOnlyList<string> values)
    {
        writer.WriteStartArray(name);

        foreach (var value in values)
            writer.WriteStringValue(value);

        writer.WriteEndArray();
    }
}
