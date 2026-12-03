using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Direct;

/// <summary>
/// How agents are told to write the design as a project file and to propose it. What is approved is anchored by the context packet (<see cref="HowAnchor"/>); the
/// text of a design is never sent in a message: agents read the project's files.
/// </summary>
internal static class HowText
{
    /// <summary>How the design is written as project files and then proposed.</summary>
    /// <param name="againstWhat">True where an approved WHAT is in force, which the design answers; otherwise it answers the task's intent as it stands.</param>
    public static string Authoring(SpecificationLayout layout, bool againstWhat)
    {
        var change = layout.Change;
        var intent = againstWhat
            ? "The approved WHAT is authoritative and read-only: design for it, do not restate or change it."
            : "No artifact-backed WHAT is in force. Design against the current task intent. Do not invent or silently change requirements. If the requirements themselves are ambiguous or "
              + $"require human authority, report that with the {AgentReclassificationSignal.ToolName} tool (stage \"what\") and stop.";

        return $"Write the design as project files, one per capability whose technical design the change modifies: `{change.Directory}/specs/<capability>/design.md`. The path names the "
               + "capability it is the design of, and a capability needs no specification of its own to have a design. There is no change-level design.md: a HOW without a capability-scoped "
               + $"design is rejected before anyone is asked. Read the current designs under `{change.CurrentDirectory}/` and the repository, decide which consequential design changes belong to which "
               + "capability, and write only what belongs to each. Where the capability already has a current design, your file is its complete resulting design (the controller will make it the "
               + "current one as written, so keep what still holds); where it has none, your file is its new design. Each is: the architecture, the responsibilities and boundaries, the "
               + "consequential data and control flow, compatibility or migration and the implementation strategy where they matter, how it is verified where that is part of the design, and the "
               + "trade-offs and constraints, including the main alternative you did not choose. Be complete but concise: no source code and no task checklist (tasks.md is a separate work list, "
               + $"not the design). {intent} Never edit current designs.";
    }

    /// <summary>How the design that was written is proposed.</summary>
    /// <param name="againstWhat">As for <see cref="Authoring"/>.</param>
    public static string Submission(bool againstWhat)
        => $"Then call the {AgentHowSignal.ToolName} tool once with base_designs (current design files of OTHER capabilities that yours depends on and only reads; they are checked for "
           + "currentness but never changed; the current design of each capability you wrote is bound automatically; an empty list when there is none), a short summary, and the technical "
           + "decisions that are a person's to make, each naming the design file (yours, or a current one) that states it. The person is shown your summary and decisions first, and the change "
           + "against the current design where there is one, so for a capability with no current design they must carry everything consequential in it. Do not put the design text in the call."
           + (againstWhat ? " Not every capability of the WHAT needs a design change." : string.Empty);

    /// <summary>What a file of a HOW set is, in words.</summary>
    public static string RoleName(HowArtifactRole role) => role switch
    {
        HowArtifactRole.CurrentHow => "current design",
        HowArtifactRole.ChangeHow => "change design",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown HOW artifact role."),
    };
}
