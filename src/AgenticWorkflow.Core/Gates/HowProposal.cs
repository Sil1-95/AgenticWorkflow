using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Core.Gates;

/// <summary>
/// The subject of a HOW gate: the design files that state how the task is to be implemented, by identity, and the bounded decision surface a person is asked
/// about. The design itself is in those files; nothing of their text is carried here.
/// <para>
/// It is immutable and carried by the gate that asks for approval, so what a human approved is exactly what the history identifies, replayable from any process.
/// <see cref="ContentHash"/> identifies what an approval binds: the HOW set's semantic identity, which covers the intent it was designed against, together
/// with the decision surface.
/// </para>
/// </summary>
public sealed record HowProposal
{
    public HowProposal(HowArtifactSet artifacts, DecisionSurface surface, int turn)
    {
        Artifacts = Guard.NotNull(artifacts, nameof(artifacts));
        Surface = Guard.NotNull(surface, nameof(surface));

        if (surface.Decisions.FirstOrDefault(d => artifacts.Find(d.Artifact) is null) is { } stray)
            throw new ArgumentException($"A decision points at '{stray.Artifact}', which is not part of the HOW set.", nameof(surface));

        if (turn < 1)
            throw new ArgumentOutOfRangeException(nameof(turn), turn, "Turns are numbered from 1.");

        Turn = turn;
    }

    public HowArtifactSet Artifacts { get; }

    public DecisionSurface Surface { get; }

    /// <summary>The 1-based agent turn (within its session) that proposed it. Operational correlation; it identifies no conversation.</summary>
    public int Turn { get; }

    /// <summary>SHA-256 (lowercase hex) of the HOW set's identity and the decision surface. The turn is not part of it.</summary>
    public string ContentHash => Surface.BindingHash(Artifacts.Identity.Value);
}
