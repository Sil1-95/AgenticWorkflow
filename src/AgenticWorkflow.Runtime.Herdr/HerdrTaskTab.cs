using System.Text.Json;
using AgenticWorkflow.Application.Execution;

namespace AgenticWorkflow.Runtime.Herdr;

/// <summary>
/// A tab of the person's own Herdr app in which one task's agents run visibly: the terminals are started on the app's core and labelled with this space and tab, so the app shows
/// them there, lists them as agents, and lets the person watch and type into the agent's own interface. Nothing about the workflow changes: what a person types there is input to the
/// agent, never a gate decision.
/// </summary>
/// <param name="Space">The Herdr space of the project.</param>
/// <param name="Tab">The tab of this task. A tab id the app does not know yet becomes a new tab.</param>
/// <param name="Task">The id of the task, which tells this task's terminals from every other terminal of the core.</param>
public sealed record HerdrTaskTab(string Space, string Tab, string Task);

/// <summary>One request to the core.</summary>
internal delegate Task<JsonElement> HerdrCall(string method, object parameters, CancellationToken cancellationToken);

/// <summary>
/// Where a runtime's terminals live and what becomes of them. Either the runtime's own isolated core, where a session's terminal ends with the session
/// (<see cref="IsolatedPlacement"/>), or a task tab of the person's app, where an agent that has finished stays visible (<see cref="TaskTabPlacement"/>).
/// </summary>
internal interface ITerminalPlacement
{
    /// <summary>The labels a terminal of this purpose carries in addition to the runtime's own.</summary>
    IReadOnlyDictionary<string, string> Labels(AgentSessionPurpose purpose);

    /// <summary>What a terminal's environment overrides of the core's.</summary>
    IReadOnlyDictionary<string, string> Environment { get; }

    /// <summary>Makes room for a new session of <paramref name="purpose"/>, or refuses to start one.</summary>
    Task PrepareLaunchAsync(HerdrCall core, AgentSessionPurpose purpose, CancellationToken cancellationToken);

    /// <summary>Waits until the agent can be given a prompt without it being mixed into work somebody else gave it.</summary>
    Task PrepareSendAsync(HerdrCall core, string terminal, CancellationToken cancellationToken);

    /// <summary>Whether the terminal of a session that is over is left in place rather than ended.</summary>
    Task<bool> KeepsAsync(HerdrCall core, string terminal, CancellationToken cancellationToken);
}

internal sealed class IsolatedPlacement : ITerminalPlacement
{
    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, string> Labels(AgentSessionPurpose purpose) => None;

    public IReadOnlyDictionary<string, string> Environment => None;

    public Task PrepareLaunchAsync(HerdrCall core, AgentSessionPurpose purpose, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task PrepareSendAsync(HerdrCall core, string terminal, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<bool> KeepsAsync(HerdrCall core, string terminal, CancellationToken cancellationToken) => Task.FromResult(false);
}

/// <summary>
/// The rules of a visible task tab. An agent at rest (it says idle, done or error) is left in its pane for the person; one that is working, waiting for a person or silent is ended
/// with its session, as it would be anywhere. Before the Primary's or the Worker's conversation is opened again, the pane that still holds it is closed, so one
/// conversation never has two processes; if somebody is using that pane right now, nothing is started.
/// </summary>
internal sealed class TaskTabPlacement(HerdrTaskTab tab, IReadOnlyDictionary<string, string> environment, TimeSpan busyTimeout, TimeSpan pollInterval) : ITerminalPlacement
{
    public const string SpaceLabel = "herdr.space";
    public const string TabLabel = "herdr.tab";
    public const string TaskLabel = "aw_run";
    public const string RoleLabel = "aw_role";

    public IReadOnlyDictionary<string, string> Environment => environment;

    public IReadOnlyDictionary<string, string> Labels(AgentSessionPurpose purpose) => new Dictionary<string, string>
    {
        [SpaceLabel] = tab.Space,
        [TabLabel] = tab.Tab,
        [TaskLabel] = tab.Task,
        [RoleLabel] = RoleOf(purpose),
    };

    /// <summary>The value of <see cref="RoleLabel"/>.</summary>
    public static string RoleOf(AgentSessionPurpose purpose) => purpose switch
    {
        AgentSessionPurpose.Primary => "primary",
        AgentSessionPurpose.Worker => "worker",
        AgentSessionPurpose.Review => "reviewer",
        AgentSessionPurpose.Prove => "prover",
        _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, "Unknown session purpose."),
    };

    public static bool IsAtRest(HerdrTerminal terminal) => terminal.IsLive && terminal.Status?.State is "idle" or "done" or "error";

    private static bool IsBusy(HerdrTerminal terminal) => terminal.IsLive && terminal.Status?.State is "working" or "blocked";

    public async Task PrepareLaunchAsync(HerdrCall core, AgentSessionPurpose purpose, CancellationToken cancellationToken)
    {
        // A reviewer or prover is always a new conversation: earlier ones stay where they are until the person closes them.
        if (purpose is not (AgentSessionPurpose.Primary or AgentSessionPurpose.Worker))
            return;

        var listed = await core(
            "terminal.list",
            new { labels = new Dictionary<string, string> { [TaskLabel] = tab.Task, [RoleLabel] = RoleOf(purpose) } },
            cancellationToken).ConfigureAwait(false);

        var earlier = listed.GetProperty("terminals").EnumerateArray().Select(HerdrTerminal.FromJson).Where(terminal => terminal.IsLive).ToList();

        if (earlier.FirstOrDefault(IsBusy) is { } busy)
        {
            throw new AgentRuntimeException(
                $"the task's {(purpose == AgentSessionPurpose.Worker ? "Worker" : "Primary")} in terminal {busy.Address} is still {(busy.Status!.State == "blocked" ? "waiting for you" : "working")}; "
                + "the same conversation is never run twice, so nothing was started. Let it finish (or close its pane), then continue the task");
        }

        // A terminal that never said what it is doing is not an agent holding the conversation (for example the shell Herdr leaves where a program was lost): it is left alone.
        foreach (var terminal in earlier.Where(IsAtRest))
            await HerdrTaskTerminals.EndAsync(core, terminal.Address, cancellationToken).ConfigureAwait(false);
    }

    public async Task PrepareSendAsync(HerdrCall core, string terminal, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + busyTimeout;

        while (HerdrTerminal.FromJson(await core("terminal.get", new { terminal }, cancellationToken).ConfigureAwait(false)) is { IsLive: true, Status.State: "working" })
        {
            if (DateTimeOffset.UtcNow >= deadline)
                throw new AgentRuntimeException($"the agent was still working on something else after {busyTimeout.TotalMinutes:0} minutes, so the next prompt was not sent");

            await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<bool> KeepsAsync(HerdrCall core, string terminal, CancellationToken cancellationToken)
    {
        try
        {
            return IsAtRest(HerdrTerminal.FromJson(await core("terminal.get", new { terminal }, cancellationToken).ConfigureAwait(false)));
        }
        catch (HerdrCommandException e) when (e.Kind == "not_found")
        {
            return false;
        }
    }
}
