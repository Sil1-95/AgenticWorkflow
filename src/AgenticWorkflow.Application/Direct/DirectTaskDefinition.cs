using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Direct;

/// <summary>The canonical roles the direct path runs under.</summary>
public static class DirectPathRoles
{
    public static RoleId PrimaryRoleId => WellKnownRoles.Primary;

    public static RoleId WorkerRoleId => WellKnownRoles.Worker;

    public static ProfileCapability CodeEdit { get; } = new("code_edit");

    public static ProfileCapability RepositoryTools { get; } = new("repository_tools");

    public static RoleId ReviewerRoleId => WellKnownRoles.Reviewer;

    /// <summary>
    /// The <c>reviewer</c> role: an independent reader of the verified implementation. It needs only repository tools: it never edits. It is bound explicitly or it is
    /// unbound; it is never implicitly the profile of the Primary or the Worker.
    /// </summary>
    public static Role Reviewer { get; } = new(
        ReviewerRoleId,
        IdentifierSet<ProfileCapability>.Of(RepositoryTools));

    public static RoleId ProverRoleId => WellKnownRoles.Prover;

    /// <summary>
    /// The <c>prover</c> role: an independent, read-only judge of the Proof Contract over the verified implementation. It needs only repository tools: it never edits. It is
    /// bound explicitly or it is unbound; it is never implicitly the profile of the Primary, the Worker or the <see cref="Reviewer"/>.
    /// </summary>
    public static Role Prover { get; } = new(
        ProverRoleId,
        IdentifierSet<ProfileCapability>.Of(RepositoryTools));

    /// <summary>
    /// The <c>primary</c> role: the continuous session that receives the task and owns it. It may perform execution itself, so it needs code editing and
    /// repository tools.
    /// </summary>
    public static Role Primary { get; } = new(
        PrimaryRoleId,
        IdentifierSet<ProfileCapability>.Of(CodeEdit, RepositoryTools));

    /// <summary>The <c>worker</c> role: a separate execution session, materialized only when execution is delegated. Needs code editing and repository tools.</summary>
    public static Role Worker { get; } = new(
        WorkerRoleId,
        IdentifierSet<ProfileCapability>.Of(CodeEdit, RepositoryTools));
}

/// <summary>
/// Which workspace paths the run may change. Paths are relative to the workspace root, '/'-separated; an entry
/// ending in '/' is a directory prefix, anything else is one exact file. Comparison ignores case (Windows).
/// <see cref="ProtectedPaths"/> always win. An empty <see cref="AllowedPaths"/> means "anywhere not protected".
/// This is a consistency sensor over observed changes, not semantic classification.
/// </summary>
public sealed record WorkspaceScope
{
    /// <summary>The reason of a violation of the protected paths.</summary>
    public const string ProtectedReason = "protected path changed";

    public WorkspaceScope(IEnumerable<string>? allowedPaths = null, IEnumerable<string>? protectedPaths = null)
    {
        AllowedPaths = (allowedPaths ?? []).Select(Normalize).ToArray();
        ProtectedPaths = (protectedPaths ?? []).Select(Normalize).ToArray();
    }

    public IReadOnlyList<string> AllowedPaths { get; }

    public IReadOnlyList<string> ProtectedPaths { get; }

    /// <summary>The changed paths that are protected, or that are outside a non-empty allow list, with the reason.</summary>
    public IReadOnlyList<ScopeViolation> Evaluate(IEnumerable<string> changedPaths)
    {
        ArgumentNullException.ThrowIfNull(changedPaths);

        var violations = new List<ScopeViolation>();

        foreach (var path in changedPaths.Select(NormalizeObserved).Order(StringComparer.Ordinal))
        {
            if (ProtectedPaths.Any(entry => Matches(entry, path)))
                violations.Add(new ScopeViolation(path, ProtectedReason));
            else if (AllowedPaths.Count > 0 && !AllowedPaths.Any(entry => Matches(entry, path)))
                violations.Add(new ScopeViolation(path, "path is outside the allowed scope"));
        }

        return violations;
    }

    private static bool Matches(string entry, string path)
        => entry.EndsWith('/')
            ? path.StartsWith(entry, StringComparison.OrdinalIgnoreCase)
            : string.Equals(entry, path, StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string entry)
    {
        if (string.IsNullOrWhiteSpace(entry))
            throw new ArgumentException("A scope entry must not be blank.", nameof(entry));

        var normalized = entry.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];

        if (normalized.StartsWith('/') || normalized.Contains(':') || normalized.Split('/').Contains(".."))
            throw new ArgumentException($"Scope entry '{entry}' must be a relative path inside the workspace.", nameof(entry));

        return normalized;
    }

    private static string NormalizeObserved(string path) => path.Replace('\\', '/');
}

/// <summary>A changed path that the scope does not permit.</summary>
public sealed record ScopeViolation(string Path, string Reason);

