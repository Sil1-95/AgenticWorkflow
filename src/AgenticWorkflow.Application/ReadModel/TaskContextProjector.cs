using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.ReadModel;

/// <summary>
/// Projects a <see cref="TaskContextView"/> from a task's history and, for its current work, the settings the run works from. The same state always gives the same
/// view; no file, transcript or message is read for it, and nothing is shortened or paraphrased.
/// </summary>
public static class TaskContextProjector
{
    /// <summary>The context of a task as a person reads it.</summary>
    /// <param name="definition">The settings the run works from; null to read the task's meaning alone, without its current work.</param>
    public static TaskContextView Project(WorkflowTask task, DirectTaskDefinition? definition = null)
    {
        ArgumentNullException.ThrowIfNull(task);

        return new TaskContextView
        {
            SchemaVersion = TaskContextView.CurrentSchemaVersion,
            TaskId = task.Id.Value,
            State = task.WorkflowState,
            StateReason = task.StateReason,
            SemanticRevision = TaskReadModelProjector.SemanticRevision(task, task.CurrentSemanticRevision),
            OriginalTask = task.Intent,
            History = History(task),
            WhatRequired = task.HasWhatStage,
            What = ApprovedWhat(task),
            HowRequired = task.HasHowStage,
            How = ApprovedHow(task),
            AwaitingDecision = task.PendingGate?.Type,
            HasProvisionalWork = task.HasProvisionalWork,
            Work = definition is null ? null : WorkContextProjection.Work(task, definition),
        };
    }

    /// <summary>The context of a task as one agent session reads it: the same task, the work its role works from, and what the session itself is.</summary>
    internal static TaskContextView ForSession(WorkflowTask task, DirectTaskDefinition definition, ContextReader reader)
        => Project(task) with
        {
            Work = WorkContextProjection.Work(task, definition, reader.Role),
            Session = WorkContextProjection.Session(task, definition, reader),
        };

    /// <summary>The approved WHAT in force, or null. A superseded or invalidated approval is never it.</summary>
    public static ApprovedWhatView? ApprovedWhat(WorkflowTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        return task.ApprovedWhat is { Artifacts: var set } && task.ApprovedWhatBasis is { } basis
            ? new ApprovedWhatView
            {
                Change = set.Change.Directory,
                Identity = set.Identity.Value,
                GateId = basis.Gate.Value,
                ApprovalSemanticRevisionId = basis.Revision.Value,
                Files = [.. set.Artifacts.Select(a => new AnchoredFileView(a.Path, WhatText.RoleName(a.Role), a.TextDigest.ToString()))],
            }
            : null;
    }

    /// <summary>The approved HOW in force, or null.</summary>
    public static ApprovedHowView? ApprovedHow(WorkflowTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        return task.ApprovedHow is { Artifacts: var set }
            ? new ApprovedHowView
            {
                Change = set.Change.Directory,
                Identity = set.Identity.Value,
                IntentSemanticRevisionId = set.Basis.Intent.Value,
                WhatBasis = set.Basis.What is { } basis
                    ? new WhatBasisView { GateId = basis.Gate.Value, SemanticRevisionId = basis.Revision.Value, Identity = basis.Set.Value }
                    : null,
                Files = [.. set.Artifacts.Select(a => new AnchoredFileView(a.Path, HowText.RoleName(a.Role), a.TextDigest.ToString()))],
            }
            : null;
    }

