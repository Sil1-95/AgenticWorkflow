using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Direct;

/// <summary>
/// Everything agents are told about the HOW, in one place: how the design is written as a project file, how it is proposed, and the compact anchor that points
/// at an approved one. The text of a design is never sent in a message: agents read the project's files.
/// </summary>
internal static class HowText
{
    /// <summary>How the design is written as a file and then proposed.</summary>
    /// <param name="againstWhat">True where an approved WHAT is in force, which the design answers; otherwise it answers the task's intent as it stands.</param>
    public static string Authoring(SpecificationLayout layout, bool againstWhat)
    {
        var change = layout.Change;
        var intent = againstWhat
            ? "The approved WHAT is authoritative and read-only: design for it, do not restate or change it."
            : "No artifact-backed WHAT is in force. Design against the current task intent. Do not invent or silently change requirements. If the requirements themselves are ambiguous or "
              + $"require human authority, report that with the {AgentReclassificationSignal.ToolName} tool (stage \"what\") and stop.";

        return $"Write the design as the project file `{change.Directory}/design.md`: the architecture, the responsibilities and boundaries, the consequential data and control flow, "
               + "compatibility or migration and the implementation strategy where they matter, how it is verified where that is part of the design, and the trade-offs and constraints, "
               + "including the main alternative you did not choose. Be complete but concise: no source code and no task checklist (tasks.md is a separate work list, not the design). "
               + $"{intent} Read the current designs under `{change.CurrentDirectory}/` that are relevant; never edit them.";
    }

    /// <summary>How the design that was written is proposed.</summary>
    /// <param name="againstWhat">As for <see cref="Authoring"/>: only an approved WHAT brings current designs into the HOW without their being named.</param>
    public static string Submission(bool againstWhat)
    {
        var bases = againstWhat
            ? "the further current design files yours builds on; the one beside each current specification of the approved WHAT takes part without being named; an empty list when there is no other"
            : "the current design files yours builds on; an empty list when there is none";

        return $"Then call the {AgentHowSignal.ToolName} tool once with base_designs ({bases}), a short summary, and the technical decisions that are a person's to make, each naming the "
               + "design file (your change's, or a current one) that states it. Do not put the design text in the call.";
    }

    /// <summary>
    /// The anchor of an approved HOW: where it is, what it was and what it was designed against (an approved WHAT, or else the task's intent at a semantic
    /// revision), never what it says.
    /// </summary>
    /// <param name="task">The task the design is in force for.</param>
    /// <param name="forWork">True for an agent that works on the task, which is also told what it may not change and how a design that must change is reported.</param>
    public static string Anchor(WorkflowTask task, HowProposal approved, bool forWork)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(approved);

        var set = approved.Artifacts;
        var text = new StringBuilder();

        text.AppendLine($"Change: {set.Change.Directory}");
        text.AppendLine($"HOW set: {set.Identity}");
        text.AppendLine(set.Basis.What is { } what
            ? $"Designed against the approved WHAT {what.Set} (gate {what.Gate}, semantic revision {what.Revision})"
            : $"Designed against semantic intent revision {set.Basis.Intent} (current semantic revision {task.CurrentSemanticRevisionId}); no artifact-backed WHAT is in force.");
        text.AppendLine("The approved HOW is these project files, the current designs read together with the change's design. Read them with your file tools before you rely on the design:");

        foreach (var artifact in set.Artifacts)
            text.AppendLine($"- {artifact.Path} ({RoleName(artifact.Role)}, {artifact.TextDigest})");

        if (forWork)
        {
            // Where a WHAT is in force its anchor says that current truth is the controller's, and how a requirement that must change is reported.
            var owned = set.Basis.What is null ? $"These files and everything under {set.Change.CurrentDirectory}/ are" : "These files are";
            var requirements = set.Basis.What is null ? " If the requirements themselves must be decided or changed, report stage \"what\" instead." : string.Empty;

            text.Append($"{owned} controller-owned now: do not create, edit or delete any of them. The change's tasks.md is yours to keep up to date; it cannot change the design or what is required. "
                        + $"If the design itself must change, report it with {AgentReclassificationSignal.ToolName} (stage \"how\") and stop.{requirements}");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>What a file of a HOW set is, in words.</summary>
    public static string RoleName(HowArtifactRole role) => role switch
    {
        HowArtifactRole.CurrentHow => "current design",
        HowArtifactRole.ChangeHow => "change design",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown HOW artifact role."),
    };
}
