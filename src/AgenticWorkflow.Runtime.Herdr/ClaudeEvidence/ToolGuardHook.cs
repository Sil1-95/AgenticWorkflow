using System.Text.Json;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

/// <summary>
/// The body of the hook process a harness asks BEFORE a tool of a managed session runs (Claude Code's <c>PreToolUse</c>; Pi's extension asks the same way
/// before a tool call). It refuses four things, whatever the harness's permission mode, allow rules or a person's approval would have said:
/// <list type="bullet">
/// <item>in every session, a shell command that runs AgenticWorkflow's own command line (<see cref="ShellCommandPolicy"/>): approving, accepting and the other
/// control operations are a person's, so a permission approval must not turn into one;</item>
/// <item>in every session, a shell command that runs one of the <see cref="ProhibitedCommands"/>, or one the session was launched refusing besides;</item>
/// <item>in every session, a shell command that runs Git other than in a supported inspection form (<see cref="ReadOnlyGit"/>), so that a native permission prompt
/// never decides about Git;</item>
/// <item>while the controller's lock in the session's channel holds the project still, every tool that could change it: only reading and searching, the workflow's
/// own tools, the shell commands <see cref="LockedShellCommand"/> recognises and a file tool writing what the lock's <see cref="WriteAuthority"/> permits
/// (<see cref="LockedFileWrite"/>) are let through; while the lock only fences files, a file tool writing what that authority does not permit.</item>
/// </list>
/// It never grants anything: a tool it does not refuse goes on to the harness's ordinary permission handling, and then it prints nothing. What it cannot read is
/// refused.
/// </summary>
public static class ToolGuardHook
{
    /// <summary>The argument after the channel directory that starts the hook executable in this mode.</summary>
    public const string ModeArgument = "--guard";

    /// <summary>The harness's exit code for "do not run the tool", used when the hook itself fails and so cannot answer.</summary>
    public const int RefusalExitCode = 2;

    private const string ContractRefusalStart =
        "AgenticWorkflow: changes are locked until the Proof Contract is recorded, so this tool was refused and nothing was changed. Call request_prove first. ";

    private const string LockedRefusalEnd =
        "Until then you can read and search, use the workflow tools, and run one plain command at a time (read-only git such as status, diff, log, show, grep and ls-files, "
        + "or a configured check exactly as written); pipes, redirections and chained commands are refused.";

    /// <summary>Why a project held still refuses a call, naming what comes next: a stage that awaits approval, and otherwise the Proof Contract.</summary>
    private static string LockRefusalUnder(WriteAuthority permitted)
    {
        var start = permitted.Awaited switch
        {
            AwaitedStage.What => StageRefusalStart("WHAT", AgentWhatSignal.ToolName),
            AwaitedStage.How => StageRefusalStart("HOW", AgentHowSignal.ToolName),
            _ => ContractRefusalStart,
        };
        var writable = permitted.Authoring is not null ? $"Before that, {Writable(permitted)} " : string.Empty;

        return $"{start}{writable}{LockedRefusalEnd}";
    }

    private static string StageRefusalStart(string stage, string proposalTool)
        => $"AgenticWorkflow: changes are locked while this task's {stage} is not approved, so this tool was refused and nothing was changed. "
           + $"The {stage} comes first: finish it and propose it with {proposalTool}. The Proof Contract comes after the approvals. ";

    private static string Writable(WriteAuthority permitted)
    {
        var layout = permitted.Authoring!;

        return $"your file tools may write only the specification artifacts of the change '{layout.ActiveChange}' ({permitted.Approved.WritableChangeFiles()} under {layout.Root}/changes/{layout.ActiveChange}/).";
    }

    private static string FenceRefusal(WriteAuthority permitted)
        => permitted.Authoring is not null
            ? $"AgenticWorkflow: implementation is not permitted in this turn, so this file tool was refused and nothing was changed. In this turn {Writable(permitted)}"
            : "AgenticWorkflow: you may not change files in this turn, so this tool was refused and nothing was changed.";

    private static string ControllerOwnedRefusal(ApprovedSpecification approved)
    {
        var report = approved.HasFlag(ApprovedSpecification.How)
            ? $"If the design must change, report it with {AgentReclassificationSignal.ToolName} (stage \"how\"); if the requirement itself must change, with stage \"what\"."
            : $"If the requirement itself must change, report it with {AgentReclassificationSignal.ToolName} (stage \"what\").";

        return $"AgenticWorkflow: {approved.ControllerOwnedFiles()} are controller-owned, so this file tool was refused and nothing was changed. {report}";
    }

