using System.Text;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.ReadModel;

/// <summary>
/// The one text form of a <see cref="TaskContextView"/>, read by a person and by an agent alike, so a fact reads the same wherever it is told. What was recorded
/// in somebody's words stands between <c>&lt;&lt;&lt;</c> and <c>&gt;&gt;&gt;</c> exactly as recorded. How to ask for another part is said by whoever serves the text.
/// </summary>
public static partial class TaskContextText
{
    /// <summary>The task as it now stands and what the history holds, ending with the task as it was given.</summary>
    public static string Current(TaskContextView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        return Join(Overview(view), OriginalTask(view));
    }

    /// <summary>The changes of the task's meaning after semantic revision <paramref name="after"/>, oldest first and every one of them.</summary>
    public static string History(TaskContextView view, int after = 0)
    {
        ArgumentNullException.ThrowIfNull(view);

        var entries = view.History.Where(e => e.Ordinal > after).ToList();

        return entries.Count == 0
            ? NoEntries(view, after)
            : Join([HistoryHeading(view, after), .. entries.Select(Entry)]);
    }

    /// <summary>Which task, what it stands under now, what is approved, and how much has changed since it was given.</summary>
    public static string Overview(TaskContextView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var identity = new StringBuilder();

        identity.AppendLine($"Authoritative task context of task {view.TaskId}.");
        identity.Append($"Semantic revision {view.SemanticRevision.Ordinal} ({view.SemanticRevision.Kind}). Workflow state: {view.State}.");

        if (view.AwaitingDecision is { } gate)
            identity.Append($"{Environment.NewLine}A person's decision is awaited at a {Name(gate)} gate; what it asks about is not in force.");

        if (view.HasProvisionalWork)
            identity.Append($"{Environment.NewLine}The workspace holds provisional work, done before recorded evidence: it is not approved.");

        var changes = view.History.Count == 0
            ? "Nothing has changed the task since it was given: the original task is the task."
            : $"Changes of the task's meaning since it was given: {view.History.Count} (semantic revisions {view.History[0].Ordinal} to {view.History[^1].Ordinal}), kept in the semantic history. {Precedence(view)}";

        return Join(
            identity.ToString(),
            view.What is { } what ? Anchor(what) : view.WhatRequired ? "A WHAT is required for this task and none is approved." : null,
            view.How is { } how ? Anchor(how, view.SemanticRevision.Id) : view.HowRequired ? "A HOW is required for this task and none is approved." : null,
            changes);
    }

    /// <summary>The task as it was given, or the part of it from <paramref name="start"/> up to <paramref name="end"/>.</summary>
    public static string OriginalTask(TaskContextView view, int start = 0, int? end = null)
    {
        ArgumentNullException.ThrowIfNull(view);

        var length = view.OriginalTask.Length;
        var until = end ?? length;
        var part = start == 0 && until == length ? string.Empty : $", characters {start} to {until} of {length}";

        return Quoted($"The original task as it was given{part}, verbatim:", view.OriginalTask[start..until]);
    }

    /// <summary>What the changes after semantic revision <paramref name="after"/> are, and how they rank.</summary>
    public static string HistoryHeading(TaskContextView view, int after)
    {
        ArgumentNullException.ThrowIfNull(view);

        var from = after > 0 ? $" after semantic revision {after}" : string.Empty;

        return $"Semantic history of task {view.TaskId} at semantic revision {view.SemanticRevision.Ordinal}: the changes{from}, oldest first. {Precedence(view)}";
    }

    public static string NoEntries(TaskContextView view, int after)
    {
        ArgumentNullException.ThrowIfNull(view);

        return after > 0
            ? $"Nothing changed the meaning of task {view.TaskId} after semantic revision {after}."
            : $"Nothing has changed task {view.TaskId} since it was given.";
    }

