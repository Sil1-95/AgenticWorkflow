using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Direct;

/// <summary>
/// Everything agents are told about the WHAT, in one place: how it is written as project files, how it is proposed, and the compact anchor that points at an
/// approved one. The text of a specification is never sent in a message: agents read the project's files.
/// </summary>
internal static class WhatText
{
    /// <summary>How the WHAT is written as files and then proposed.</summary>
    public static string Authoring(SpecificationLayout layout)
    {
        var change = layout.Change;

        return $"Write the WHAT as project files, state intent and externally visible outcomes only (no implementation steps or design), and be complete but concise: "
               + $"`{change.Directory}/proposal.md` (why, and what changes), and for each capability it changes `{change.Directory}/specs/<capability>/spec.md` "
               + "(what must hold, under `## ADDED Requirements`, `## MODIFIED Requirements` or `## REMOVED Requirements`, as `### Requirement:` entries with `#### Scenario:` examples). "
               + $"Read the current specifications under `{change.CurrentDirectory}/` that are relevant; never edit them.";
    }

    /// <summary>How the files that were written are proposed.</summary>
    public static string Submission()
        => $"Then call the {AgentWhatSignal.ToolName} tool once with base_specs (the relevant current specification files, an empty list for a new capability), a short summary, "
           + "and the decisions that are a person's to make, each naming the file of your change (or the current specification) that states it. Do not put the specification text in the call.";

    /// <summary>
    /// The anchor of an approved WHAT: where it is and what it was, never what it says.
    /// </summary>
    /// <param name="forWork">True for an agent that works on the task, which is also told what it may not change and how a requirement that must change is reported.</param>
    public static string Anchor(WhatProposal approved, bool forWork)
    {
        ArgumentNullException.ThrowIfNull(approved);

        var set = approved.Artifacts;
        var text = new StringBuilder();

        text.AppendLine($"Change: {set.Change.Directory}");
        text.AppendLine($"WHAT set: {set.Identity}");
        text.AppendLine("The approved WHAT is these project files, the current specifications read together with the change. Read them with your file tools before you rely on the requirement:");

        foreach (var artifact in set.Artifacts)
            text.AppendLine($"- {artifact.Path} ({RoleName(artifact.Role)}, {artifact.TextDigest})");

        if (forWork)
        {
            text.Append($"These files and everything under {set.Change.CurrentDirectory}/ are controller-owned now: do not create, edit or delete any of them. "
                        + $"The change's tasks.md is yours to keep up to date; neither it nor design.md can change what is required. If the requirement itself must change, report it with {AgentReclassificationSignal.ToolName} (stage \"what\") and stop.");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>What a file of a WHAT set is, in words.</summary>
    public static string RoleName(WhatArtifactRole role) => role switch
    {
        WhatArtifactRole.CurrentWhat => "current specification",
        WhatArtifactRole.ChangeProposal => "change proposal",
        WhatArtifactRole.ChangeWhat => "change specification",
        WhatArtifactRole.ChangeMetadata => "change metadata",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown WHAT artifact role."),
    };
}
