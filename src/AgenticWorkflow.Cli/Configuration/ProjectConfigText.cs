using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgenticWorkflow.Cli.Configuration;

/// <summary>
/// Turns <see cref="ProjectChoices"/> into the text of a configuration file, and only if that text is one <c>aw run</c> accepts: the same strict
/// <see cref="ProjectConfigParser"/> and the same rules <see cref="ProjectResolver"/> applies when it reads the file. So a configuration the product writes can never be one
/// it then refuses. It also refuses a new or changed check that would run a command interpreter, which the format would otherwise allow as an ordinary program name: a
/// typed form is not a way to run an arbitrary shell command.
/// </summary>
internal static class ProjectConfigText
{
    private static readonly JsonSerializerOptions ReadOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
    };

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>A request as typed values, or why the text is not one.</summary>
    public static (T? Request, IReadOnlyList<string> Problems) Decode<T>(byte[] json)
        where T : class
    {
        try
        {
            return (JsonSerializer.Deserialize<T>(json, ReadOptions) ?? throw new JsonException("The request is empty."), []);
        }
        catch (JsonException e)
        {
            return (null, [$"The request is not a valid project description: {e.Message}"]);
        }
    }

    /// <summary>
    /// The configuration text for <paramref name="choices"/>, or every reason it cannot be written. <paramref name="existing"/> are the checks of the file being replaced:
    /// one of those, left exactly as it was, stays however it was written.
    /// </summary>
    public static (string? Text, IReadOnlyList<string> Problems) Build(ProjectChoices choices, IReadOnlyList<CheckConfig>? existing = null)
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(choices.Toolchain))
            problems.Add("Choose a toolchain.");

        if (string.IsNullOrWhiteSpace(choices.Roles?.Primary))
            problems.Add("Choose the profile the Primary runs under.");

        foreach (var check in choices.Verification ?? [])
        {
            if (check.Executable is { } executable && StartsOtherPrograms(executable) && !(existing ?? []).Any(kept => IsSameCommand(kept, check)))
                problems.Add($"Verification check '{check.Id}': '{executable}' starts other programs from text, so it cannot be a check. Name the program the check runs.");
        }

        var ids = (choices.Profiles ?? []).Select(p => p.Id ?? string.Empty).ToList();

        foreach (var duplicate in ids.GroupBy(id => id, StringComparer.Ordinal).Where(g => g.Count() > 1))
            problems.Add($"Profile id '{duplicate.Key}' is used more than once.");

        if (problems.Count > 0)
            return (null, problems);

        var text = Write(choices);

        try
        {
            var unresolvable = ProjectResolver.Check(ProjectConfigParser.Parse(text));

            return unresolvable.Count > 0 ? (null, unresolvable) : (text, []);
        }
        catch (ConfigurationException e)
        {
            return (null, e.Problems);
        }
    }

    /// <summary>The text that says <paramref name="choices"/>, always in the current version. It is not validated here.</summary>
    public static string Write(ProjectChoices choices)
    {
        var profiles = choices.Profiles ?? [];
        var document = Members(
            ("version", ProjectConfig.CurrentVersion),
            ("roles", Members(
                ("primary", choices.Roles?.Primary),
                ("worker", choices.Roles?.Worker),
                ("reviewer", choices.Roles?.Reviewer),
                ("prover", choices.Roles?.Prover))),
            ("executionStrategy", choices.ExecutionStrategy),
            ("toolchain", choices.Toolchain),
            ("maxTurns", choices.MaxTurns),
            ("acceptance", choices.Acceptance),
            ("verification", (choices.Verification ?? []).Select(c => Members(
                ("id", c.Id),
                ("executable", c.Executable),
                ("arguments", c.Arguments),
                ("timeoutSeconds", c.TimeoutSeconds),
                ("description", c.Description))).ToList()),
            ("scope", Members(("writable", choices.Writable ?? []), ("protected", choices.Protected))),
            ("allowCommands", choices.AllowCommands is { Count: > 0 } commands ? commands : null),
            ("operatingNotes", choices.OperatingNotes),
            ("profiles", profiles.Count == 0
                ? null
                : profiles.ToDictionary(
                    p => p.Id ?? string.Empty,
                    p => (object?)Members(("harness", p.Harness), ("model", p.Model), ("reasoning", p.Reasoning), ("description", p.Description)))));

        return JsonSerializer.Serialize(document, WriteOptions) + "\n";
    }

    private static bool StartsOtherPrograms(string executable)
        => ProjectConfigParser.CommandInterpreters.Contains(Path.GetFileNameWithoutExtension(executable.Trim()), StringComparer.OrdinalIgnoreCase);

    private static bool IsSameCommand(CheckConfig kept, ProjectCheckChoice check)
        => kept.Id == check.Id && kept.Executable == check.Executable && kept.Arguments.SequenceEqual(check.Arguments ?? [], StringComparer.Ordinal);

    /// <summary>A JSON object of the members that have a value: an absent choice is left out of the file, never written as null.</summary>
    private static Dictionary<string, object?> Members(params (string Name, object? Value)[] members)
        => members.Where(m => m.Value is not null).ToDictionary(m => m.Name, m => m.Value, StringComparer.Ordinal);
}
