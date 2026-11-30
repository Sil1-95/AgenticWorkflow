using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.Acceptance;

/// <summary>
/// A human decision that accepts a result, or lets work go on, under an approved WHAT or HOW depends on it: it is recorded only while the project files still say
/// what was approved. Sending something back, or stopping the run, grants nothing and asks no such question.
/// </summary>
internal static class ApprovedSpecificationRequirement
{
    /// <summary>
    /// Refuses, recording nothing, when <paramref name="task"/> has an approved WHAT or HOW the files no longer say, or that cannot be compared with them.
    /// </summary>
    /// <param name="specifications">Reads the files; null when they cannot be read here, which refuses like unreadable files.</param>
    /// <param name="task">The run the decision is about.</param>
    /// <param name="workspacePath">Where the approved files are.</param>
    /// <param name="refused">What is refused, ending the sentence "..., so ...".</param>
    /// <param name="otherwise">
    /// What else the person can do than restore the files, ending the sentence "restore the files, or ...". It is given the name of the stage whose files differ,
    /// which is the one that would be reopened.
    /// </param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task RequireAsync(
        ISpecificationDocumentReader? specifications,
        WorkflowTask task,
        string workspacePath,
        string refused,
        Func<string, string> otherwise,
        CancellationToken cancellationToken)
    {
        if (SpecificationLayout.ApprovedBy(task).StageNames() is not { } approved)
            return;

        if (specifications is null)
        {
            throw new GateRefusedException(
                GateRefusal.WorkspaceUnavailable,
                $"The specification files of the approved {approved} cannot be read, so {refused}. Nothing was recorded.");
        }

        if (await StaleApproval.FindAsync(specifications, workspacePath, task, cancellationToken).ConfigureAwait(false) is not { } stale)
            return;

        var changed = stale.Stage == ReclassificationStage.What ? GateRefusal.WhatChanged : GateRefusal.HowChanged;

        throw new GateRefusedException(
            stale.Currency.Status == SpecificationCurrencyStatus.Unavailable ? GateRefusal.WorkspaceUnavailable : changed,
            $"The approved {stale.StageName} no longer matches the project files ({stale.Currency.Describe()}), so {refused}. Nothing was recorded; restore the files, or {otherwise(stale.StageName)}.");
    }
}