    /// <summary>
    /// One entry for every semantic revision after the first. A person's decision and the revision it created are one atomic append, and that revision descends from
    /// the one the decided gate was bound to, which is how the two are paired; a history that does not pair up is not projected by guesswork.
    /// </summary>
    private static IReadOnlyList<TaskContextEntry> History(WorkflowTask task)
    {
        var decided = task.GateDecisions
            .Where(d => d.Action is GateAction.RequestChanges or GateAction.Answer or GateAction.Approve)
            .Select(d => (Decision: d, Gate: task.Gates.First(g => g.Id == d.GateId)))
            .ToDictionary(d => d.Gate.SemanticRevisionId);
        var reported = task.Reclassifications.ToDictionary(r => r.SemanticRevisionId);
        var entries = new List<TaskContextEntry>();

        foreach (var revision in task.SemanticRevisions.Where(r => r.ParentId is not null).OrderBy(r => r.Ordinal))
        {
            var entry = Unattributed(revision);

            if (reported.TryGetValue(revision.Id, out var reclassification))
            {
                entries.Add(Evidence(task, entry, reclassification));
                continue;
            }

            if (!IsDecision(revision.Kind))
            {
                entries.Add(entry);
                continue;
            }

            if (!decided.TryGetValue(revision.ParentId!.Value, out var made))
                throw new InvalidOperationException($"The history of task {task.Id} holds no decision for semantic revision {revision.Ordinal} ('{revision.Kind}').");

            entries.Add(Decision(task, entry, made.Decision, made.Gate));
        }

        return entries;
    }

    private static bool IsDecision(SemanticChangeKind kind)
        => kind == SemanticChangeKind.HumanRequestChanges
           || kind == SemanticChangeKind.HumanClarification
           || kind == SemanticChangeKind.HumanWhatApproval
           || kind == SemanticChangeKind.HumanWhatChanges
           || kind == SemanticChangeKind.HumanHowApproval
           || kind == SemanticChangeKind.HumanHowChanges;

    private static TaskContextEntry Unattributed(SemanticRevision revision) => new()
    {
        Ordinal = revision.Ordinal,
        SemanticRevisionId = revision.Id.Value,
        RevisionKind = revision.Kind.Value,
        Kind = TaskContextEntryKind.OtherChange,
        Source = TaskContextSource.Record,
        RecordedAt = revision.CreatedAt,
        GateId = null,
        Explanation = revision.Explanation,
    };

    private static TaskContextEntry Evidence(WorkflowTask task, TaskContextEntry entry, Reclassification reclassification)
        => entry with
        {
            Kind = TaskContextEntryKind.NewEvidence,
            Source = reclassification.Origin == ReclassificationOrigin.Controller ? TaskContextSource.Controller : TaskContextSource.Agent,
            Stage = reclassification.Stage,
            Text = reclassification.Evidence,
            Reason = reclassification.Reason,
            InvalidatedApproval = task.Reopens(reclassification),
        };

    private static TaskContextEntry Decision(WorkflowTask task, TaskContextEntry entry, GateDecision decision, Gate gate)
    {
        var kind = (decision.Action, gate.Type) switch
        {
            (GateAction.Answer, _) => TaskContextEntryKind.ClarificationAnswer,
            (GateAction.Approve, GateType.What) => TaskContextEntryKind.WhatApproved,
            (GateAction.Approve, _) => TaskContextEntryKind.HowApproved,
            (_, GateType.What) => TaskContextEntryKind.WhatChangesRequested,
            (_, GateType.How) => TaskContextEntryKind.HowChangesRequested,
            _ => TaskContextEntryKind.RequestedChanges,
        };

        return entry with
        {
            Kind = kind,
            Source = TaskContextSource.Person,
            GateId = gate.Id.Value,
            Question = gate.Clarification?.Question,
            QuestionReason = gate.Clarification?.Reason,
            Text = decision.Answer ?? decision.Feedback,
            ProposalChange = gate.What?.Artifacts.Change.Directory ?? gate.How?.Artifacts.Change.Directory,
            ProposalIdentity = gate.What?.Artifacts.Identity.Value ?? gate.How?.Artifacts.Identity.Value,
            ApprovalInForce = decision.Action == GateAction.Approve ? IsInForce(task, gate) : null,
        };
    }

    private static bool IsInForce(WorkflowTask task, Gate gate)
        => gate.Type == GateType.What
            ? task.WhatApproved && task.LatestWhatGate!.Id == gate.Id
            : task.HowApproved && task.LatestHowGate!.Id == gate.Id;
}
