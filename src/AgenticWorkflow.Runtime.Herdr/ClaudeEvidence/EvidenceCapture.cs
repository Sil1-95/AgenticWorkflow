using System.Text;
using System.Text.Json;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core;
using AgenticWorkflow.Core.Proofs;

namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

/// <summary>
/// Makes the observations an independent prover can cite: it mints their ids, keeps what was observed and says the reference to the agent. A command is captured by the hook
/// from the harness's own report of its execution; a file is read and recorded by the workflow's own file observation tool. Only a session that judges a candidate the
/// controller named is given either.
/// </summary>
internal static class EvidenceCapture
{
    /// <summary>How much of a long output is kept from each end.</summary>
    private const int OutputEnd = 2000;

    private const int CommandKept = 3900;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static bool Captures(ChannelConfig config) => config.Prove && !string.IsNullOrWhiteSpace(config.EvidenceCandidate);

    /// <summary>The observation of a command that ran, from its hook payload; null when the payload names no command.</summary>
    public static RawObservation? Command(ChannelConfig config, JsonElement root)
    {
        if (!root.TryGetProperty("tool_input", out var input)
            || input.ValueKind != JsonValueKind.Object
            || !input.TryGetProperty("command", out var value)
            || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { } command
            || string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        var output = OutputOf(root);

        if (command.Length > CommandKept)
            command = $"{Head(command, CommandKept)} [truncated; SHA-256 of the whole command {ProofObservation.DigestOf(Encoding.UTF8.GetBytes(command))}]";

        return new RawObservation
        {
            Id = ProofEvidenceId.New(),
            Candidate = config.EvidenceCandidate!,
            Subject = command,
            Content = output.Length <= 2 * OutputEnd
                ? output
                : $"{Head(output, OutputEnd)}\n[... {output.Length - (2 * OutputEnd)} characters omitted ...]\n{Tail(output, OutputEnd)}",
            Digest = ProofObservation.DigestOf(Encoding.UTF8.GetBytes(output)),
            Length = output.Length,
        };
    }

    /// <summary>What the agent is told after a command that was captured.</summary>
    public static string CommandNote(RawObservation observation)
        => $"[AgenticWorkflow] This execution is recorded as evidence `command:{observation.Id}`. To cite it in a proof, copy exactly that reference.";

    /// <summary>
    /// Reads one file of the workspace for the prover and records exactly what it read. Nothing is recorded, and the reason is returned, for a path that is not a plain
    /// UTF-8 text file inside the workspace of at most <see cref="ProofObservation.MaxFileBytes"/> bytes.
    /// </summary>
    public static (string Text, bool IsError) File(string channelDirectory, string? requested)
    {
        static (string, bool) Refused(string why) => ($"Nothing was observed or recorded: {why}.", true);

        try
        {
            var config = JsonSerializer.Deserialize<ChannelConfig>(System.IO.File.ReadAllText(Path.Combine(channelDirectory, ClaudeEvidenceFormat.ConfigFile)), ClaudeEvidenceFormat.Json);

            if (config is null || !Captures(config))
                return Refused("this session records no evidence");

            string relative;

            try
            {
                relative = ProofFilePath.Normalize(requested);
            }
            catch (ArgumentException e)
            {
                return Refused(e.Message.Split(" (Parameter", 2)[0]);
            }

            var segments = relative.Split('/');

            if (segments.Any(s => s.TrimEnd('.', ' ').Equals(".git", StringComparison.OrdinalIgnoreCase)))
                return Refused("Git's own directory is not observed");

            var path = Path.GetFullPath(config.Workspace);

            foreach (var segment in segments)
            {
                path = Path.Combine(path, segment);

                if (!System.IO.File.Exists(path) && !Directory.Exists(path))
                    return Refused($"there is no file '{relative}' in the workspace");

                if (System.IO.File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    return Refused($"'{relative}' goes through a link or junction, which is not followed");
            }

            if (!System.IO.File.Exists(path))
                return Refused($"'{relative}' is not a file");

            byte[] bytes;

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var buffer = new byte[ProofObservation.MaxFileBytes + 1];
                var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);

                if (read > ProofObservation.MaxFileBytes)
                    return Refused($"'{relative}' is larger than the {ProofObservation.MaxFileBytes} bytes one observation can keep; show the part you need with a command and cite that");

                bytes = buffer[..read];
            }

            if (bytes.AsSpan().Contains((byte)0))
                return Refused($"'{relative}' is not a text file; show what you need with a command and cite that");

            string content;

            try
            {
                content = StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Refused($"'{relative}' is not UTF-8 text; show what you need with a command and cite that");
            }

            var observation = new RawObservation
            {
                Id = ProofEvidenceId.New(),
                Candidate = config.EvidenceCandidate!,
                Subject = relative,
                Content = content,
                Digest = ProofObservation.DigestOf(bytes),
                Length = bytes.Length,
            };

            // Recorded before it is said: a reference the controller cannot resolve must never reach the agent.
            ClaudeHookHandler.Write(channelDirectory, new RawEvent
            {
                RunId = config.RunId,
                Kind = ClaudeEvidenceFormat.KindFileObservation,
                AtTicks = DateTime.UtcNow.Ticks,
                SessionId = config.SessionId,
                Observation = observation,
            });

            return ($"Recorded as evidence `file:{observation.Id}`. To cite it in your proof, copy exactly that reference.\npath: {relative}\nbytes: {bytes.Length}\nsha256: {observation.Digest}\n--- content ---\n{content}", false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return Refused($"the file could not be read or recorded ({e.GetType().Name})");
        }
    }

    /// <summary>The output of a command as its harness reported it: Claude Code's <c>stdout</c>/<c>stderr</c> or failure <c>error</c>, or the text Pi's extension hands on.</summary>
    private static string OutputOf(JsonElement root)
    {
        var parts = new List<string>();

        if (root.TryGetProperty("tool_response", out var response))
        {
            if (response.ValueKind == JsonValueKind.String)
            {
                parts.Add(response.GetString()!);
            }
            else if (response.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in (string[])["stdout", "stderr", "content"])
                {
                    if (response.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String && text.GetString() is { Length: > 0 } value)
                        parts.Add(value);
                }
            }
        }

        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String && error.GetString() is { Length: > 0 } message)
            parts.Add(message);

        return string.Join('\n', parts);
    }

    private static string Head(string text, int length)
        => text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];

    private static string Tail(string text, int length)
    {
        var start = text.Length - length;

        return text[(char.IsLowSurrogate(text[start]) ? start + 1 : start)..];
    }
}
