using AgenticWorkflow.Application.Finalization;

namespace AgenticWorkflow.Application.ReadModel;

/// <summary>Whether accepting can finalize the task's change into the current specifications now.</summary>
public enum FinalizationStatus
{
    /// <summary>It can: accepting will do exactly what the view lists.</summary>
    Ready,

    /// <summary>It cannot; <see cref="FinalizationView.Blockers"/> says why. Accepting is refused until the person requests changes.</summary>
    Blocked,
}

/// <summary>What accepting will do to one current specification file.</summary>
public sealed record FinalizationFileView
{
    /// <summary>Relative to the workspace.</summary>
    public required string Path { get; init; }

    public required string Capability { get; init; }

    public required FinalizationFileRole Role { get; init; }

    public required FinalizationFileKind Action { get; init; }
}

/// <summary>
/// What accepting the task will do to the specification workspace, observed from the project's files now and never part of the workflow history. A person's ACCEPT must
/// name <see cref="Fingerprint"/>: it is refused unless it would do exactly this.
/// </summary>
public sealed record FinalizationView
{
    /// <summary>The most unaffected files listed; <see cref="UnaffectedCount"/> is always complete.</summary>
    public const int MaxUnaffectedListed = 50;

    public required FinalizationStatus Status { get; init; }

    /// <summary>
    /// True when the run was configured without acceptance and this final human ACCEPT is required only because finalizing the approved WHAT/HOW promotes and archives
    /// specifications. The configured acceptance is not rewritten.
    /// </summary>
    public required bool AcceptanceEscalated { get; init; }

    /// <summary>The identity of what is shown, with the exact before and after of every file: a person names it when accepting. Details, not what a person reads first.</summary>
    public required string Fingerprint { get; init; }

    /// <summary>The change that is finalized, relative to the workspace.</summary>
    public required string Change { get; init; }

    /// <summary>The current specification files the accepted change becomes, in path order, those that stay as they are included.</summary>
    public required IReadOnlyList<FinalizationFileView> Files { get; init; }

    /// <summary>Where the change is archived once its files are promoted.</summary>
    public required string ArchiveTo { get; init; }

    /// <summary>Current specification files accepting does not touch (at most <see cref="MaxUnaffectedListed"/>).</summary>
    public required IReadOnlyList<string> Unaffected { get; init; }

    public required int UnaffectedCount { get; init; }

    /// <summary>Why accepting cannot finalize now; empty while it can.</summary>
    public required IReadOnlyList<string> Blockers { get; init; }

    public static FinalizationView From(FinalizationPlan plan, bool acceptanceEscalated)
    {
        ArgumentNullException.ThrowIfNull(plan);

        return new FinalizationView
        {
            Status = plan.IsBlocked ? FinalizationStatus.Blocked : FinalizationStatus.Ready,
            AcceptanceEscalated = acceptanceEscalated,
            Fingerprint = plan.Fingerprint,
            Change = plan.ActiveDirectory,
            Files = [.. plan.Files.Select(f => new FinalizationFileView { Path = f.Path, Capability = f.Capability, Role = f.Role, Action = f.Kind })],
            ArchiveTo = plan.ArchiveDirectory,
            Unaffected = [.. plan.Unaffected.Take(MaxUnaffectedListed)],
            UnaffectedCount = plan.Unaffected.Count,
            Blockers = plan.Blockers,
        };
    }
}

/// <summary>
/// A specification finalization of the run's workspace was interrupted: the current specification files are not authoritative, and nothing proceeds against them, until
/// AgenticWorkflow has finished it. Observed from the state root, never part of the workflow history.
/// </summary>
public sealed record FinalizationRecoveryView
{
    /// <summary>The run that owns the interrupted finalization.</summary>
    public required string Owner { get; init; }

    /// <summary>Whether the person's ACCEPT of that finalization stands in the run's history; recovery then completes it. Otherwise nothing was promoted and it is simply discarded.</summary>
    public required bool Accepted { get; init; }

    /// <summary>Whether the run is already completed, its accepted result verified: only the leftover record remains to be removed before the files are read again.</summary>
    public bool Completed { get; init; }

    /// <summary>When automatic recovery stopped: the conflicting file, relative to the workspace.</summary>
    public string? ConflictPath { get; init; }

    /// <summary>When automatic recovery stopped: what the person must do about it.</summary>
    public string? Conflict { get; init; }

    /// <summary>Whether automatic recovery stopped and needs a person.</summary>
    public bool NeedsPerson => Conflict is not null;
}
