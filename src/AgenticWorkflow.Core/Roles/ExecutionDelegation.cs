using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Core.Roles;

/// <summary>Whose decision it was that execution moves to a Worker.</summary>
public enum DelegationOrigin
{
    /// <summary>The Primary chose it, for the concrete reason it recorded (execution strategy Adaptive).</summary>
    Adaptive,

    /// <summary>The person required it for this task (execution strategy Delegate execution).</summary>
    UserForced,
}

/// <summary>
/// The concrete benefit a separate Worker session is expected to give. Deliberately small. The size of a task, the number of files it touches, its expected
/// duration and the mere existence of a Worker profile are not among them.
/// </summary>
public enum DelegationReasonCategory
{
    /// <summary>The Worker has a distinct capability the work needs (specialization, a different tool or harness).</summary>
    Specialization,

    /// <summary>The work is deliberately isolated from, or partitioned out of, the Primary's context.</summary>
    ContextIsolation,

    /// <summary>The Primary's context capacity is under pressure.</summary>
    ContextCapacity,

    /// <summary>A bounded work unit is usefully decomposed out of the task.</summary>
    Decomposition,

    /// <summary>The Primary is genuinely stalled and a fresh agent replaces it for this work.</summary>
    Replacement,

    /// <summary>The person required delegation. The only category of a <see cref="DelegationOrigin.UserForced"/> delegation, and of no other.</summary>
    UserForced,
}

/// <summary>The Worker's own report that it hands a delegation back to the Primary without a change of the task's meaning: it cannot complete the work as bounded.</summary>
public sealed record ExecutionHandback
{
    public const int MaxReasonLength = 1000;

    public ExecutionHandback(string reason, int turn, string? workerSession)
    {
        if (turn < 1)
            throw new ArgumentOutOfRangeException(nameof(turn), turn, "Turns are numbered from 1.");

        Reason = ExecutionDelegation.Bounded(reason, MaxReasonLength, nameof(reason));
        Turn = turn;
        WorkerSession = workerSession is null ? null : ExecutionDelegation.Bounded(workerSession, ExecutionDelegation.MaxSessionLength, nameof(workerSession));
    }

    /// <summary>Why the Worker cannot complete the delegated work. Display and prompt text; it carries no authority.</summary>
    public string Reason { get; }

    /// <summary>The 1-based agent turn (within the Worker's session) that handed the work back. Operational correlation.</summary>
    public int Turn { get; }

    /// <summary>The Worker session that handed the work back (an opaque, bounded runtime identifier). Operational correlation.</summary>
    public string? WorkerSession { get; }

    /// <summary>The reason <paramref name="reason"/> could not be recorded, or null when it is well formed, so a runtime can refuse it at its own boundary.</summary>
    public static string? TextProblem(string? reason)
        => ExecutionDelegation.ProblemOf(() => ExecutionDelegation.Bounded(reason, MaxReasonLength, nameof(reason)));
}

/// <summary>
/// The decision that a separate Worker conversation performs EXECUTE: what it is asked to do under exactly one semantic revision, by whose authority and for what
/// reason. It is a recorded fact, never parsed from prose, and it is what tells a later process whose turn it is: while the current semantic revision has an
/// active delegation, execution is the Worker's; otherwise the work is the Primary's. A new semantic revision or the Worker's own <see cref="Handback"/> ends it.
/// It approves nothing and verifies nothing.
/// </summary>
public sealed record ExecutionDelegation
{
    public const int MaxBriefLength = 8000;
    public const int MaxRationaleLength = 1000;
    public const int MaxSessionLength = 200;

    /// <summary>The rationale recorded for a delegation the person required and the Primary gave no further reason for.</summary>
    public const string UserForcedRationale = "The task's execution strategy requires that execution is delegated.";

    public ExecutionDelegation(
        SemanticRevisionId semanticRevisionId,
        ProfileId primaryProfile,
        ProfileId workerProfile,
        DelegationOrigin origin,
        DelegationReasonCategory category,
        string rationale,
        string brief,
        int turn,
        string? primarySession)
    {
        if (turn < 1)
            throw new ArgumentOutOfRangeException(nameof(turn), turn, "Turns are numbered from 1.");

        if (ReasonProblem(origin, category, rationale) is { } reasonProblem)
            throw new ArgumentException(reasonProblem, nameof(category));

        SemanticRevisionId = semanticRevisionId;
        PrimaryProfile = Guard.NotNull(primaryProfile, nameof(primaryProfile));
        WorkerProfile = Guard.NotNull(workerProfile, nameof(workerProfile));
        Origin = origin;
        Category = category;
        Rationale = rationale;
        Brief = Bounded(brief, MaxBriefLength, nameof(brief));
        Turn = turn;
        PrimarySession = primarySession is null ? null : Bounded(primarySession, MaxSessionLength, nameof(primarySession));
    }

    /// <summary>The semantic revision whose execution was delegated.</summary>
    public SemanticRevisionId SemanticRevisionId { get; }

    public ProfileId PrimaryProfile { get; }

    public ProfileId WorkerProfile { get; }

    public DelegationOrigin Origin { get; }

    public DelegationReasonCategory Category { get; }

    /// <summary>The concrete reason, in words. Display text; it carries no authority.</summary>
    public string Rationale { get; }

    /// <summary>What the Worker is asked to do. Display and prompt text; it carries no authority.</summary>
    public string Brief { get; }

    /// <summary>The 1-based agent turn (within the Primary's session) that delegated. Operational correlation.</summary>
    public int Turn { get; }

    /// <summary>The Primary session that delegated (an opaque, bounded runtime identifier). Operational correlation.</summary>
    public string? PrimarySession { get; }

    /// <summary>Set once, by replaying the Worker's report that it hands this delegation back.</summary>
    public ExecutionHandback? Handback { get; internal init; }

    /// <summary>The reason <paramref name="brief"/> could not be recorded, or null when it is well formed, so a runtime can refuse it at its own boundary.</summary>
    public static string? TextProblem(string? brief)
        => ProblemOf(() => Bounded(brief, MaxBriefLength, nameof(brief)));

    /// <summary>Why this reason cannot justify a delegation of <paramref name="origin"/>, or null when it can. Core's one rule for delegation reasons.</summary>
    public static string? ReasonProblem(DelegationOrigin origin, DelegationReasonCategory category, string? rationale)
    {
        if (!Enum.IsDefined(origin))
            return $"Unknown delegation origin {(int)origin}.";

        if (!Enum.IsDefined(category))
            return $"Unknown delegation reason category {(int)category}.";

        if ((origin == DelegationOrigin.UserForced) != (category == DelegationReasonCategory.UserForced))
        {
            return origin == DelegationOrigin.UserForced
                ? "A delegation the person required is recorded with that reason."
                : "A delegation the Primary chose needs a concrete reason of its own.";
        }

        return ProblemOf(() => Bounded(rationale, MaxRationaleLength, nameof(rationale)));
    }

    internal static string Bounded(string? value, int maxLength, string name)
    {
        Guard.NotBlank(value, name);

        if (value!.Length > maxLength)
            throw new ArgumentException($"The {name} must not exceed {maxLength} characters (was {value.Length}).", name);

        if (value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            throw new ArgumentException($"The {name} must not contain control characters.", name);

        return value;
    }

    internal static string? ProblemOf(Func<string> check)
    {
        try
        {
            _ = check();
            return null;
        }
        catch (ArgumentException e)
        {
            return e.Message.Split(" (Parameter", 2)[0];
        }
    }
}
