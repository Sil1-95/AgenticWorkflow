namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

internal enum ShellCommandKind
{
    /// <summary>Nothing here is refused; the harness's ordinary permission handling decides.</summary>
    Ordinary,

    /// <summary>It runs AgenticWorkflow's own command line, whose operations are a person's.</summary>
    WorkflowControl,

    /// <summary>It runs one of the <see cref="ProhibitedCommands"/>.</summary>
    Prohibited,

    /// <summary>It runs Git other than in one of the supported inspection forms (<see cref="ReadOnlyGit"/>).</summary>
    UnsupportedGit,
}

/// <param name="Operation">The prohibited command the line runs; null unless the kind is <see cref="ShellCommandKind.Prohibited"/>.</param>
internal readonly record struct ShellCommandVerdict(ShellCommandKind Kind, string? Operation = null);

/// <summary>What a managed session's shell command line is, judged by the programs it runs (<see cref="ShellCommandLine"/>).</summary>
internal static class ShellCommandPolicy
{
    private const string WorkflowProgram = "aw";
    private const string WorkflowAssembly = "aw.dll";

    /// <param name="alsoProhibited">Commands this session refuses besides <see cref="ProhibitedCommands.Baseline"/>.</param>
    public static ShellCommandVerdict Classify(string? command, IReadOnlyList<string> alsoProhibited)
    {
        if (command is null)
            return new ShellCommandVerdict(ShellCommandKind.Ordinary);

        var invocations = ShellCommandLine.Invocations(command).ToList();

        // Said first: whatever else the line does, this part of it is a person's.
        if (invocations.Any(RunsWorkflowCli))
            return new ShellCommandVerdict(ShellCommandKind.WorkflowControl);

        var prohibited = ProhibitedCommands.Baseline.Concat(alsoProhibited).FirstOrDefault(operation => invocations.Any(invocation => Runs(invocation, operation)));

        if (prohibited is not null)
            return new ShellCommandVerdict(ShellCommandKind.Prohibited, prohibited);

        var composed = LockedShellCommand.IsComposed(command);

        return new ShellCommandVerdict(
            invocations.Any(invocation => IsUnsupportedGit(invocation, composed)) ? ShellCommandKind.UnsupportedGit : ShellCommandKind.Ordinary);
    }

    /// <summary>
    /// Git is supported only when the line is that one plain command (<see cref="LockedShellCommand.IsComposed"/>) in one of the listed forms; any other way of
    /// running it is not.
    /// </summary>
    private static bool IsUnsupportedGit(ShellInvocation invocation, bool composed)
        => invocation.Program == "git" && (composed || !invocation.IsPlain || !ReadOnlyGit.Supports(invocation.Arguments));

    private static bool RunsWorkflowCli(ShellInvocation invocation)
        => invocation.Program == WorkflowProgram
           || (invocation.Program == "dotnet" && invocation.Arguments.Any(argument => string.Equals(ShellCommandLine.FileOf(argument), WorkflowAssembly, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Whether the invocation is the operation: its program, followed (after the program's own options) by its subcommand.</summary>
    private static bool Runs(ShellInvocation invocation, string operation)
    {
        var words = operation.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (words.Length == 0 || !string.Equals(invocation.Program, words[0], StringComparison.OrdinalIgnoreCase))
            return false;

        return words.Length == 1
               || invocation.Arguments.SkipWhile(argument => argument.StartsWith('-')).Take(words.Length - 1).SequenceEqual(words.Skip(1), StringComparer.OrdinalIgnoreCase);
    }
}
