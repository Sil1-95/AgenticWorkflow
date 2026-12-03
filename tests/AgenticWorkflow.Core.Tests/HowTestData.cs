using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Core.Tests;

/// <summary>HOW proposals as the history holds them: design files by identity, what they were designed against and a decision surface, without any file.</summary>
internal static class HowTestData
{
    public static readonly string DesignPath = $"{WhatTestData.Change.Directory}/specs/importer/design.md";

    public const string CurrentPath = "openspec/specs/importer/design.md";

    public const string DefaultChoice = "A retry policy object instead of an inline loop?";

    /// <summary>A basis no history holds, for a proposal that must be refused for want of what it names.</summary>
    public static HowBasis Unapproved()
        => new(new SemanticRevisionId(Guid.NewGuid()), new WhatBasis(new GateId(Guid.NewGuid()), new SemanticRevisionId(Guid.NewGuid()), WhatTestData.Set().Identity));

    /// <summary>A file whose digests follow from <paramref name="content"/>: the same content gives the same identities.</summary>
    public static HowArtifact Artifact(string path, HowArtifactRole role, string content = "design")
    {
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

        return new HowArtifact(path, role, $"sha256:{digest}", $"text-sha256:{digest}");
    }

    public static HowArtifactSet Set(HowBasis basis, string content = "design")
        => new(WhatTestData.Change, basis, [Artifact(DesignPath, HowArtifactRole.ChangeHow, content)]);

    public static HowProposal Offer(HowBasis basis, string choice = DefaultChoice, int turn = 1, string content = "design")
        => new(Set(basis, content), new DecisionSurface("The importer retries through a policy.", [new SurfaceDecision(choice, DesignPath)]), turn);

    /// <summary>A proposal designed against what stands in <paramref name="stream"/> now, or against what it does not hold while its WHAT is unapproved.</summary>
    public static HowProposal OfferOn(TaskStream stream, string choice = DefaultChoice, int turn = 1, string content = "design")
        => Offer(stream.State.CurrentHowBasis ?? Unapproved(), choice, turn, content);

    /// <summary>Proposes a WHAT and approves it, both at <paramref name="at"/>.</summary>
    public static Gate ApproveWhat(TaskStream stream, DateTimeOffset at, string choice = WhatTestData.DefaultChoice)
    {
        var gate = stream.OpenWhatGate(new GateId(Guid.NewGuid()), WhatTestData.Offer(choice), at);
        stream.ApproveWhat(gate.Id, at);

        return gate;
    }
}
