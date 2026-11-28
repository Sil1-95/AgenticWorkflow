using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.Configuration;

/// <summary>One controller verification check as written in the project configuration (see <see cref="ProjectConfigParser"/>).</summary>
internal sealed record CheckConfig(
    string Id,
    string Executable,
    IReadOnlyList<string> Arguments,
    int TimeoutSeconds,
    string? Description);

/// <summary>
/// The profile selected by default for each role, each naming a profile of the catalog. A selection says which profile a role runs under <em>if</em> it takes part:
/// it never starts a session, and it never decides how a task is composed (the execution strategy and the task's requirements do). A role with no selection is unbound
/// unless a start request names a profile for it; no role ever borrows another's.
/// </summary>
internal sealed record RoleDefaults(string Primary, string? Worker = null, string? Reviewer = null, string? Prover = null);

/// <summary>
/// The syntactically valid content of <c>agenticworkflow.json</c>. <see cref="Acceptance"/> and <see cref="ExecutionStrategy"/> are the project's defaults
/// for new tasks; a start request can override them. Nothing here is resolved or defaulted beyond what the file format itself defines;
/// <see cref="ProjectResolver"/> turns it into the objects the direct path runs.
/// </summary>
internal sealed record ProjectConfig(
    RoleDefaults Roles,
    string Toolchain,
    int MaxTurns,
    IReadOnlyList<CheckConfig> Verification,
    IReadOnlyList<string> Writable,
    IReadOnlyList<string> Protected,
    IReadOnlyList<string> AllowCommands,
    string? OperatingNotes,
    AcceptanceRequirement Acceptance = AcceptancePolicy.Default,
    ExecutionStrategy ExecutionStrategy = ExecutionStrategy.Adaptive,
    IReadOnlyList<ProfileConfig>? Profiles = null)
{
    /// <summary>The profiles this configuration defines, in the order written.</summary>
    public IReadOnlyList<ProfileConfig> DefinedProfiles { get; } = Profiles ?? [];

    /// <summary>The profiles available to the project: the ones it defines, ready to be bound.</summary>
    public ProfileCatalog Catalog => ProfileCatalog.From(DefinedProfiles);

    /// <summary>The configuration version this build reads and writes; there is no other.</summary>
    public const int CurrentVersion = 2;

    public const int DefaultMaxTurns = 3;

    public const int DefaultCheckTimeoutSeconds = 600;

    public const int MaxCheckTimeoutSeconds = 7200;

    public const int MaxOperatingNotesLength = 4000;
}
