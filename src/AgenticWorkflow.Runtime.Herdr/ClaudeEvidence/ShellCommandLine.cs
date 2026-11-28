using System.Text;
using System.Text.RegularExpressions;

namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

/// <summary>One program a command line runs: its name in lower case, without a path or a Windows program extension, and the words written after it.</summary>
/// <param name="IsPlain">
/// The line runs it itself, not through text handed on, and its command starts with exactly the program's name: nothing before it, no path, no extension.
/// </param>
internal sealed record ShellInvocation(string Program, IReadOnlyList<string> Arguments, bool IsPlain);

/// <summary>
/// The programs a shell command line runs, read the ordinary ways of starting one: by name or path, behind a word that runs what follows it, and handed to another
/// shell as text (<c>cmd /c</c>, <c>powershell -Command</c>, <c>bash -c</c>, <c>wsl</c>, <c>Start-Process</c>, <c>Invoke-Expression</c>, <c>Invoke-Command</c>).
/// It is enough to stop an agent that is doing the obvious thing, and is neither a shell interpreter nor a sandbox: a program whose name is composed while the line
/// runs, is encoded or is called from a script is not seen. A name that is data (searched for, echoed, written into a message) is not an invocation.
/// </summary>
internal static class ShellCommandLine
{
    private const int MaxDepth = 4;

    /// <summary>How many plain words of a starter can come before the program it starts: a title or a parameter's value, then the program.</summary>
    private const int StartedProgramCandidates = 3;

    private static readonly string[] ProgramExtensions = [".exe", ".cmd", ".bat", ".com"];

    /// <summary>Words that run the command written after them.</summary>
    private static readonly HashSet<string> Prefixes =
        new(StringComparer.OrdinalIgnoreCase) { "sudo", "env", "command", "exec", "nohup", "time", "timeout", "nice", "stdbuf", "xargs", "winpty", "call", "if", "then", "elif", "else", "while", "until", "do", "!", "." };

    private static readonly HashSet<string> Shells = new(StringComparer.Ordinal) { "cmd", "powershell", "pwsh", "bash", "sh", "zsh", "dash", "wsl" };

    /// <summary>Commands that start whatever program one of their arguments names.</summary>
    private static readonly HashSet<string> Starters = new(StringComparer.Ordinal) { "start-process", "saps", "start" };

    /// <summary>Commands that run their arguments as a command line.</summary>
    private static readonly HashSet<string> Evaluators = new(StringComparer.Ordinal) { "invoke-expression", "iex", "invoke-command", "icm", "eval" };

    /// <summary>Options of <c>wsl</c> that take the word after them.</summary>
    private static readonly HashSet<string> WslValueOptions = new(StringComparer.Ordinal) { "-d", "--distribution", "-u", "--user", "--cd" };

    /// <summary>A line continued on the next one: a backslash or a backtick that ends a line, after a space.</summary>
    private static readonly Regex Continuation = new(@"(?<=[ \t])[\\`]\r?\n", RegexOptions.Compiled);

    /// <summary>
    /// The invocations of the line. One that holds continued lines is also read with them joined, since which character continues a line depends on the shell: the
    /// second reading only adds to what is found.
    /// </summary>
    public static IEnumerable<ShellInvocation> Invocations(string command)
    {
        var joined = Continuation.Replace(command, string.Empty);

        return joined == command ? Invocations(command, depth: 0) : Invocations(command, depth: 0).Concat(Invocations(joined, depth: 0));
    }

    /// <summary>The file a word names, without its path.</summary>
    public static string FileOf(string word) => word[(word.LastIndexOfAny(['/', '\\']) + 1)..];

    private static IEnumerable<ShellInvocation> Invocations(string command, int depth)
        => depth > MaxDepth ? [] : Segments(command).SelectMany(words => InSegment(words, depth));

    private static IEnumerable<ShellInvocation> InSegment(IReadOnlyList<string> words, int depth)
    {
        // A substitution runs wherever it is written, a double-quoted word included.
        foreach (var word in words)
        {
            var substitution = word.IndexOf("$(", StringComparison.Ordinal);

            if (substitution < 0)
                continue;

            foreach (var substituted in Invocations(word[(substitution + 2)..], depth + 1))
                yield return substituted;
        }

        var first = CommandAt(words);

        if (first >= words.Count)
            yield break;

        var name = NameOf(words[first]);
        var invocation = new ShellInvocation(name, [.. words.Skip(first + 1)], IsPlain: depth == 0 && first == 0 && words[first] == name);

        yield return invocation;

        foreach (var line in HandedOn(invocation))
        {
            foreach (var handed in Invocations(line, depth + 1))
                yield return handed;
        }
    }

    /// <summary>Where the program of a segment is: after assignments and the words that only run what follows them, with their own options and durations.</summary>
    private static int CommandAt(IReadOnlyList<string> words)
    {
        var prefixed = false;
        var index = 0;

        for (; index < words.Count; index++)
        {
            if (Prefixes.Contains(words[index]))
                prefixed = true;
            else if (!IsAssignment(words[index]) && !(prefixed && IsPrefixArgument(words[index])))
                break;
        }

        return index;
    }

    /// <summary>The command lines a program is given to run, when it is one that runs what it is given.</summary>
    private static IEnumerable<string> HandedOn(ShellInvocation invocation)
    {
        if (Shells.Contains(invocation.Program))
            return HandedToShell(invocation.Program, invocation.Arguments);

        if (Starters.Contains(invocation.Program))
            return Started(invocation.Arguments);

        return Evaluators.Contains(invocation.Program) ? [string.Join(' ', invocation.Arguments.Where(argument => !argument.StartsWith('-')))] : [];
    }

