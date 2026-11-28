namespace AgenticWorkflow.Runtime.Herdr;

/// <summary>
/// The Git inspection a managed session may run, which is the only Git it may run: a few subcommands with a few plain options. This lists the supported forms and
/// does not interpret Git's command line: whatever is not listed is unsupported and refused (<see cref="ClaudeEvidence.ToolGuardHook"/>), whatever Git would do
/// with it. What the repository's or the user's own Git configuration makes a supported command run is not modelled.
/// </summary>
internal static class ReadOnlyGit
{
    private const string Log = "log";
    private const string EndOfOptions = "--";

    private static readonly string[] Summaries = ["--stat", "--name-only", "--name-status"];

    /// <summary>The supported subcommands, each with the options it may be given, written exactly so.</summary>
    private static readonly Dictionary<string, string[]> SupportedOptions = new(StringComparer.Ordinal)
    {
        ["grep"] = ["-n", "-i", "-l", "-w", "-F", "-E"],
        ["diff"] = [.. Summaries, "--cached", "--staged", "--check"],
        ["status"] = ["--short", "-s", "--porcelain"],
        ["ls-files"] = ["--others", "--exclude-standard"],
        [Log] = [.. Summaries, "--oneline", "-p"],
        ["show"] = [.. Summaries, "--oneline"],
        ["rev-parse"] = ["--short", "--abbrev-ref", "--show-toplevel"],
        ["blame"] = [],
    };

    public static IReadOnlyList<string> Subcommands { get; } = [.. SupportedOptions.Keys];

    /// <summary>
    /// Whether <c>git</c> followed by these words is a supported form: a listed subcommand, then its listed options, a count for <c>log</c> (<c>-n 5</c>,
    /// <c>-5</c>) and plain revisions, patterns and paths, which do not begin with <c>-</c>. Everything after <c>--</c> is a path.
    /// </summary>
    public static bool Supports(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        if (arguments.Count == 0 || !SupportedOptions.TryGetValue(arguments[0], out var options))
            return false;

        var counts = arguments[0] == Log;

        for (var i = 1; i < arguments.Count && arguments[i] != EndOfOptions; i++)
        {
            var word = arguments[i];

            if (counts && word == "-n" && i + 1 < arguments.Count && IsNumber(arguments[i + 1]))
                i++;
            else if (word.StartsWith('-') && !options.Contains(word, StringComparer.Ordinal) && !(counts && IsNumber(word[1..])))
                return false;
        }

        return true;
    }

    private static bool IsNumber(string word) => word.Length > 0 && word.All(char.IsAsciiDigit);
}
