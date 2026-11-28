using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AgenticWorkflow.Cli.Runtime;

/// <summary>One model the installed Claude Code offers to choose.</summary>
/// <param name="Id">What <c>--model</c> takes: an alias or a full name.</param>
/// <param name="Name">What the program calls it, when it says.</param>
/// <param name="EffortLevels">The reasoning levels it reports for this model; empty when it reports none.</param>
internal sealed record ClaudeModel(string Id, string? Name, IReadOnlyList<string> EffortLevels);

/// <summary>
/// Asks Claude Code which models its model picker offers this installation, through the start-up handshake its SDK hosts use (an <c>initialize</c> control request over
/// <c>stream-json</c>). No message is ever sent, so no model is called, and no session is saved. The program runs with its customizations and tools off, outside any project.
/// </summary>
internal static class ClaudeModelListing
{
    private const string RequestId = "aw-models";
    private const string Request = $$$"""{"type":"control_request","request_id":"{{{RequestId}}}","request":{"subtype":"initialize"}}""";

    /// <summary>The picker's entry for "no particular model", which is already what leaving the model unset means.</summary>
    private const string UnsetModel = "default";

    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(5);

    /// <summary>The options that make asking harmless. A program whose help lacks one of them is not asked.</summary>
    public static IReadOnlyList<string> RequiredOptions { get; } =
        ["--print", "--input-format", "--output-format", "--verbose", "--safe-mode", "--strict-mcp-config", "--no-session-persistence", "--tools"];

    private static readonly string[] Arguments =
        ["--print", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--safe-mode", "--strict-mcp-config", "--no-session-persistence", "--tools", ""];

    /// <summary>Runs <paramref name="executable"/>, without a shell and with a time limit, and reads its list. Null when it gave none.</summary>
    public static IReadOnlyList<ClaudeModel>? Probe(string executable, TimeSpan timeout)
    {
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetTempPath(),
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in Arguments)
            start.ArgumentList.Add(argument);

        foreach (var variable in HerdrAgentRuntimeFactory.ClaudeSessionVariables)
            start.Environment.Remove(variable);

        try
        {
            using var process = Process.Start(start);

            if (process is null)
                return null;

            try
            {
                _ = process.StandardError.ReadToEndAsync();
                process.StandardInput.Write(Request + "\n");
                process.StandardInput.Flush();

                return ReadAsync(process.StandardOutput).WaitAsync(timeout).GetAwaiter().GetResult();
            }
            finally
            {
                Stop(process);
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>Reads one line of the program's output.</summary>
    /// <param name="line">The line as written.</param>
    /// <param name="models">The models of the answer; null when the answer carries no usable list.</param>
    /// <returns>False when the line is not the answer to the request.</returns>
    public static bool TryReadAnswer(string line, out IReadOnlyList<ClaudeModel>? models)
    {
        models = null;

        try
        {
            using var document = JsonDocument.Parse(line);

            if (Text(document.RootElement, "type") != "control_response"
                || Member(document.RootElement, "response", JsonValueKind.Object) is not { } answer
                || Text(answer, "request_id") != RequestId)
            {
                return false;
            }

            if (Member(answer, "response", JsonValueKind.Object) is { } body && Member(body, "models", JsonValueKind.Array) is { } list)
            {
                ClaudeModel[] offered = [.. list.EnumerateArray().Select(Model).OfType<ClaudeModel>()];
                models = offered.Length > 0 ? offered : null;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<IReadOnlyList<ClaudeModel>?> ReadAsync(TextReader output)
    {
        while (await output.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (TryReadAnswer(line, out var models))
                return models;
        }

        return null;
    }

    /// <summary>The end of its input ends the program; one that stays is killed.</summary>
    private static void Stop(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It has already gone.
        }

        if (!process.WaitForExit(ExitGrace))
            process.Kill(entireProcessTree: true);
    }

    private static ClaudeModel? Model(JsonElement entry)
    {
        if (Text(entry, "value") is not { Length: > 0 } id || id == UnsetModel)
            return null;

        IReadOnlyList<string> levels = Member(entry, "supportsEffort", JsonValueKind.True) is not null && Member(entry, "supportedEffortLevels", JsonValueKind.Array) is { } list
            ? [.. list.EnumerateArray().Where(level => level.ValueKind == JsonValueKind.String).Select(level => level.GetString()!)]
            : [];

        return new ClaudeModel(id, Text(entry, "displayName"), levels);
    }

    private static JsonElement? Member(JsonElement element, string name, JsonValueKind kind)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var member) && member.ValueKind == kind ? member : null;

    private static string? Text(JsonElement element, string name)
        => Member(element, name, JsonValueKind.String)?.GetString();
}
