namespace AgenticWorkflow.Cli.Configuration;

/// <summary>
/// Everything <c>agenticworkflow.json</c> says, as a person chose it: what is confirmed to create the file, what is loaded from it to be edited and what is sent back to
/// replace it. Every value is the person's: nothing here is defaulted, detected or filled in on their behalf (suggestions are shown beforehand and only become values when
/// confirmed). There is deliberately no member for harness arguments, environment, shell commands or anything else the strict configuration format lacks.
/// </summary>
internal sealed record ProjectChoices
{
    public string? Toolchain { get; init; }

    public IReadOnlyList<ProjectProfileChoice>? Profiles { get; init; }

    /// <summary>The profile selected by default for each role; only the Primary's is needed.</summary>
    public ProjectRoleChoices? Roles { get; init; }

    /// <summary>The default execution strategy; left out, tasks are adaptive.</summary>
    public string? ExecutionStrategy { get; init; }

    public IReadOnlyList<ProjectCheckChoice>? Verification { get; init; }

    public IReadOnlyList<string>? Writable { get; init; }

    public IReadOnlyList<string>? Protected { get; init; }

    public string? Acceptance { get; init; }

    public int? MaxTurns { get; init; }

    public IReadOnlyList<string>? AllowCommands { get; init; }

    public string? OperatingNotes { get; init; }

    /// <summary>What a parsed configuration says, as the choices that write it again.</summary>
    public static ProjectChoices From(ProjectConfig config) => new()
    {
        Toolchain = config.Toolchain,
        Profiles = [.. config.DefinedProfiles.Select(p => new ProjectProfileChoice(p.Id, p.Harness, p.Model, p.Reasoning, p.Description))],
        Roles = new ProjectRoleChoices(config.Roles.Primary, config.Roles.Worker, config.Roles.Reviewer, config.Roles.Prover),
        ExecutionStrategy = ExecutionStrategyWords.Word(config.ExecutionStrategy),
        Verification = [.. config.Verification.Select(c => new ProjectCheckChoice(c.Id, c.Executable, c.Arguments, c.TimeoutSeconds, c.Description))],
        Writable = config.Writable,
        Protected = config.Protected,
        Acceptance = AcceptancePolicy.Word(config.Acceptance),
        MaxTurns = config.MaxTurns,
        AllowCommands = config.AllowCommands,
        OperatingNotes = config.OperatingNotes,
    };
}

internal sealed record ProjectRoleChoices(string? Primary, string? Worker, string? Reviewer, string? Prover);

internal sealed record ProjectProfileChoice(string? Id, string? Harness, string? Model, string? Reasoning, string? Description);

internal sealed record ProjectCheckChoice(string? Id, string? Executable, IReadOnlyList<string>? Arguments, int? TimeoutSeconds, string? Description);
