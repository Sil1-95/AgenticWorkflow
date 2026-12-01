using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Evidence;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Runtime.Herdr;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;
using AgenticWorkflow.Runtime.Herdr.Pi;

namespace AgenticWorkflow.Cli.Runtime;

/// <summary>One thing the run needs from the machine, and where it was found (or why it was not).</summary>
internal sealed record Prerequisite(string Name, string? Location, string? Problem)
{
    public bool IsMet => Problem is null;
}

/// <summary>
/// The runtime a run owns: the agent port, the optional evidence capability of the same runtime, and whatever must be torn down when the
/// run ends. Disposing it stops everything the run started and nothing else.
/// </summary>
internal sealed class AgentRuntimeHost(
    IAgentRuntime runtime,
    IExecutionEvidenceSource? evidence,
    IAsyncDisposable? owned = null,
    IAgentConversationRuntime? conversations = null,
    IAgentSignalSource? signals = null,
    string? ownedSession = null,
    IImplementationGuard? guard = null,
    IAgentTaskContextAccess? taskContext = null) : IAsyncDisposable
{
    public IAgentRuntime Runtime { get; } = runtime;

    /// <summary>Null when the runtime cannot observe the agent's own executions: the controller then runs every check.</summary>
    public IExecutionEvidenceSource? Evidence { get; } = evidence;

    /// <summary>Null when the runtime cannot resume a native conversation: a continuation is then an explicit fresh session.</summary>
    public IAgentConversationRuntime? Conversations { get; } = conversations;

    /// <summary>Null when the runtime cannot receive the agent's workflow signals: the agent is then not told it may ask a question, and none can be raised.</summary>
    public IAgentSignalSource? Signals { get; } = signals;

    /// <summary>Null when the runtime cannot keep a session from changing the project: a task whose implementation must wait for a Proof Contract then cannot run on it.</summary>
    public IImplementationGuard? Guard { get; } = guard;

    /// <summary>Null when the runtime cannot let an agent read the durable task context: a task that has changed since it was given then cannot run on it.</summary>
    public IAgentTaskContextAccess? TaskContext { get; } = taskContext;

    /// <summary>
    /// The name of what this host will start that outlives the process that started it: its own isolated Herdr core, or its terminals in a task tab of a person's core. It is
    /// known before anything is started, so a supervisor can record it durably first and a later process can end it if this one dies. Null when the runtime leaves nothing behind.
    /// </summary>
    public string? OwnedSession { get; } = ownedSession;

    public ValueTask DisposeAsync() => owned?.DisposeAsync() ?? ValueTask.CompletedTask;
}

/// <summary>
/// How the CLI obtains the agent runtime for a run. The production implementation is <see cref="HerdrAgentRuntimeFactory"/>; the seam
/// exists so a model-free test can drive the real CLI with a scripted runtime. It is not a second execution path: everything after this
/// call (persistence, the runner, verification, output) is the product's own.
/// </summary>
internal interface IAgentRuntimeFactory
{
    /// <summary>
    /// What must be present to run agents on <paramref name="harnesses"/>: those of the roles that are needed (executables, the evidence hook). Never starts an agent or
    /// calls a model.
    /// </summary>
    IReadOnlyList<Prerequisite> CheckPrerequisites(IReadOnlyCollection<string> harnesses);

    /// <summary>
    /// What a harness cannot honour of an execution configuration (empty when it can run it exactly as written). A profile is bound only after this says it can be launched, and what
    /// it reports is never worked around: nothing is dropped, defaulted or replaced. The default is the harness check alone; an adapter that knows more (the options its program
    /// accepts) says more.
    /// </summary>
    IReadOnlyList<string> ValidateExecution(ProfileId profile, ExecutionConfiguration execution)
        => Harnesses.IsSupported(execution.Harness) ? [] : [$"harness '{execution.Harness}' is not supported"];

    /// <summary>What each harness this runtime can drive offers to choose here. Never starts an agent or calls a model.</summary>
    IReadOnlyList<HarnessCapabilities> DescribeHarnesses() => [];