    /// <summary>What a shell is handed to run: the text after the option that takes a command, or, with no such option, any argument that is itself a command line.</summary>
    private static IEnumerable<string> HandedToShell(string shell, IReadOnlyList<string> arguments)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            if (CommandAfterSwitch(shell, arguments[i]) is not { } attached)
                continue;

            List<string> rest = attached.Length == 0 ? [.. arguments.Skip(i + 1)] : [attached, .. arguments.Skip(i + 1)];

            // One argument is the whole command line, quotes and all; several are the command line's words.
            return rest.Count > 0 ? [rest[0], string.Join(' ', rest)] : [];
        }

        if (arguments.Any(argument => string.Equals(argument, "-file", StringComparison.OrdinalIgnoreCase)))
            return [];

        var quoted = arguments.Where(argument => argument.Contains(' '));

        // 'powershell git push' and 'wsl git push' run their plain arguments.
        if (shell is not ("powershell" or "pwsh" or "wsl"))
            return quoted;

        var start = 0;

        while (start < arguments.Count && arguments[start].StartsWith('-'))
            start += shell == "wsl" && WslValueOptions.Contains(arguments[start]) ? 2 : 1;

        return start < arguments.Count ? quoted.Prepend(string.Join(' ', arguments.Skip(start))) : quoted;
    }

    /// <summary>What is written in the same argument after a command option (usually nothing), or null when the argument is not one.</summary>
    private static string? CommandAfterSwitch(string shell, string argument)
    {
        switch (shell)
        {
            case "cmd":
                var option = argument.TrimStart('/');

                return option.Length < argument.Length && option.Length > 0 && char.ToLowerInvariant(option[0]) is 'c' or 'k' or 'r' ? option[1..] : null;

            case "powershell" or "pwsh":
                return argument.Length > 1 && argument[0] is '-' or '/' && "command".StartsWith(argument[1..], StringComparison.OrdinalIgnoreCase) ? string.Empty : null;

            case "wsl":
                return argument is "-e" or "--exec" or "--" ? string.Empty : null;

            default:
                return argument.Length > 1 && argument[0] == '-' && argument[1] != '-' && argument.EndsWith('c') ? string.Empty : null;
        }
    }

    /// <summary>
    /// The command lines a starter may be starting: from each of its first plain words, and from the program named with <c>-FilePath</c>, with the arguments that
    /// are given apart from it.
    /// </summary>
    private static IEnumerable<string> Started(IReadOnlyList<string> arguments)
    {
        // An argument list may be written with commas.
        var words = arguments.SelectMany(argument => argument.Split(',')).Where(word => word.Length > 0).ToList();
        var list = words.FindIndex(IsArgumentListName);
        var named = words.FindIndex(word => word.Equals("-FilePath", StringComparison.OrdinalIgnoreCase));

        var plain = Enumerable.Range(0, list < 0 ? words.Count : list)
            .Where(i => words[i][0] != '-')
            .Take(StartedProgramCandidates)
            .Select(i => string.Join(' ', words.Skip(i).Where(word => !IsArgumentListName(word))));

        if (named < 0 || named + 1 >= words.Count || list < 0)
            return plain;

        var listed = words.Skip(list + 1).TakeWhile((_, i) => list + 1 + i != named);

        return plain.Append(string.Join(' ', listed.Prepend(words[named + 1])));
    }

    private static bool IsArgumentListName(string word) => word.Equals("-ArgumentList", StringComparison.OrdinalIgnoreCase) || word.Equals("-Args", StringComparison.OrdinalIgnoreCase);

    private static bool IsAssignment(string word)
    {
        var equals = word.IndexOf('=');

        return equals > 0 && (char.IsLetter(word[0]) || word[0] == '_') && word.Take(equals).All(c => char.IsLetterOrDigit(c) || c == '_');
    }

    /// <summary>An option of a prefix word, or the duration <c>timeout</c> takes.</summary>
    private static bool IsPrefixArgument(string word)
        => word.StartsWith('-') || (word.Length > 0 && char.IsDigit(word[0]) && word.TrimEnd('s', 'm', 'h', 'd').All(c => char.IsDigit(c) || c == '.'));

    private static string NameOf(string word)
    {
        var file = FileOf(word).ToLowerInvariant();

        return ProgramExtensions.FirstOrDefault(extension => file.EndsWith(extension, StringComparison.Ordinal)) is { } found ? file[..^found.Length] : file;
    }

    /// <summary>
    /// The words of each command a line composes, as a shell would split them for this purpose: separators, groups and new lines end a command unless quoted, a
    /// quoted part belongs to its word without its quotes, and redirections end a word.
    /// </summary>
    private static List<List<string>> Segments(string command)
    {
        var segments = new List<List<string>>();
        var words = new List<string>();
        var word = new StringBuilder();
        var started = false;
        var quote = '\0';

        void EndWord()
        {
            if (started)
                words.Add(word.ToString());

            word.Clear();
            started = false;
        }

        void EndSegment()
        {
            EndWord();

            if (words.Count > 0)
                segments.Add(words);

            words = [];
        }

        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];

            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                else if (quote == '"' && c == '\\' && i + 1 < command.Length && command[i + 1] == '"')
                    word.Append(command[++i]);
                else
                    word.Append(c);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                started = true;
            }
            else if (c is ';' or '&' or '|' or '\n' or '\r' or '(' or ')' or '{' or '}' or '`')
            {
                EndSegment();
            }
            else if (char.IsWhiteSpace(c) || c is '<' or '>')
            {
                EndWord();
            }
            else
            {
                word.Append(c);
                started = true;
            }
        }

        EndSegment();

        return segments;
    }
}
