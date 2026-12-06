using AgenticWorkflow.Application.Evidence;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Proofs;

namespace AgenticWorkflow.Application.Tests;

/// <summary>A runtime that observed every session run exactly <paramref name="commands"/>, in this order, and recorded each as citable against <see cref="Candidate"/>.</summary>
internal sealed class ObservedCommands(params string[] commands) : IExecutionEvidenceSource
{
    /// <summary>The candidate stamped on what is recorded; with none, nothing is citable (as for a session given no candidate).</summary>
    public Func<string?>? Candidate { get; set; }

    /// <summary>A problem with the record, which makes all of it untrustworthy.</summary>
    public string? Problem { get; set; }

    /// <summary>The evidence id of the command at <paramref name="index"/>, from 0.</summary>
    public static string IdOf(int index) => $"ev-{index + 1:x12}";

    public Task BeginTurnAsync(AgentSessionId session, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ObservedTurnEvidence?> CollectTurnAsync(AgentSessionId session, CancellationToken cancellationToken = default)
    {
        var evidence = Obs.Evidence([.. commands.Select((command, i) => Obs.Command($"tool-{i}", i, command, state: null))]);
        var candidate = Candidate?.Invoke();

        return Task.FromResult<ObservedTurnEvidence?>(evidence with
        {
            Problems = Problem is null ? [] : [Problem],
            Citable = candidate is null
                ? []
                : [.. commands.Select((command, i) => new CitableObservation(ProofEvidenceRefKind.Command, IdOf(i), candidate, Fixture.T0, command, "hello", new string('a', 64), 5, false, 12))],
        });
    }
}
