using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Application.Acceptance;

/// <summary>
/// A human decision that accepts a result, or lets work go on, under an approved WHAT depends on that WHAT: it is recorded only while the project files still say
/// what was approved. Sending something back, or stopping the run, grants nothing and asks no such question.
/// </summary>
internal static class ApprovedWhatRequirement
{
    /// <summary>Refuses, recording nothing, when <paramref name="task"/> has an approved WHAT the files no longer say or that cannot be compared with them.</summary>
    /// <param name="specifications">Reads the files; null when they cannot be read here, which refuses like unreadable files.</param>
    /// <param name="task">The run the decision is about.</param>
    /// <param name="workspacePath">Where the approved files are.</param>
    /// <param name="refused">What is refused, ending the sentence "..., so ...".</param>
    /// <param name="otherwise">What else the person can do than restore the files, ending the sentence "restore the files, or ...".</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task RequireAsync(
        ISpecificationDocumentReader? specifications,
        WorkflowTask task,
        string workspacePath,
        string refused,
        string otherwise,
        CancellationToken cancellationToken)
    {
        if (task.ApprovedWhat is not { } approved)
            return;

        if (specifications is null)
        {
            throw new GateRefusedException(
                GateRefusal.WorkspaceUnavailable,
                $"The specification files of the approved WHAT cannot be read, so {refused}. Nothing was recorded.");
        }

        var currency = await WhatCurrency.ObserveAsync(specifications, workspacePath, approved.Artifacts, cancellationToken).ConfigureAwait(false);

        if (currency.IsCurrent)
            return;

        throw new GateRefusedException(
            currency.Status == WhatCurrencyStatus.Unavailable ? GateRefusal.WorkspaceUnavailable : GateRefusal.WhatChanged,
            $"The approved WHAT no longer matches the project files ({currency.Describe()}), so {refused}. Nothing was recorded; restore the files, or {otherwise}.");
    }
}
