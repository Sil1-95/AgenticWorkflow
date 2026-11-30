using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Tests;

/// <summary>The specification files of the fixture task, as a Primary writes them before it proposes the WHAT.</summary>
internal static class WhatFixtures
{
    /// <summary>The layout the controller gives the fixture task.</summary>
    public static readonly SpecificationLayout Layout = SpecificationLayout.ForTask(Fixture.TaskOne);

    public static readonly string Change = $"openspec/changes/{Layout.ActiveChange}";

    public static readonly string Proposal = $"{Change}/proposal.md";

    public static readonly string Delta = $"{Change}/specs/greeting/spec.md";

    public const string CurrentSpec = "openspec/specs/greeting/spec.md";

    public const string DefaultChoice = "Rename GetMeal() to GetFood() everywhere it is public?";

    /// <summary>A proposal as the history holds it, for tests that record gates without any file.</summary>
    public static WhatProposal Offer(string choice = DefaultChoice, int turn = 1)
        => new(
            new WhatArtifactSet(Layout.Change, [Identified(Proposal, WhatArtifactRole.ChangeProposal), Identified(Delta, WhatArtifactRole.ChangeWhat)]),
            new DecisionSurface(null, [new SurfaceDecision(choice, Proposal)]),
            turn);

    private static WhatArtifact Identified(string path, WhatArtifactRole role)
    {
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)));

        return new WhatArtifact(path, role, $"sha256:{digest}", $"text-sha256:{digest}");
    }

    /// <summary>Writes the change's proposal and one specification delta, which is all a WHAT set needs.</summary>
    public static void Seed(FakeWorkspace workspace, SpecificationLayout? layout = null)
    {
        var change = $"openspec/changes/{(layout ?? Layout).ActiveChange}";
        workspace.Files[$"{change}/proposal.md"] = "## Why\n\nCallers expect GetFood().\n";
        workspace.Files[$"{change}/specs/greeting/spec.md"] = "## MODIFIED Requirements\n\n### Requirement: Greeting\n\nThe method SHALL be GetFood().\n";
    }

    /// <summary>The signal that says the files of <paramref name="layout"/>'s change are ready, with one decision stated in its proposal.</summary>
    public static AgentWhatSignal Signal(string choice = DefaultChoice, SpecificationLayout? layout = null, params string[] baseSpecs)
        => new(baseSpecs, "The method is renamed.", [new AgentSurfaceDecision(choice, $"openspec/changes/{(layout ?? Layout).ActiveChange}/proposal.md")]);
}

/// <summary>The run's preserved copies, in memory, with the failures a store on disk can have.</summary>
internal sealed class FakeSpecificationSnapshots : ISpecificationSnapshotStore
{
    public Dictionary<string, byte[]> Kept { get; } = [];

    /// <summary>When set, nothing can be preserved.</summary>
    public Exception? FailPreserve { get; set; }

    /// <summary>Runs once, while a candidate is being preserved: how a file changes under a gate that is about to open.</summary>
    public Action? OnPreserve { get; set; }

    public Task PreserveAsync(TaskId taskId, IReadOnlyList<SpecificationDocument> documents, CancellationToken cancellationToken = default)
    {
        if (FailPreserve is { } failure)
            throw failure;

        foreach (var document in documents)
            Kept[document.Content.BytesDigest] = document.Bytes.ToArray();

        var hook = OnPreserve;
        OnPreserve = null;
        hook?.Invoke();

        return Task.CompletedTask;
    }

    public Task<byte[]> ReadAsync(TaskId taskId, string bytesDigest, CancellationToken cancellationToken = default)
        => Kept.TryGetValue(bytesDigest, out var bytes) && bytesDigest == "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes))
            ? Task.FromResult(bytes)
            : throw new SpecificationSnapshotUnavailableException($"the preserved copy of {bytesDigest} is missing or altered");
}
