using AgenticWorkflow.Application.Execution;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// What a scripted Primary does when it proposes a HOW: it writes the change's design of one capability into the project, saying what the signal asks a person to decide, and
/// signals it. The change is the run's own, so the signal names it by <see cref="ScriptedWhat.Change"/> until the instructions say what it is.
/// </summary>
internal static class ScriptedHow
{
    public const string Capability = "feature";

    public const string Design = ScriptedWhat.Change + "/specs/" + Capability + "/design.md";

    public static AgentHowSignal Signal(string choice = "Write the symbol through a single helper?")
        => new([], $"Design: {choice}", [new AgentSurfaceDecision(choice, Design)]);

    /// <summary>What the design written for <paramref name="signal"/> says, which no message and no history carries.</summary>
    public static string Body(AgentHowSignal signal) => $"## Approach\n\nDetail only the design file states: {signal.Decisions.FirstOrDefault()?.Decision}\n";

    /// <summary>
    /// Writes the design <paramref name="signal"/> is about, under the change the agent was told of, and returns the signal naming it too. An agent that was told
    /// of no change has nowhere to write one, and reports the signal as it is.
    /// </summary>
    public static AgentHowSignal Author(AgentHowSignal signal, string workspace, IReadOnlyList<string> prompts)
    {
        if (ScriptedWhat.FindChange(prompts) is not { } change)
            return signal;

        var path = Path.Combine(workspace, change.Replace('/', Path.DirectorySeparatorChar), "specs", Capability, "design.md");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Body(signal));

        return signal with { Decisions = [.. signal.Decisions.Select(d => d with { Artifact = d.Artifact.Replace(ScriptedWhat.Change, change, StringComparison.Ordinal) })] };
    }
}