/// <summary>What the project configured for a role that has no binding yet: the profile, and how it is launched. Both are recorded when the role is bound.</summary>
public sealed record ConfiguredRole(Profile Profile, ExecutionConfiguration Execution);

/// <summary>
/// What a caller explicitly hands the direct path: the objective, the workspace, the profiles, the scope, the checks and the turn limit. Which stages the task
/// requires is not part of it: that is recorded on the task.
/// </summary>
public sealed record DirectTaskDefinition
{
    public const int MaxAllowedTurns = 20;

    private readonly SpecificationLayout? _specification;

    public DirectTaskDefinition(
        string objective,
        string workspacePath,
        ProfileId primaryProfile,
        WorkspaceScope scope,
        IReadOnlyList<VerificationCheckSpec> checks,
        int maxAgentTurns)
    {
        ArgumentNullException.ThrowIfNull(primaryProfile);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(checks);

        if (string.IsNullOrWhiteSpace(objective))
            throw new ArgumentException("A direct task needs an objective.", nameof(objective));

        if (string.IsNullOrWhiteSpace(workspacePath))
            throw new ArgumentException("A direct task needs a workspace path.", nameof(workspacePath));

        if (checks.Select(c => c.Id).Distinct().Count() != checks.Count)
            throw new ArgumentException("Verification check ids must be unique.", nameof(checks));

        if (maxAgentTurns is < 1 or > MaxAllowedTurns)
            throw new ArgumentOutOfRangeException(nameof(maxAgentTurns), maxAgentTurns, $"MaxAgentTurns must be between 1 and {MaxAllowedTurns}.");

        Objective = objective;
        WorkspacePath = workspacePath;
        PrimaryProfile = primaryProfile;
        Scope = scope;
        Checks = checks.ToArray();
        MaxAgentTurns = maxAgentTurns;
    }

    public string Objective { get; }

    public string WorkspacePath { get; }

    /// <summary>The profile the caller expects the Primary to be bound to. It must equal the binding exactly; it is never a fallback.</summary>
    public ProfileId PrimaryProfile { get; }

    /// <summary>
    /// The profile the caller expects the Worker to be bound to, or null when it expects none to be selected. Like the profile above it must equal the binding
    /// exactly. Naming one starts nothing: whether a Worker exists is decided by the task's execution strategy and its delegations alone.
    /// </summary>
    public ProfileId? WorkerProfile { get; init; }

    public WorkspaceScope Scope { get; }

    /// <summary>
    /// The project's predefined checks. It may be empty: the controller then has nothing to run, the verification it records is unavailable (never a pass), and only a task
    /// that requires the human's ACCEPT can run at all.
    /// </summary>
    public IReadOnlyList<VerificationCheckSpec> Checks { get; }

    public int MaxAgentTurns { get; }

    /// <summary>
    /// Optional host-supplied guidance on how to work within the agent's tool permissions (for example which commands are
    /// pre-approved). Sent verbatim in the first prompt. It carries no authority: permissions are enforced by the runtime profile.
    /// </summary>
    public string? OperatingNotes { get; init; }

    /// <summary>
    /// The place reserved for the task's specification artifacts, or null when the caller names none. Naming a layout with an active change is the caller's explicit
    /// selection of specification authoring, and it takes effect only once the task has a WHAT or a HOW stage (<see cref="SpecificationFor"/>): while implementation is then
    /// not yet permitted, the Primary may write that change's artifacts and nothing else (<see cref="WriteAuthority.SpecificationAuthoring"/>). An
    /// <c>openspec</c> directory in the workspace selects nothing.
    /// </summary>
    public SpecificationLayout? Specification
    {
        get => _specification;
        init => _specification = value is { ActiveChange: null }
            ? throw new ArgumentException("Specification authoring needs a layout that names the active change.", nameof(value))
            : value;
    }

    /// <summary>The layout in force for <paramref name="task"/>, or null while it has neither a WHAT nor a HOW stage or none was named.</summary>
    public SpecificationLayout? SpecificationFor(WorkflowTask task) => Specification?.InForceFor(task);

    /// <summary>
    /// What the project explicitly configured for the Reviewer role, or null when it configured nothing. It is the only thing that can bind the role: with no
    /// binding and none here an independent review cannot start, and the working agent's profile is never used instead. It may be the very profile the working agent uses, but
    /// only because the project said so for the reviewer role.
    /// </summary>
    public ConfiguredRole? Reviewer { get; init; }

    /// <summary>
    /// What the project explicitly configured for the Prover role, or null when it configured nothing. Like <see cref="Reviewer"/> it is the only thing that can
    /// bind the role: with no binding and none here a formal proof cannot start, and neither the working agent's nor the reviewer's profile is ever used instead.
    /// </summary>
    public ConfiguredRole? Prover { get; init; }
}