    private const string HumanControlRefusal =
        "AgenticWorkflow: its control operations (accept, approve, answer, request changes, bind, abort, project configuration) are a person's, so an agent may not "
        + "run the aw command line in any form, and nothing was run. Use your AgenticWorkflow tools to ask, propose or report; a person decides.";

    private const string UnreadableRefusal = "AgenticWorkflow: this tool call could not be checked, so it was refused.";

    private static string ProhibitedRefusal(string operation)
        => $"AgenticWorkflow: '{operation}' is not allowed in an AgenticWorkflow-managed agent session, so nothing was run. No approval allows it: do not try it in another "
           + "form, carry on without it.";

    private const string UnsupportedGitRefusal =
        "AgenticWorkflow: this form of Git is not supported in an AgenticWorkflow-managed agent session, so nothing was run. No approval allows it. To look at the "
        + "repository, run git by itself in a plain form such as git status, git diff --stat, git log --oneline -n 5, git show, git grep -n <pattern>, git ls-files, "
        + "git rev-parse HEAD or git blame <path>.";

    private static readonly HashSet<string> InspectionTools =
        new(StringComparer.Ordinal)
        {
            // Claude Code
            "Read", "Glob", "Grep", "LS", "LSP", "NotebookRead", "TodoWrite", "TaskCreate", "TaskUpdate", "TaskGet", "TaskList", "TaskOutput", "BashOutput",
            "ToolSearch", "AskUserQuestion",

            // Pi
            "read", "grep", "find", "ls",
        };

    /// <summary>The tools of either harness that write the file they name.</summary>
    private static readonly HashSet<string> FileWriteTools = new(StringComparer.Ordinal) { "Write", "Edit", "MultiEdit", "NotebookEdit", "write", "edit" };

    /// <summary>The tools of either harness that run a shell command.</summary>
    private static readonly HashSet<string> ShellTools = new(StringComparer.Ordinal) { "Bash", "PowerShell", "Monitor", "bash", "powershell" };

    /// <summary>The names of <see cref="ShellTools"/> Claude Code has, as one hook matcher: all a session that cannot be locked needs to be asked about.</summary>
    internal const string ClaudeShellMatcher = "Bash|PowerShell|Monitor";

    /// <summary>The shell tools a locked session may use for a recognised command (a monitor runs on after its turn, so it is not one).</summary>
    private static readonly HashSet<string> LockedShellTools = new(StringComparer.Ordinal) { "Bash", "PowerShell", "bash", "powershell" };

    /// <param name="alsoProhibited">Commands this session refuses besides the product's own, as the harness was launched to say them on every call.</param>
    /// <returns>Always 0: the answer is the document printed, if any.</returns>
    public static async Task<int> RunAsync(
        string channelDirectory,
        TextReader stdin,
        TextWriter stdout,
        IReadOnlyList<string>? alsoProhibited = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stdin);
        ArgumentNullException.ThrowIfNull(stdout);

        string? refusal;

        try
        {
            refusal = Judge(channelDirectory, await stdin.ReadToEndAsync(cancellationToken).ConfigureAwait(false), alsoProhibited ?? []);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            refusal = UncheckedRefusal(channelDirectory);
        }

        if (refusal is not null)
        {
            await stdout.WriteLineAsync(JsonSerializer.Serialize(new
            {
                hookSpecificOutput = new { hookEventName = "PreToolUse", permissionDecision = "deny", permissionDecisionReason = refusal },
            })).ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Why the tool call may not run, or null.</summary>
    private static string? Judge(string channelDirectory, string payload, IReadOnlyList<string> alsoProhibited)
    {
        // The command rules need nothing but the call: they hold for an agent left at rest in its terminal, whose channel is gone.
        var unreadable = UncheckedRefusal(channelDirectory);

        using var document = JsonDocument.Parse(payload);

        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object || Text(root, "tool_name") is not { } tool)
            return unreadable;

        var input = root.TryGetProperty("tool_input", out var given) ? given : default;
        var command = ShellTools.Contains(tool) ? Text(input, "command") : null;

        var verdict = ShellCommandPolicy.Classify(command, alsoProhibited);

        // Before the lock: unlocking would allow neither.
        if (verdict.Kind == ShellCommandKind.WorkflowControl)
            return HumanControlRefusal;

        if (verdict.Kind == ShellCommandKind.Prohibited)
            return ProhibitedRefusal(verdict.Operation!);

        if (verdict.Kind == ShellCommandKind.UnsupportedGit)
            return UnsupportedGitRefusal;

        var held = ImplementationLock.Read(channelDirectory);

        if (held is null || InspectionTools.Contains(tool) || tool.StartsWith(ClaudeEvidenceFormat.ToolPrefix, StringComparison.Ordinal))
            return null;

        var holdsStill = held is { IsImplementation: false, RestrictsCommands: true };

        // Only files are fenced: every other tool goes on to the harness's ordinary permission handling.
        if (!holdsStill && !FileWriteTools.Contains(tool))
            return null;

        if (!holdsStill || !LockedShellTools.Contains(tool))
        {
            if (Config(channelDirectory) is not { } channel)
                return unreadable;

            var cwd = Text(root, "cwd");

            if (held.IsImplementation)
                return LockedFileWrite.WritesControllerOwned(held, tool, input, cwd, channel.Workspace) ? ControllerOwnedRefusal(held.Approved) : null;

            if (held.Authoring is not null && LockedFileWrite.IsAllowed(held, tool, input, cwd, channel.Workspace))
                return null;

            return holdsStill ? LockRefusalUnder(held) : FenceRefusal(held);
        }

        return Config(channelDirectory) is { } config && LockedShellCommand.IsAllowed(command, Text(root, "cwd"), config.Workspace, config.Candidates)
            ? null
            : LockRefusalUnder(held);
    }

