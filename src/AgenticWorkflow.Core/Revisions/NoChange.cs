using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Core.Revisions;

/// <summary>Why a task needs no project change. Deliberately small.</summary>
public enum NoChangeCategory
{
    /// <summary>The requested outcome already holds in the project.</summary>
    AlreadySatisfied,

    /// <summary>The task, correctly done, modifies nothing in the project (an analysis, an investigation that concludes no modification).</summary>
    NoProjectChangeRequired,
}

/// <summary>
/// The Primary's explicit conclusion that the task needs no project change, bound to the semantic revision it was reached under and to the one implementation
/// revision that identifies the exact workspace state it is about. It is what tells an unchanged workspace that completes a task apart from one where nothing
/// was done: silence never produces one. It verifies, reviews and proves nothing; the state it names goes through the same checks and gates as a changed one.
/// <para>
/// It is current exactly while that implementation revision is current under the current semantic revision. New semantics or a different workspace state make
/// it history, which is never rewritten.
/// </para>
/// </summary>
public sealed record NoChangeDisposition
{
    public const int MaxRationaleLength = 1000;
    public const int MaxEvidenceLength = 2000;
    public const int MaxSessionLength = 200;

    public NoChangeDisposition(
        NoChangeCategory category,
        string rationale,
        string evidence,
        int turn,
        ProfileId primaryProfile,
        string primarySession,
        SemanticRevisionId semanticRevisionId,
        ImplementationRevisionId implementationRevisionId)
    {
        if (!Enum.IsDefined(category))
            throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown no-change category.");

        if (turn < 1)
            throw new ArgumentOutOfRangeException(nameof(turn), turn, "Turns are numbered from 1.");

        Category = category;
        Rationale = Reclassification.Bounded(rationale, MaxRationaleLength, nameof(rationale));
        Evidence = Reclassification.Bounded(evidence, MaxEvidenceLength, nameof(evidence));
        Turn = turn;
        PrimaryProfile = Guard.NotNull(primaryProfile, nameof(primaryProfile));
        PrimarySession = Reclassification.Bounded(primarySession, MaxSessionLength, nameof(primarySession));
        SemanticRevisionId = semanticRevisionId;
        ImplementationRevisionId = implementationRevisionId;
    }

    public NoChangeCategory Category { get; }

    /// <summary>Why no change is needed, in the Primary's words. Display and prompt text; it carries no authority.</summary>
    public string Rationale { get; }

    /// <summary>What the Primary observed that supports it. Display and prompt text; a Reviewer or Prover may challenge it.</summary>
    public string Evidence { get; }

    /// <summary>The 1-based agent turn (within the Primary's session) that reported it. Operational correlation.</summary>
    public int Turn { get; }

    public ProfileId PrimaryProfile { get; }

    /// <summary>The Primary conversation that reported it, as it is recorded as the role's instance.</summary>
    public string PrimarySession { get; }

    public SemanticRevisionId SemanticRevisionId { get; }

    /// <summary>The implementation revision that identifies the exact workspace state this conclusion is about.</summary>
    public ImplementationRevisionId ImplementationRevisionId { get; }

    /// <summary>
    /// The reason <paramref name="rationale"/> and <paramref name="evidence"/> could not be recorded, or null when both are well formed: the very bounds Core
    /// enforces, so a runtime can refuse a report at its own boundary.
    /// </summary>
    public static string? TextProblem(string? rationale, string? evidence)
    {
        try
        {
            _ = Reclassification.Bounded(rationale, MaxRationaleLength, nameof(rationale));
            _ = Reclassification.Bounded(evidence, MaxEvidenceLength, nameof(evidence));
            return null;
        }
        catch (ArgumentException e)
        {
            return e.Message.Split(" (Parameter", 2)[0];
        }
    }
}
