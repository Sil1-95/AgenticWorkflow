using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Tests;

/// <summary>The design files of the fixture task, as a Primary writes them before it proposes the HOW.</summary>
internal static class HowFixtures
{
    public static readonly string Design = $"{WhatFixtures.Change}/specs/greeting/design.md";

    public const string CurrentDesign = "openspec/specs/greeting/design.md";

    public const string DefaultApproach = "Rename in place and keep a forwarding alias for one release.";

    public const string DefaultChoice = "Keep a forwarding GetMeal() alias for one release?";

    public static string DesignText(string approach = DefaultApproach) => $"## Approach\n\n{approach}\n";

    /// <summary>Writes the change's design, which is all a HOW set needs.</summary>
    public static void Write(FakeWorkspace workspace, string approach = DefaultApproach, SpecificationLayout? layout = null)
        => workspace.Files[DesignOf(layout)] = DesignText(approach);

    /// <summary>The signal that says the design of <paramref name="layout"/>'s change is ready, with one decision stated in it.</summary>
    public static AgentHowSignal Signal(string choice = DefaultChoice, SpecificationLayout? layout = null, params string[] baseDesigns)
        => new(baseDesigns, "Old callers keep working.", [new AgentSurfaceDecision(choice, DesignOf(layout))]);

    /// <summary>A proposal as the history holds it, designed against <paramref name="basis"/>, for tests that record gates without any file.</summary>
    public static HowProposal Offer(HowBasis basis, string choice = DefaultChoice, int turn = 1)
    {
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Design)));
        var set = new HowArtifactSet(WhatFixtures.Layout.Change, basis, [new HowArtifact(Design, HowArtifactRole.ChangeHow, $"sha256:{digest}", $"text-sha256:{digest}")]);

        return new HowProposal(set, new DecisionSurface(null, [new SurfaceDecision(choice, Design)]), turn);
    }

    private static string DesignOf(SpecificationLayout? layout) => $"openspec/changes/{(layout ?? WhatFixtures.Layout).ActiveChange}/specs/greeting/design.md";
}
