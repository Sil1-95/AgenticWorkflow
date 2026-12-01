using AgenticWorkflow.Application.Evidence;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Application.Tests;

/// <summary>A runtime that observed every session run exactly <paramref name="commands"/>, in this order.</summary>
internal sealed class ObservedCommands(params string[] commands) : IExecutionEvidenceSource
{
    public Task BeginTurnAsync(AgentSessionId session, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ObservedTurnEvidence?> CollectTurnAsync(AgentSessionId session, CancellationToken cancellationToken = default)
        => Task.FromResult<ObservedTurnEvidence?>(Obs.Evidence([.. commands.Select((command, i) => Obs.Command($"tool-{i}", i, command, state: null))]));
}
