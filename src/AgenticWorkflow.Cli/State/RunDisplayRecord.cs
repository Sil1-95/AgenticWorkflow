using System.Text.Json.Serialization;
using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Cli.State;

/// <summary>
/// Where a run's agents are shown: a task tab in a space of a person's Herdr app (<c>display.json</c>). It is written when a person asks, from that app, for work on the run, and
/// read when the next stretch of work starts. It holds no workflow state and decides nothing about the workflow; a run without it works in its own isolated core.
/// </summary>
internal sealed record RunDisplayRecord(
    [property: JsonPropertyName("displayVersion")] int Version,
    [property: JsonPropertyName("runId")] string RunId,
    [property: JsonPropertyName("session")] string Session,
    [property: JsonPropertyName("space")] string Space,
    [property: JsonPropertyName("tab")] string Tab)
{
    public const int CurrentVersion = 1;

    /// <summary>
    /// The record for showing <paramref name="runId"/> at <paramref name="target"/>. A task keeps one tab for as long as it is shown in the same space of the same core; asked to show
    /// elsewhere, it gets a new one.
    /// </summary>
    public static RunDisplayRecord For(TaskId runId, AgentDisplayTarget target, RunDisplayRecord? current)
    {
        var session = target.Session ?? throw new ArgumentException("A display target names its core.", nameof(target));
        var tab = current is null
            ? TabId(runId.Value)
            : current.Session == session && current.Space == target.Space ? current.Tab : TabId(Guid.NewGuid());

        return new RunDisplayRecord(CurrentVersion, runId.ToString(), session, target.Space, tab);
    }

    /// <summary>Whether the identifiers are ones that can safely name a core, a space and a tab.</summary>
    public bool IsUsable => AgentDisplayTarget.IsSession(Session) && AgentDisplayTarget.IsId(Space) && AgentDisplayTarget.IsId(Tab);

    private static string TabId(Guid id) => "tb" + id.ToString("N");
}
