using System.Text.RegularExpressions;
using AgenticWorkflow.Application.Execution;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// What a scripted Primary does when it proposes a WHAT: it writes the change's proposal and one specification into the project, where its instructions told it
/// to, and signals them. The change is the run's own, so the signal names it by <see cref="Change"/> until the instructions say what it is.
/// </summary>
internal static partial class ScriptedWhat
{
    /// <summary>Stands for the change's directory in a scripted signal.</summary>
    public const string Change = "{change}";

    public const string Proposal = Change + "/proposal.md";

    public const string Requirement = "The symbol SHALL be present under src/.";

    public static AgentWhatSignal Signal(string choice = "Expose AW_SCRIPTED_SYMBOL from src/Feature.txt?")
        => new([], $"In short: {choice}", [new AgentSurfaceDecision(choice, Proposal)]);

    /// <summary>The directory of the change the latest prompt that names one names.</summary>
    public static string ChangeIn(IReadOnlyList<string> prompts)
        => FindChange(prompts) ?? throw new InvalidOperationException("No prompt names a change.");

    /// <summary>As <see cref="ChangeIn"/>, or null when no prompt names a change.</summary>
    public static string? FindChange(IReadOnlyList<string> prompts)
        => prompts.Reverse().Select(p => ChangeDirectory().Match(p)).FirstOrDefault(m => m.Success)?.Value;

    /// <summary>Writes the files <paramref name="signal"/> is about, under the change the agent was told of, and returns the signal naming it too.</summary>
    public static AgentWhatSignal Author(AgentWhatSignal signal, string workspace, IReadOnlyList<string> prompts)
    {
        var change = ChangeIn(prompts);

        Write(workspace, $"{change}/proposal.md", $"## Why\n\n{signal.Decisions.FirstOrDefault()?.Decision}\n");

        if (!File.Exists(Full(workspace, $"{change}/specs/feature/spec.md")))
            Write(workspace, $"{change}/specs/feature/spec.md", $"## ADDED Requirements\n\n### Requirement: Symbol\n\n{Requirement}\n");

        return signal with { Decisions = [.. signal.Decisions.Select(d => d with { Artifact = d.Artifact.Replace(Change, change, StringComparison.Ordinal) })] };
    }

    private static string Full(string workspace, string relative) => Path.Combine(workspace, relative.Replace('/', Path.DirectorySeparatorChar));

    private static void Write(string workspace, string relative, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(workspace, relative))!);
        File.WriteAllText(Full(workspace, relative), content);
    }

    [GeneratedRegex("openspec/changes/aw-[0-9a-f]{32}")]
    private static partial Regex ChangeDirectory();
}