    /// <summary>
    /// The factory to use for one operation. What it learns about the installed programs and their models is learned during that operation and kept no longer, so a process
    /// that outlives its operations (the controller) sees a program or model that was configured after it started.
    /// </summary>
    IAgentRuntimeFactory ForOperation() => this;

    /// <summary>
    /// Creates the runtime for one run, with the permissions of its recorded <paramref name="settings"/>, launching each role as <paramref name="bindings"/> (its recorded bindings) say: the harness, model and reasoning of the profile the
    /// role was bound to. With a <paramref name="display"/> the agents run visibly in that task tab; otherwise in an isolated core of their own. Nothing is started until the first
    /// session is requested.
    /// </summary>
    AgentRuntimeHost Create(RunSettings settings, TaskId runId, RunBindings bindings, RunDisplayRecord? display);

    /// <summary>
    /// Ends what an earlier process started (<see cref="AgentRuntimeHost.OwnedSession"/>) and did not get to stop, and says whether it is confirmed that no agent of it is still at
    /// work. A runtime that cannot confirm it says false, which keeps its run from being resumed alongside a possibly live agent.
    /// </summary>
    Task<bool> StopOrphanedSessionAsync(string session, CancellationToken cancellationToken) => Task.FromResult(false);
}

/// <summary>
/// Composes <see cref="HerdrAgentRuntime"/> for the native harnesses a run's recorded bindings name (Claude Code, Pi): either an isolated Herdr core owned by this run, or, when
/// the person asked to watch it, a task tab on their app's core, which is never started or stopped here. In both: the profile of each bound role with the run's recorded tool policy, and the evidence hook shipped beside the executable. The harness of a role is whatever its binding
/// recorded: there is no mapping from one harness to another and no fallback.
/// </summary>
internal sealed class HerdrAgentRuntimeFactory(
    string installDirectory,
    ExecutableLocator locator,
    Func<ClaudeCliCapabilities?>? capabilities = null,
    Func<PiCliCapabilities?>? piCapabilities = null,
    Func<IReadOnlyList<string>?>? piProgram = null,
    Func<IReadOnlyList<ClaudeModel>?>? claudeModels = null) : IAgentRuntimeFactory
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    private readonly Lazy<ClaudeCliCapabilities?> _capabilities = new(capabilities ?? (() => locator.Find(AgentExecutable) is { } path ? ClaudeCliCapabilities.Probe(path, ProbeTimeout) : null));

    // Asked only to describe the harness: binding a role never needs the list.
    private readonly Lazy<IReadOnlyList<ClaudeModel>?> _claudeModels = new(claudeModels ?? (() => locator.Find(AgentExecutable) is { } path ? ClaudeModelListing.Probe(path, ProbeTimeout) : null));

    private readonly Lazy<IReadOnlyList<string>?> _piProgram = new(piProgram ?? (() => PiProgram.Resolve(locator, out _)));

    private readonly Lazy<PiCliCapabilities?> _piCapabilities = new(piCapabilities ?? (() => PiProgram.Resolve(locator, out _) is { } program ? PiCliCapabilities.Probe(program, ProbeTimeout) : null));

    public const string HookFileName = "AgenticWorkflow.ClaudeEvidenceHook.exe";

    private const string AgentExecutable = "claude";
    private const string PiExecutable = "pi";
    private const string HerdrExecutable = "hc";

    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(120);

    /// <summary>What marks a process as part of one Claude Code session. A core started from inside such a session hands these on to every terminal it opens.</summary>
    internal static readonly string[] ClaudeSessionVariables =
        ["CLAUDECODE", "CLAUDE_CODE_CHILD_SESSION", "CLAUDE_CODE_SESSION_ID", "CLAUDE_CODE_MESSAGING_SOCKET", "CLAUDE_CODE_MESSAGING_TOKEN", "CLAUDE_PID"];

    /// <summary>The hook, resolved against the CLI's own install directory: a built or published distribution, never a source tree.</summary>
    public string HookPath => Path.Combine(installDirectory, HookFileName);

    /// <summary>The same factory with nothing probed yet: within one operation each program is asked at most once.</summary>
    public IAgentRuntimeFactory ForOperation() => new HerdrAgentRuntimeFactory(installDirectory, locator, capabilities, piCapabilities, piProgram, claudeModels);

    public IReadOnlyList<Prerequisite> CheckPrerequisites(IReadOnlyCollection<string> harnesses)
    {
        Prerequisite Executable(string name, string role)
            => locator.Find(name) is { } path
                ? new Prerequisite(role, path, null)
                : new Prerequisite(role, null, $"'{name}' was not found on PATH");

        var prerequisites = new List<Prerequisite> { Executable(HerdrExecutable, "herdr (hc)") };

        // Only the programs of the needed roles' harnesses; any other selected profile is checked when a session of it is wanted.
        if (harnesses.Contains(Harnesses.ClaudeCode) || harnesses.Count == 0)
            prerequisites.Add(Executable(AgentExecutable, "agent (claude)"));

        if (harnesses.Contains(Harnesses.Pi))
        {
            prerequisites.Add(_piProgram.Value is { } program
                ? new Prerequisite("agent (pi)", program[^1], null)
                : new Prerequisite("agent (pi)", null, PiProgram.Resolve(locator, out var problem) is null ? problem : "Pi cannot be launched directly"));
        }

        prerequisites.Add(File.Exists(HookPath)
            ? new Prerequisite("evidence hook", HookPath, null)
            : new Prerequisite("evidence hook", null, $"'{HookPath}' is missing; the hook must be installed next to aw"));

        return prerequisites;
    }

    public IReadOnlyList<string> ValidateExecution(ProfileId profile, ExecutionConfiguration execution)
    {
        if (string.Equals(execution.Harness, Harnesses.Pi, StringComparison.Ordinal))
            return ValidatePi(execution);

        if (!string.Equals(execution.Harness, Harnesses.ClaudeCode, StringComparison.Ordinal))
            return [$"harness '{execution.Harness}' is not supported"];

        // A profile that chooses neither a model nor a reasoning level needs nothing from the program: it is launched as it always was.
        if (execution.Model is null && execution.Reasoning is null)
            return [];

        if (_capabilities.Value is not { } installed)
            return ["the installed Claude Code could not be asked what it supports ('claude --help' did not answer), so its model and reasoning cannot be checked and are not guessed"];

        var problems = new List<string>();

        if (execution.Model is not null && !installed.SupportsModel)
            problems.Add($"the installed Claude Code has no model option, so model '{execution.Model}' cannot be honoured");

        if (execution.Reasoning is { } reasoning)
        {
            if (installed.EffortLevels is not { } levels)
                problems.Add($"the installed Claude Code has no reasoning option, so reasoning '{reasoning}' cannot be honoured");
            else if (!levels.Contains(reasoning, StringComparer.Ordinal))
                problems.Add($"reasoning '{reasoning}' is not one of the levels the installed Claude Code accepts ({string.Join(", ", levels)})");
        }

        return problems;
    }

    /// <summary>
    /// What the installed Pi cannot honour. Unlike Claude Code, Pi is always asked: whether it can be launched at all (its program, its options, a model to run) is part of being usable,
    /// and a model or level it does not list is something Pi would only warn about and replace, so it is refused here instead.
    /// </summary>
    private IReadOnlyList<string> ValidatePi(ExecutionConfiguration execution)
    {
        if (_piProgram.Value is null || _piCapabilities.Value is not { } installed)
            return ["the installed Pi could not be found or asked what it supports ('pi --help' and 'pi --list-models' did not answer), so it cannot be launched and its model and reasoning are not guessed"];

        var problems = new List<string>();

        if (installed.MissingOptions.Count > 0)
            problems.Add($"the installed Pi does not offer {string.Join(", ", installed.MissingOptions)}, which AgenticWorkflow needs to launch and resume it");

        // With no model at all there is nothing more specific to say about the one asked for.
        if (installed.Models.Count == 0)
            return [.. problems, PiCatalog.NoModelProblem];

        bool? modelReasons = null;

        if (execution.Model is { } model)
        {
            if (!model.Contains('/'))
                problems.Add($"model '{model}' is not provider-qualified; Pi models are written 'provider/id' exactly as 'pi --list-models' shows them");
            else if (!installed.Models.TryGetValue(model, out var reasons))
                problems.Add($"model '{model}' is not one of the models the installed Pi lists (a reasoning suffix such as ':high' is not part of a model; set the reasoning separately)");
            else
                modelReasons = reasons;
        }

        if (execution.Reasoning is { } reasoning)
        {
            if (installed.ThinkingLevels is not { } levels)
                problems.Add($"the installed Pi lists no reasoning levels, so reasoning '{reasoning}' cannot be honoured");
            else if (!levels.Contains(reasoning, StringComparer.Ordinal))
                problems.Add($"reasoning '{reasoning}' is not one of the levels the installed Pi accepts ({string.Join(", ", levels)})");
            else if (modelReasons == false && !string.Equals(reasoning, "off", StringComparison.Ordinal))
                problems.Add($"model '{execution.Model}' does not support reasoning, so reasoning '{reasoning}' cannot be honoured (only 'off')");
        }

        return problems;
    }

    public IReadOnlyList<HarnessCapabilities> DescribeHarnesses()
    {
        IHarnessCatalog[] catalogs =
        [
            new ClaudeCodeCatalog(locator.Find(AgentExecutable), () => _capabilities.Value, () => _claudeModels.Value),
            new PiCatalog(PiLaunchProblem, () => _piCapabilities.Value),
        ];

        return [.. catalogs.Select(catalog => catalog.Describe())];
    }

    private string? PiLaunchProblem()
    {
        if (_piProgram.Value is not null)
            return null;

        return PiProgram.Resolve(locator, out var problem) is null ? problem : "Pi cannot be launched directly";
    }

    public AgentRuntimeHost Create(RunSettings settings, TaskId runId, RunBindings bindings, RunDisplayRecord? display)
    {
        // One launch configuration per role that may take part, from what the run recorded for it. The harness, model and reasoning come from the binding alone: this method
        // never chooses them, and the role with the task's execution strategy only decides what the session is for (its tool policy and the workflow capabilities it
        // offers), never which harness runs it. A configuration is not a session: only the controller starts one, when the role's turn comes.
        var profiles = new List<AgentLaunchProfile>();
        var strategy = bindings.ExecutionStrategy;

        // A task that never delegates has no use for a Worker's launch configuration.
        foreach (var binding in bindings.All.Where(b => b.Role != DirectPathRoles.WorkerRoleId || strategy.DelegationOrigin() is not null))
        {
            var isPi = string.Equals(binding.Execution.Harness, Harnesses.Pi, StringComparison.Ordinal);

            // The Primary necessarily materializes, so what it cannot be launched with refuses the runtime. Any other role is a capability: what is wrong with it is said
            // when, and only if, a session of it is wanted.
            var isPrimary = binding.Role == DirectPathRoles.PrimaryRoleId;

            if (!isPi && !string.Equals(binding.Execution.Harness, Harnesses.ClaudeCode, StringComparison.Ordinal))
            {
                if (isPrimary)
                    throw new ConfigurationException($"The run's '{binding.Role}' role is bound to profile '{binding.Profile}', whose harness '{binding.Execution.Harness}' this build cannot run. Nothing was started.");

                continue;
            }

            if (isPi && isPrimary && _piProgram.Value is null)
                throw new ConfigurationException($"The run's '{binding.Role}' role is bound to profile '{binding.Profile}' (harness 'pi'), and Pi cannot be launched here: {PiLaunchProblem()}. Nothing was started.");

            // The same workflow profile may back several roles; launch configurations are keyed by (profile, purpose). A reviewer or prover bound to the Primary's own profile is still
            // a separate session with its own capability, which edits nothing. A task whose specification files are in force may need another configuration of the same session.
            var launch = LaunchOf(binding, SessionOf(settings, binding.Role, strategy))
                .WithSpecificationVariant(LaunchOf(binding, SessionOf(settings, binding.Role, strategy, keepsSpecification: true)));

            profiles.Add(isPrimary ? launch : launch.CheckedAtLaunch(() => LaunchProblemOf(binding)));
        }

        var runtime = new HerdrAgentRuntime(display is null ? IsolatedOptions(profiles) : TaskTabOptions(profiles, runId, display));

        var owned = display is null ? runtime.Session : HerdrTaskTerminals.OwnedName(runtime.Marker, runtime.Session);

        return new AgentRuntimeHost(runtime, runtime, runtime, runtime, runtime, owned, runtime, runtime);
    }

    internal AgentLaunchProfile LaunchOf(LaunchBinding binding, (ClaudeCodeToolPolicy Policy, ClaudeEvidenceOptions Evidence, AgentSessionPurpose Purpose, PiToolSet PiTools) session)
        => string.Equals(binding.Execution.Harness, Harnesses.Pi, StringComparison.Ordinal)
            ? PiLaunch.Profile(
                binding.Profile,
                _piProgram.Value ?? [PiExecutable],
                session.Evidence,
                session.Purpose,
                binding.Execution.Model,
                binding.Execution.Reasoning,
                tools: session.PiTools)
            : ClaudeCodeLaunch.Profile(binding.Profile, session.Policy, AgentExecutable, session.Evidence, session.Purpose, binding.Execution.Model, binding.Execution.Reasoning);

    /// <summary>Why a session of this binding cannot be started on this machine now, or null. Starts no agent.</summary>
    private string? LaunchProblemOf(LaunchBinding binding)
    {
        if (binding.Execution.Harness == Harnesses.ClaudeCode && locator.Find(AgentExecutable) is null)
            return $"'{AgentExecutable}' was not found on PATH";

        var problems = ValidateExecution(binding.Profile, binding.Execution);

        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>
    /// What a role's session is given under a task's execution strategy: its tool policy (Claude Code), the workflow capabilities it offers, its purpose and its tools
    /// (Pi). <paramref name="keepsSpecification"/> is true once the task's specification files are in force.
    /// </summary>
    internal (ClaudeCodeToolPolicy Policy, ClaudeEvidenceOptions Evidence, AgentSessionPurpose Purpose, PiToolSet PiTools) SessionOf(RunSettings settings, RoleId role, ExecutionStrategy strategy, bool keepsSpecification = false)
    {
        var (policy, evidence, purpose, piTools) = RoleSessionOf(settings, role, strategy, keepsSpecification);

        // Whatever the role's policy refuses beyond the product's own prohibitions, its guard refuses too.
        return (policy, evidence with { AlsoProhibited = ProhibitedCommands.AddedBy(policy.DeniedTools) }, purpose, piTools);
    }

    private (ClaudeCodeToolPolicy Policy, ClaudeEvidenceOptions Evidence, AgentSessionPurpose Purpose, PiToolSet PiTools) RoleSessionOf(RunSettings settings, RoleId role, ExecutionStrategy strategy, bool keepsSpecification)
    {
        if (role == DirectPathRoles.ReviewerRoleId)
            return (settings.ToolPolicy.ForReviewer(), new ClaudeEvidenceOptions { HookExecutable = HookPath, OfferTaskContext = true, OfferReview = true }, AgentSessionPurpose.Review, PiToolSet.ReadAndRunCommands);

        if (role == DirectPathRoles.ProverRoleId)
            return (settings.ToolPolicy.ForProver(), new ClaudeEvidenceOptions { HookExecutable = HookPath, OfferTaskContext = true, OfferProve = true }, AgentSessionPurpose.Prove, PiToolSet.ReadAndRunCommands);

        // A Worker performs what was delegated: it can ask, report evidence that returns the work to the Primary, recommend an independent review (which approves nothing)
        // and hand the work back. It is never offered the Proof Contract: adding formal proof is the Primary's. Where the task has specification files in force, its
        // guard keeps the approved WHAT and current truth as they are.
        if (role == DirectPathRoles.WorkerRoleId)
        {
            return (
                settings.ToolPolicy,
                new ClaudeEvidenceOptions { HookExecutable = HookPath, OfferTaskContext = true, OfferClarification = true, OfferReclassification = true, OfferReviewRequest = true, OfferHandback = true, Guarded = keepsSpecification },
                AgentSessionPurpose.Worker,
                PiToolSet.All);
        }

        // The Primary. Where execution must be delegated it decides what is to be done and hands it over: it reads, and changes nothing. Only where the task has
        // specification files in force does it write, and then only the files the controller lets it, which its guard enforces turn by turn.
        var delegating = !strategy.PrimaryMayExecute();
        var readsOnly = delegating && !keepsSpecification;

        return (
            readsOnly ? settings.ToolPolicy.ForDelegatingPrimary() : settings.ToolPolicy,
            new ClaudeEvidenceOptions
            {
                HookExecutable = HookPath,
                OfferTaskContext = true,
                OfferClarification = true,
                OfferWhat = true,
                OfferHow = true,
                OfferReclassification = true,
                OfferReviewRequest = true,
                OfferProveRequest = true,
                OfferDelegation = strategy.DelegationOrigin(),
                OfferNoChange = true,
                Guarded = true,
            },
            AgentSessionPurpose.Primary,
            (delegating, keepsSpecification) switch
            {
                (false, _) => PiToolSet.All,
                (true, false) => PiToolSet.ReadOnly,
                (true, true) => PiToolSet.ReadAndWriteFiles,
            });
    }

    public Task<bool> StopOrphanedSessionAsync(string session, CancellationToken cancellationToken)
    {
        var hc = locator.Find(HerdrExecutable) ?? HerdrExecutable;

        if (HerdrTaskTerminals.IsOwnedName(session))
            return HerdrTaskTerminals.StopBusyAsync(session, hc, ProbeTimeout, cancellationToken);

        return HerdrIsolatedCore.IsOwnSessionName(session)
            ? HerdrIsolatedCore.StopAsync(session, hc, ProbeTimeout, cancellationToken)
            : Task.FromResult(false);
    }

    private static HerdrAgentRuntimeOptions IsolatedOptions(IReadOnlyList<AgentLaunchProfile> profiles) => new()
    {
        Session = HerdrIsolatedCore.NewSessionName(),
        Profiles = profiles,
        StartupTimeout = StartupTimeout,
    };

    private HerdrAgentRuntimeOptions TaskTabOptions(IReadOnlyList<AgentLaunchProfile> profiles, TaskId runId, RunDisplayRecord display) => new()
    {
        Session = display.Session,
        Profiles = profiles,
        StartupTimeout = StartupTimeout,
        TaskTab = new HerdrTaskTab(display.Space, display.Tab, runId.ToString()),
        TaskTabEnvironment = TaskTabEnvironment(),
        StopCoreOnDispose = false,
    };

    /// <summary>
    /// What an agent in a task tab does not take from the app that owns the core: it gets the search path its program was checked on, and no identity of another Claude Code
    /// session (<see cref="ClaudeSessionVariables"/>). Every other setting of the person's environment is theirs and stays.
    /// </summary>
    internal Dictionary<string, string> TaskTabEnvironment()
    {
        var environment = ClaudeSessionVariables.ToDictionary(name => name, _ => string.Empty);

        if (locator.SearchPath is { Length: > 0 } path)
        {
            var key = Environment.GetEnvironmentVariables().Keys.Cast<string>().FirstOrDefault(k => string.Equals(k, "PATH", StringComparison.OrdinalIgnoreCase));
            environment[key ?? "PATH"] = path;
        }

        return environment;
    }
}

/// <summary>Finds a program on PATH the way the shell would for the extensions Windows toolchains use. Read-only.</summary>
internal sealed class ExecutableLocator(Func<string, string?> getEnvironmentVariable)
{
    private static readonly string[] WindowsExtensions = [".exe", ".cmd", ".bat", ".com"];

    /// <summary>The search path programs are found on.</summary>
    public string? SearchPath => getEnvironmentVariable("PATH");

    public string? Find(string name)
    {
        var extensions = OperatingSystem.IsWindows() ? WindowsExtensions : [string.Empty];

        foreach (var directory in (SearchPath ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim('"'), name + extension);

                    if (File.Exists(candidate))
                        return candidate;
                }
                catch (ArgumentException)
                {
                    // a malformed PATH entry cannot hold the program
                }
            }
        }

        return null;
    }
}
