namespace AgenticWorkflow.Runtime.Herdr;

/// <summary>
/// What no managed agent session may run, whichever harness it is and whichever ordinary shell form invokes it: the one list behind Claude Code's deny rules and
/// AgenticWorkflow's own guard (<see cref="ClaudeEvidence.ToolGuardHook"/>). An entry is a program, optionally followed by the subcommand that is refused; a project
/// cannot allow one again. The workflow's own command line is refused separately, because it is a person's rather than prohibited. This is a list of known direct
/// commands, not a sandbox: a program an agent is allowed to run can still change the repository or open a connection by itself.
/// </summary>
public static class ProhibitedCommands
{
    private const string RulePrefix = "Bash(";
    private const string RuleSuffix = ":*)";

    /// <summary>Git changes to the index, history, branches, remotes and configuration, .NET publishing, and the download programs.</summary>
    public static IReadOnlyList<string> Programs { get; } =
    [
        "git add",
        "git commit",
        "git push",
        "git pull",
        "git fetch",
        "git clone",
        "git checkout",
        "git switch",
        "git branch",
        "git merge",
        "git rebase",
        "git reset",
        "git restore",
        "git clean",
        "git stash",
        "git tag",
        "git remote",
        "git config",
        "dotnet nuget",
        "dotnet publish",
        "dotnet pack",
        "curl",
        "wget",
    ];

    /// <summary>PowerShell's own download commands and their short names.</summary>
    public static IReadOnlyList<string> PowerShellDownloads { get; } = ["Invoke-WebRequest", "iwr", "Invoke-RestMethod", "irm"];

    /// <summary>Everything every session refuses.</summary>
    public static IReadOnlyList<string> Baseline { get; } = [.. Programs, .. PowerShellDownloads];

    /// <summary>
    /// The commands a session's deny rules (<c>Bash(flutter pub:*)</c>) refuse beyond the baseline and the workflow's own command line, as the guard is told them.
    /// </summary>
    public static IReadOnlyList<string> AddedBy(IEnumerable<string> denyRules)
    {
        ArgumentNullException.ThrowIfNull(denyRules);

        return
        [
            .. denyRules
                .Except(ClaudeCodeToolPolicy.WorkflowCliDeniedTools, StringComparer.Ordinal)
                .Where(rule => rule.StartsWith(RulePrefix, StringComparison.Ordinal) && rule.EndsWith(RuleSuffix, StringComparison.Ordinal))
                .Select(rule => rule[RulePrefix.Length..^RuleSuffix.Length])
                .Except(Baseline, StringComparer.OrdinalIgnoreCase)
                .Distinct(StringComparer.Ordinal),
        ];
    }
}