    public static string Entry(TaskContextEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var heading = $"Revision {entry.Ordinal} ({entry.RevisionKind}, {entry.SemanticRevisionId}).";

        switch (entry.Kind)
        {
            case TaskContextEntryKind.RequestedChanges:
                return Quoted($"{heading} A person requested changes to a result offered for acceptance. Verbatim:", entry.Text!);

            case TaskContextEntryKind.ClarificationAnswer:
                return Quoted(
                    $"{heading} A person answered a question that was raised.{Environment.NewLine}Question: {entry.Question}{Environment.NewLine}Why it mattered: {entry.QuestionReason}{Environment.NewLine}Answer, verbatim:",
                    entry.Text!);

            case TaskContextEntryKind.WhatChangesRequested:
            case TaskContextEntryKind.HowChangesRequested:
                var sentBack = entry.Kind == TaskContextEntryKind.WhatChangesRequested ? "WHAT" : "HOW";

                return Quoted($"{heading} A person sent the proposed {sentBack} back for changes ({Proposal(entry)}). Feedback, verbatim:", entry.Text!);

            case TaskContextEntryKind.WhatApproved:
            case TaskContextEntryKind.HowApproved:
                var approved = entry.Kind == TaskContextEntryKind.WhatApproved ? "WHAT" : "HOW";
                var standing = entry.ApprovalInForce == true ? "This approval is in force." : "This approval is no longer in force: it is history, not authority.";

                return $"{heading} A person approved the proposed {approved} ({Proposal(entry)}). {standing}";

            case TaskContextEntryKind.NewEvidence:
                var stage = entry.Stage == ReclassificationStage.What ? "WHAT" : "HOW";
                var reported = entry.Source == TaskContextSource.Controller
                    ? "The controller observed that approved files no longer matched"
                    : "An agent working on this task reported new evidence";
                var effect = entry.InvalidatedApproval == true ? $"the approved {stage} was invalidated" : $"a human-approved {stage} became required";

                return Quoted($"{heading} {reported}: {effect}. Evidence, verbatim:", entry.Text!) + $"{Environment.NewLine}Reason: {entry.Reason}";

            default:
                return $"{heading} {entry.Explanation}";
        }
    }

    /// <summary>The approved WHAT in force, as every reader is told it.</summary>
    public static string Anchor(ApprovedWhatView what)
    {
        ArgumentNullException.ThrowIfNull(what);

        var text = new StringBuilder();

        text.AppendLine("The approved WHAT in force:");
        text.AppendLine($"Change: {what.Change}");
        text.AppendLine($"WHAT set: {what.Identity}");
        text.AppendLine($"Approved at gate {what.GateId} (semantic revision {what.ApprovalSemanticRevisionId})");
        text.AppendLine("The approved WHAT is these project files, the current specifications read together with the change. Read them with your file tools before you rely on the requirement:");
        AppendFiles(text, what.Files);

        return text.ToString().TrimEnd();
    }

    /// <summary>The approved HOW in force, as every reader is told it.</summary>
    public static string Anchor(ApprovedHowView how, Guid currentSemanticRevisionId)
    {
        ArgumentNullException.ThrowIfNull(how);

        var text = new StringBuilder();

        text.AppendLine("The approved HOW in force:");
        text.AppendLine($"Change: {how.Change}");
        text.AppendLine($"HOW set: {how.Identity}");
        text.AppendLine(how.WhatBasis is { } what
            ? $"Designed against the approved WHAT {what.Identity} (gate {what.GateId}, semantic revision {what.SemanticRevisionId})"
            : $"Designed against semantic intent revision {how.IntentSemanticRevisionId} (current semantic revision {currentSemanticRevisionId}); no artifact-backed WHAT is in force.");
        text.AppendLine("The approved HOW is these project files, the current designs read together with the change's design. Read them with your file tools before you rely on the design:");
        AppendFiles(text, how.Files);

        return text.ToString().TrimEnd();
    }

    private static string Precedence(TaskContextView view)
    {
        const string later = "A later change takes precedence over an earlier one and over the task as first given.";

        return view.What is null && view.How is null
            ? later
            : $"{later} Where approved files in force settle a point that was raised before their approval, the files govern.";
    }

    private static string Proposal(TaskContextEntry entry)
        => $"the files of {entry.ProposalChange} as {entry.ProposalIdentity}, gate {entry.GateId}";

    private static string Name(GateType gate)
        => gate switch
        {
            GateType.Accept => "ACCEPT",
            GateType.Clarify => "CLARIFY",
            GateType.What => "WHAT",
            _ => "HOW",
        };

    private static void AppendFiles(StringBuilder text, IEnumerable<AnchoredFileView> files)
    {
        foreach (var file in files)
            text.AppendLine($"- {file.Path} ({file.Role}, {file.Digest})");
    }

    private static string Quoted(string heading, string body)
        => $"{heading}{Environment.NewLine}<<<{Environment.NewLine}{body}{Environment.NewLine}>>>";

    private static string Join(params IEnumerable<string?> sections)
        => string.Join($"{Environment.NewLine}{Environment.NewLine}", sections.Where(s => !string.IsNullOrEmpty(s)));
}
