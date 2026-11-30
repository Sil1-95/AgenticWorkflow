using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>Whether the project files still say what a recorded WHAT or HOW set identifies.</summary>
public enum SpecificationCurrencyStatus
{
    Current,

    /// <summary>A file of the set is gone or says something else, or the change holds one the set must hold and does not.</summary>
    Drifted,

    /// <summary>The files could not be read, so nothing says they still do.</summary>
    Unavailable,
}

/// <summary>
/// The observed currentness of a recorded WHAT or HOW set. It is an observation made now, never part of the history, and anything but
/// <see cref="SpecificationCurrencyStatus.Current"/> counts against relying on the set.
/// </summary>
/// <param name="Status">What was found.</param>
/// <param name="Differences">What differs, or why the files could not be read; empty when current.</param>
public sealed record SpecificationCurrency(SpecificationCurrencyStatus Status, IReadOnlyList<string> Differences)
{
    public bool IsCurrent => Status == SpecificationCurrencyStatus.Current;

    /// <summary>The differences as one phrase.</summary>
    public string Describe() => string.Join(", ", Differences);

    /// <summary>Reads the files of <paramref name="recorded"/>'s change now and compares them with it.</summary>
    public static Task<SpecificationCurrency> ObserveAsync(
        ISpecificationDocumentReader reader,
        string workspacePath,
        WhatArtifactSet recorded,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);

        return ObserveAsync(reader, workspacePath, recorded.Change, documents => WhatSets.Differences(recorded, documents), cancellationToken);
    }

    /// <summary>
    /// Reads the files of <paramref name="recorded"/>'s change now and compares them with it. It answers for the design files only: whether a WHAT it was designed
    /// against still stands is a question of its own.
    /// </summary>
    /// <param name="what">The files of the WHAT the recorded set was designed against, or null when it was designed without one.</param>
    public static Task<SpecificationCurrency> ObserveAsync(
        ISpecificationDocumentReader reader,
        string workspacePath,
        HowArtifactSet recorded,
        WhatArtifactSet? what,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);

        return ObserveAsync(reader, workspacePath, recorded.Change, documents => HowSets.Differences(recorded, what, documents), cancellationToken);
    }

    /// <summary>
    /// The WHAT or HOW gate whose files are worth comparing with the project's: the one awaiting a decision, else the approved one while it stands. None once the
    /// task is over.
    /// </summary>
    public static Gate? ComparedGate(WorkflowTask task, GateType stage)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (task.IsTerminal)
            return null;

        if (task.PendingGate is { } pending && pending.Type == stage)
            return pending;

        return stage switch
        {
            GateType.What => task.ApprovedWhat is null ? null : task.LatestWhatGate,
            GateType.How => task.ApprovedHow is null ? null : task.LatestHowGate,
            _ => null,
        };
    }

    /// <summary>The files <paramref name="gate"/> names against the project's files now. A HOW is compared as designed against the WHAT it names, if any.</summary>
    public static Task<SpecificationCurrency> ObserveAsync(
        ISpecificationDocumentReader reader,
        string workspacePath,
        WorkflowTask task,
        Gate gate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(gate);

        if (gate.What is { } what)
            return ObserveAsync(reader, workspacePath, what.Artifacts, cancellationToken);

        var how = gate.How ?? throw new ArgumentException("Only a WHAT or a HOW gate names files.", nameof(gate));

        return ObserveAsync(reader, workspacePath, how.Artifacts, task.WhatDesignedAgainst(how)?.Artifacts, cancellationToken);
    }

    private static async Task<SpecificationCurrency> ObserveAsync(
        ISpecificationDocumentReader reader,
        string workspacePath,
        SpecificationChange change,
        Func<IReadOnlyList<SpecificationDocument>, IReadOnlyList<string>> compare,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);

        IReadOnlyList<SpecificationDocument> documents;

        try
        {
            documents = await reader.ReadDocumentsAsync(workspacePath, SpecificationLayout.For(change), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new SpecificationCurrency(SpecificationCurrencyStatus.Unavailable, [$"the specification files could not be read: {e.Message}"]);
        }

        var differences = compare(documents);

        return new SpecificationCurrency(differences.Count == 0 ? SpecificationCurrencyStatus.Current : SpecificationCurrencyStatus.Drifted, differences);
    }
}

/// <summary>An approval of a task that the project files no longer bear out, or that cannot be compared with them.</summary>
/// <param name="Stage">Whose approval it is.</param>
/// <param name="Currency">What was found.</param>
public sealed record StaleApproval(ReclassificationStage Stage, SpecificationCurrency Currency)
{
    /// <summary>The stage as it is called.</summary>
    public string StageName => Stage == ReclassificationStage.What ? "WHAT" : "HOW";

    /// <summary>
    /// The first approval <paramref name="task"/> relies on that the files no longer say: the WHAT, where there is one, then the HOW. Null when every approval
    /// stands, or there is none.
    /// </summary>
    public static async Task<StaleApproval?> FindAsync(
        ISpecificationDocumentReader reader,
        string workspacePath,
        WorkflowTask task,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (task.ApprovedWhat is { } what)
        {
            var requirements = await SpecificationCurrency.ObserveAsync(reader, workspacePath, what.Artifacts, cancellationToken).ConfigureAwait(false);

            if (!requirements.IsCurrent)
                return new StaleApproval(ReclassificationStage.What, requirements);
        }

        if (task.ApprovedHow is not { } how)
            return null;

        var design = await SpecificationCurrency.ObserveAsync(reader, workspacePath, how.Artifacts, task.WhatDesignedAgainst(how)?.Artifacts, cancellationToken).ConfigureAwait(false);

        return design.IsCurrent ? null : new StaleApproval(ReclassificationStage.How, design);
    }
}
