namespace AgenticWorkflow.Application.Controller;

/// <summary>
/// Where a person wants to watch the agents of the work a request starts: a space of their own Herdr app. It is a matter of display only. It grants nothing, decides nothing and is no
/// part of the task's record of work: every gate, revision and check applies to a shown agent exactly as to any other.
/// </summary>
public sealed record AgentDisplayTarget
{
    private const int MaxLength = 64;

    /// <summary>The core the app runs on (its <c>HC_SESSION</c>, <c>default</c> for the ordinary one). <c>aw ctl send</c> fills in the caller's own when a request omits it.</summary>
    public string? Session { get; init; }

    /// <summary>The id of the space, as the app names it.</summary>
    public required string Space { get; init; }

    public static bool IsSession(string? text)
        => !string.IsNullOrEmpty(text) && text.Length <= MaxLength && char.IsAsciiLetterOrDigit(text[0]) && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>A space or tab id of this machine's core: no path separator, so never a space of another machine.</summary>
    public static bool IsId(string? text)
        => !string.IsNullOrEmpty(text) && text.Length <= MaxLength && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}

/// <summary>A request that starts a stretch of agent work, and so may say where that work is shown.</summary>
public abstract record AgentWorkRequest : ControllerRequest
{
    /// <summary>Absent: the task keeps where it was last shown; a task that was never shown works in an isolated core of its own.</summary>
    public AgentDisplayTarget? Display { get; init; }
}
