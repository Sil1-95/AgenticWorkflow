using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Core.Tests;

/// <summary>WHAT proposals as the history holds them: files by identity and a decision surface, without any file.</summary>
internal static class WhatTestData
{
    public static readonly SpecificationChange Change = new("openspec", "aw-test");

    public static readonly string ProposalPath = $"{Change.Directory}/proposal.md";

    public static readonly string DeltaPath = $"{Change.Directory}/specs/importer/spec.md";

    public const string CurrentPath = "openspec/specs/importer/spec.md";

    public const string DefaultChoice = "Retries on 429 and 503 with a bounded backoff?";

    /// <summary>A file whose digests follow from <paramref name="content"/>: the same content gives the same identities.</summary>
    public static WhatArtifact Artifact(string path, WhatArtifactRole role, string content = "content")
    {
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

        return new WhatArtifact(path, role, $"sha256:{digest}", $"text-sha256:{digest}");
    }

    public static WhatArtifactSet Set(string content = "content")
        => new(Change, [Artifact(ProposalPath, WhatArtifactRole.ChangeProposal), Artifact(DeltaPath, WhatArtifactRole.ChangeWhat, content)]);

    public static WhatProposal Offer(string choice = DefaultChoice, int turn = 1, string content = "content")
        => new(Set(content), new WhatDecisionSurface("The importer retries.", [new WhatDecision(choice, ProposalPath)]), turn);
}
