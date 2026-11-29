using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Core.Gates;

/// <summary>
/// The subject of a WHAT gate: the files that state what the task is to achieve, by identity, and the bounded decision surface a person is asked about. The
/// WHAT itself is in those files; nothing of their text is carried here.
/// <para>
/// It is immutable and carried by the gate that asks for approval, so what a human approved is exactly what the history identifies, replayable from any process.
/// <see cref="ContentHash"/> identifies what an approval binds: the WHAT set's semantic identity together with the decision surface.
/// </para>
/// </summary>
public sealed record WhatProposal
{
    public WhatProposal(WhatArtifactSet artifacts, WhatDecisionSurface surface, int turn)
    {
        Artifacts = Guard.NotNull(artifacts, nameof(artifacts));
        Surface = Guard.NotNull(surface, nameof(surface));

        if (surface.Decisions.FirstOrDefault(d => artifacts.Find(d.Artifact) is null) is { } stray)
            throw new ArgumentException($"A decision points at '{stray.Artifact}', which is not part of the WHAT set.", nameof(surface));

        if (turn < 1)
            throw new ArgumentOutOfRangeException(nameof(turn), turn, "Turns are numbered from 1.");

        Turn = turn;
    }

    public WhatArtifactSet Artifacts { get; }

    public WhatDecisionSurface Surface { get; }

    /// <summary>The 1-based agent turn (within its session) that proposed it. Operational correlation; it identifies no conversation.</summary>
    public int Turn { get; }

    /// <summary>
    /// SHA-256 (lowercase hex) of the WHAT set's identity and the decision surface, each part length-prefixed in a fixed order. The turn is not part of it.
    /// </summary>
    public string ContentHash
    {
        get
        {
            var canonical = new StringBuilder();

            void Part(string name, string? text) => canonical.Append(name).Append(':').Append(text?.Length ?? -1).Append(':').Append(text).Append('\n');

            Part("set", Artifacts.Identity.Value);
            Part("summary", Surface.Summary);

            foreach (var decision in Surface.Decisions)
            {
                Part("decision", decision.Choice);
                Part("artifact", SpecificationPaths.Identity(decision.Artifact));
                Part("section", decision.Section);
            }

            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
        }
    }
}
