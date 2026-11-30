using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// A runtime's task context reader, in memory: it keeps what each session was last given to read, and reads it through the same pages an agent does.
/// </summary>
internal sealed class FakeTaskContext : IAgentTaskContextAccess
{
    private readonly Dictionary<AgentSessionId, TaskContextView> _current = [];

    /// <summary>Which sessions can read the context; all of them unless a test says otherwise.</summary>
    public Func<ProfileId, AgentSessionPurpose, bool> Supports { get; set; } = (_, _) => true;

    /// <summary>Every publication, in order, with how many turns had been sent when it was made.</summary>
    public List<(AgentSessionId Session, TaskContextView Context, int TurnsSent)> Published { get; } = [];

    /// <summary>How many turns the runtime has been sent; lets a publication be placed before the turn it serves.</summary>
    public Func<int> TurnsSent { get; set; } = () => 0;

    public Exception? FailPublish { get; set; }

    public bool CanReadTaskContext(ProfileId profile, AgentSessionPurpose purpose) => Supports(profile, purpose);

    public Task PublishTaskContextAsync(AgentSessionId session, TaskContextView context, CancellationToken cancellationToken)
    {
        if (FailPublish is { } failure)
            throw failure;

        _current[session] = context;
        Published.Add((session, context, TurnsSent()));
        return Task.CompletedTask;
    }

    /// <summary>What <paramref name="session"/> can read now.</summary>
    public TaskContextView Of(AgentSessionId session) => _current[session];

    /// <summary>Every page of one view, read the way an agent reads it: by following the cursor each page gives.</summary>
    public static IReadOnlyList<TaskContextPage> ReadAll(TaskContextView context, string? section = null, string? cursor = null)
    {
        var pages = new List<TaskContextPage>();

        do
        {
            var page = TaskContextPages.Read(context, section, cursor);
            pages.Add(page);
            cursor = page.NextCursor;
            Assert.True(pages.Count <= 10_000, "the pages do not end");
        }
        while (cursor is not null);

        return pages;
    }
}
