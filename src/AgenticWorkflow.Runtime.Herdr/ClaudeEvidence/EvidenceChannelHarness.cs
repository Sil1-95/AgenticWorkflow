using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

/// <summary>The workflow tools one session was given: the signals it may raise and the read of its task context. The meaning of each is common to every harness; only how a harness is told about them differs.</summary>
public sealed record ChannelOffers(
    bool Clarification = false,
    bool What = false,
    bool How = false,
    bool Reclassification = false,
    bool ReviewRequest = false,
    bool Review = false,
    bool ProveRequest = false,
    bool Prove = false,
    DelegationOrigin? Delegation = null,
    bool Handback = false,
    bool NoChange = false,
    bool Guard = false,
    bool TaskContext = false)
{
    /// <summary>Commands the session's guard refuses besides the product's own (<see cref="ProhibitedCommands"/>).</summary>
    public IReadOnlyList<string> AlsoProhibited { get; init; } = [];

    /// <summary>The candidate a prover's session judges (<see cref="Application.Execution.AgentSessionRequest.EvidenceCandidate"/>); null for every other session.</summary>
    public string? EvidenceCandidate { get; init; }

    /// <summary>True when the session has a tool to report to the workflow with.</summary>
    public bool AnySignal => Clarification || What || How || Reclassification || ReviewRequest || Review || ProveRequest || Prove || Delegation is not null || Handback || NoChange;

    /// <summary>True when the session has a workflow tool. <see cref="Guard"/> is not one: it is the harness asking before every tool, so the session can be locked.</summary>
    public bool Any => AnySignal || TaskContext;

    /// <summary>True when the workflow depends on the channel: the session has a workflow tool, or must be lockable. Observing its commands alone does not.</summary>
    public bool Required => Any || Guard;
}

/// <summary>What a harness needs to be pointed at: the file it is launched with (Claude: the settings file; Pi: the extension), and the MCP configuration file when it takes one.</summary>
public sealed record ChannelLaunchFiles(string LaunchFilePath, string? McpConfigPath);

/// <summary>
/// The harness-specific half of a session's evidence channel. The recording half (the channel directory, the per-session identity check, one record per observed
/// call, turn windows, collection, de-duplication) is the same for every harness and lives in <see cref="ClaudeEvidenceChannel"/>; this is only how one harness is told
/// about the channel, how its launch line is extended, and how its own report of how it started is checked. Signal MEANING is common; session ATTRIBUTION is
/// harness-specific, and it always ends in the same record carrying the harness's own session id.
/// </summary>
public interface IEvidenceChannelHarness
{
    /// <summary>True when a session of this harness cannot be launched safely without its channel (the channel is also how the launch is verified), so a channel that cannot be set up stops the launch instead of running without it.</summary>
    bool RequiresChannel { get; }

    /// <summary>
    /// True when the tool executions of a session given <paramref name="offers"/> are observed: its commands can be cited as evidence, and a configured check it ran can
    /// stand in for a controller run. False means nothing it runs is recorded, and the controller runs every check.
    /// </summary>
    bool ObservesExecutions(ChannelOffers offers);

    /// <summary>Writes whatever the harness needs into <paramref name="directory"/> (outside the workspace) and says which files it is launched with.</summary>
    ChannelLaunchFiles Prepare(string hookExecutable, string directory, ChannelOffers offers);

    /// <summary>The launch line with the channel's files added. <paramref name="nameSession"/> is false when the line already names or resumes the channel's conversation.</summary>
    IReadOnlyList<string> Augment(IReadOnlyList<string> argv, ChannelLaunchFiles files, string sessionId, bool nameSession);

    /// <summary>A problem, in words, when the launched session did not start as it was asked to (checked once it reports ready); null when it did or when there is nothing to check. May wait, boundedly, for the harness's own report.</summary>
    Task<string?> VerifyStartedAsync(string directory, string sessionId, ChannelOffers offers, CancellationToken cancellationToken);
}

/// <summary>
/// Claude Code: the channel is a session-only <c>--settings</c> file of hooks (observational, the start mark, and the one asked before a tool runs) plus a
/// session-only MCP configuration.
/// </summary>
/// <param name="hooksTimeout">How long to wait, once a session is ready, for it to show that it runs its hooks; 30 seconds when null.</param>
public sealed class ClaudeChannelHarness(TimeSpan? hooksTimeout = null) : IEvidenceChannelHarness
{
    private static readonly TimeSpan DefaultHooksTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HooksPoll = TimeSpan.FromMilliseconds(50);

    private readonly TimeSpan _hooksTimeout = hooksTimeout ?? DefaultHooksTimeout;

    public static ClaudeChannelHarness Instance { get; } = new();

    public bool RequiresChannel => false;

    public bool ObservesExecutions(ChannelOffers offers) => true;

    public ChannelLaunchFiles Prepare(string hookExecutable, string directory, ChannelOffers offers)
    {
        var settingsPath = Path.Combine(directory, ClaudeEvidenceFormat.SettingsFile);
        File.WriteAllText(settingsPath, ClaudeEvidenceChannel.SettingsJson(hookExecutable, directory, offers));

        string? mcpConfigPath = null;

        if (offers.Any)
        {
            mcpConfigPath = Path.Combine(directory, ClaudeEvidenceFormat.McpConfigFile);
            File.WriteAllText(mcpConfigPath, ClaudeEvidenceChannel.McpConfigJson(hookExecutable, directory));
        }

        return new ChannelLaunchFiles(settingsPath, mcpConfigPath);
    }

    public IReadOnlyList<string> Augment(IReadOnlyList<string> argv, ChannelLaunchFiles files, string sessionId, bool nameSession)
    {
        List<string> added = ["--settings", files.LaunchFilePath];

        // The workflow tools are a session-only MCP server (nothing global or project-level is written); the agent still needs the harness's permission
        // to call it, which the settings file grants for exactly those tools.
        if (files.McpConfigPath is not null)
            added.AddRange(["--mcp-config", files.McpConfigPath]);

        if (nameSession)
            added.AddRange(["--session-id", sessionId]);

        return [argv[0], .. added, .. argv.Skip(1)];
    }

    /// <summary>
    /// The settings file only asks for the hooks; a setting or a policy can still turn them off. So the session has to show it runs them (Claude Code starts the
    /// hooks of a starting session in the background, hence the wait).
    /// </summary>
    public async Task<string?> VerifyStartedAsync(string directory, string sessionId, ChannelOffers offers, CancellationToken cancellationToken)
    {
        if (!offers.Required)
            return null;

        var deadline = DateTime.UtcNow + _hooksTimeout;

        while (!HooksStartedHook.HasReported(directory))
        {
            if (DateTime.UtcNow >= deadline)
            {
                return "Claude Code did not run AgenticWorkflow's session hooks (are hooks disabled by 'disableAllHooks' or a managed policy, or can the hook program not be started?), "
                       + "so the session could neither report to the workflow nor be held back";
            }

            await Task.Delay(HooksPoll, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }
}