    /// <summary>Why a call that cannot be checked is refused: as the lock that holds the project still says, if one does.</summary>
    private static string UncheckedRefusal(string channelDirectory)
        => ImplementationLock.Read(channelDirectory) is { IsImplementation: false, RestrictsCommands: true } held ? LockRefusalUnder(held) : UnreadableRefusal;

    private static ChannelConfig? Config(string channelDirectory)
        => JsonSerializer.Deserialize<ChannelConfig>(File.ReadAllText(Path.Combine(channelDirectory, ClaudeEvidenceFormat.ConfigFile)), ClaudeEvidenceFormat.Json);

    private static string? Text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>
/// The controller's lock of one session, as a file in that session's channel (outside the workspace): it records the <see cref="WriteAuthority"/> the session is
/// held to. Absent means nothing is narrowed.
/// </summary>
internal static class ImplementationLock
{
    public const string FileName = "implementation.lock";

    public static string PathIn(string channelDirectory) => Path.Combine(channelDirectory, FileName);

    public static bool IsSet(string channelDirectory) => File.Exists(PathIn(channelDirectory));

    /// <summary>Whether the lock in place holds the project still, the agent's commands included.</summary>
    public static bool HoldsStill(string channelDirectory) => Read(channelDirectory) is { IsImplementation: false, RestrictsCommands: true };

    /// <summary>An unrestricted authority removes the lock; any other is recorded in it.</summary>
    public static void Set(string channelDirectory, WriteAuthority authority)
    {
        if (authority.IsUnrestricted)
        {
            File.Delete(PathIn(channelDirectory));
            return;
        }

        var layout = authority.Authoring ?? authority.Frozen;
        var recorded = new Recorded(
            authority.IsImplementation,
            authority.RestrictsCommands,
            layout?.Root,
            layout?.ActiveChange,
            authority.ProtectedPaths,
            authority.Approved,
            authority.Awaited);

        File.WriteAllText(PathIn(channelDirectory), JsonSerializer.Serialize(recorded, ClaudeEvidenceFormat.Json));
    }

    /// <summary>The authority the lock records, or null when there is no lock. A lock that cannot be read permits nothing and holds the project still.</summary>
    public static WriteAuthority? Read(string channelDirectory)
    {
        if (!IsSet(channelDirectory))
            return null;

        try
        {
            if (JsonSerializer.Deserialize<Recorded>(File.ReadAllText(PathIn(channelDirectory)), ClaudeEvidenceFormat.Json) is not { } recorded)
                return WriteAuthority.None;

            // A record that does not say what is approved, in terms known here, permits nothing: it is never read as "nothing is approved".
            if (recorded.Approved is not { } approved || !approved.IsKnown())
                return WriteAuthority.None;

            var layout = recorded.Root is null ? null : new SpecificationLayout(recorded.Root, recorded.ActiveChange);

            if (recorded.Implementation)
                return layout is null ? WriteAuthority.None : WriteAuthority.ImplementationKeepingSpecification(layout, approved);

            var permitted = layout is null ? WriteAuthority.None : WriteAuthority.SpecificationAuthoring(layout, recorded.ProtectedPaths, approved);
            var authority = permitted.Awaiting(recorded.Awaited);

            return recorded.RestrictsCommands ? authority : authority.AllowingCommands();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return WriteAuthority.None;
        }
    }

    private sealed record Recorded(
        bool Implementation,
        bool RestrictsCommands,
        string? Root,
        string? ActiveChange,
        IReadOnlyList<string> ProtectedPaths,
        ApprovedSpecification? Approved,
        AwaitedStage Awaited);
}
