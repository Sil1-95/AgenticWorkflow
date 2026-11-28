using AgenticWorkflow.Application.Evidence;

namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

/// <summary>
/// Which shell command lines a session may run while it is locked against changes. A short list, read conservatively and never a shell parser: one simple command,
/// either a configured check written exactly as configured in that check's directory, a supported Git inspection (<see cref="ReadOnlyGit"/>), or a known inspection
/// program without the options that make it write or start another program. Anything that could compose commands (separators, pipes, redirections, substitutions,
/// groups, new lines) is refused wherever it appears, quoted or not. "Not recognised" only ever means refused: the agent has its own reading and searching tools.
/// </summary>
internal static class LockedShellCommand
{
    private static readonly char[] Composing = [';', '&', '|', '>', '<', '`', '$', '\r', '\n', '(', ')', '{', '}'];

    private static readonly HashSet<string> InspectionPrograms =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "ls", "dir", "pwd", "cat", "head", "tail", "wc", "grep", "rg",
            "Get-ChildItem", "Get-Content", "Get-Location", "Select-String", "Test-Path",
        };

    /// <summary>Options of <c>rg</c> that run a program.</summary>
    private static readonly string[] RefusedRipgrepOptions = ["--pre", "--hostname-bin"];

    public static bool IsAllowed(string? command, string? workingDirectory, string workspace, IReadOnlyList<ChannelCandidate> checks)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Length > CommandForm.MaxCommandLength)
            return false;

        if (checks.Any(check => CommandForm.Matches(check.Executable, check.Arguments, command)
                                && CommandForm.SameDirectory(workingDirectory, CommandForm.ExpectedDirectory(workspace, check.WorkingDirectory))))
            return true;

        return !IsComposed(command) && IsInspection(Words(command));
    }

    /// <summary>Whether the line holds anything that could compose or redirect commands, quoted or not: more than one plain command.</summary>
    public static bool IsComposed(string command) => command.Trim().IndexOfAny(Composing) >= 0;

    /// <summary>The words as a shell could read them for the purpose of recognising an option: quotes and escapes removed, so neither can hide one.</summary>
    private static string[] Words(string command)
        => [.. command.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(word => word.Replace("\"", string.Empty).Replace("'", string.Empty).Replace("\\", string.Empty))];

    private static bool IsInspection(string[] words)
    {
        if (words.Length == 0)
            return false;

        if (string.Equals(words[0], "git", StringComparison.Ordinal))
            return ReadOnlyGit.Supports(words[1..]);

        if (!InspectionPrograms.Contains(words[0]))
            return false;

        return !string.Equals(words[0], "rg", StringComparison.OrdinalIgnoreCase) || !words.Skip(1).Any(word => Names(word, RefusedRipgrepOptions));
    }

    /// <summary>True when the long option is one of <paramref name="refused"/>, an abbreviation of one or a longer form of it.</summary>
    private static bool Names(string word, string[] refused)
    {
        if (!word.StartsWith("--", StringComparison.Ordinal) || word.Length <= 2)
            return false;

        var name = word.Split('=', 2)[0];

        return refused.Any(option => option.StartsWith(name, StringComparison.Ordinal) || name.StartsWith(option, StringComparison.Ordinal));
    }
}
