using AgenticWorkflow.Application;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Cli.Controller;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Cli.Trust;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Execution.Local;

namespace AgenticWorkflow.Cli;

/// <summary>
/// Everything the commands touch outside their own logic. <see cref="Production"/> is the one real composition: Git state, the local
/// verification runner, a Herdr-hosted Claude Code runtime. Tests substitute individual parts (the runtime above all) and keep the rest real,
/// so the code under test is the product's own.
/// </summary>
internal sealed class CliServices
{
    private IPendingFinalizationStore? _pendingFinalizations;

    public required TextWriter Out { get; init; }

    public required TextWriter Error { get; init; }

    /// <summary>Standard input, for the one command that reads a request from it (<c>aw ctl send</c>). Empty unless composed otherwise.</summary>
    public TextReader Input { get; init; } = TextReader.Null;

    /// <summary>True when both input and output are a terminal: only then is a person assumed to be attending without being told so (<c>--interactive</c>).</summary>
    public required bool IsTerminal { get; init; }

    /// <summary>True for work the controller runs: what is written to <see cref="Error"/> then goes into its log, which holds no text of a task, an agent or a path.</summary>
    public bool IsSupervised { get; init; }

    public required string CurrentDirectory { get; init; }

    public required Func<string, string?> GetEnvironmentVariable { get; init; }

    public required string LocalApplicationData { get; init; }

    public required IAgentRuntimeFactory RuntimeFactory { get; init; }

    public required IVerificationRunner Verifier { get; init; }

    /// <summary>A person's local trust in the commands a project defines; nothing of a project runs or is approved for an agent without it.</summary>
    public required ICommandTrust CommandTrust { get; init; }

    public required IImplementationStateProvider Workspace { get; init; }

    /// <summary>The specification files of a workspace, read by the same provider that observes it, so both always describe the same tree.</summary>
    public ISpecificationDocumentReader SpecificationDocuments => (ISpecificationDocumentReader)Workspace;

    /// <summary>Promotes and archives the specifications of an accepted change. Tests may substitute it to inject failures.</summary>
    public ISpecificationFinalizer Finalizer { get; init; } = new LocalSpecificationFinalizer();

    /// <summary>Where the record of an interrupted specification finalization is kept (under the state root); it also says whether the specification files can be trusted. Tests may substitute it to inject crashes.</summary>
    public IPendingFinalizationStore PendingFinalizations
    {
        get => _pendingFinalizations ??= PendingFinalizationStore.For(GetEnvironmentVariable, LocalApplicationData);
        init => _pendingFinalizations = value;
    }

    /// <summary>How a decision on <paramref name="store"/>'s runs finalizes specifications: the accepted result is kept in the run's directory, outside the project, and the workspace's record under the state root.</summary>
    public SpecificationFinalization FinalizationFor(RunStore store)
        => new(Finalizer, PendingFinalizations, runId => Path.Combine(store.RunDirectory(runId), "finalization"), store.OpenExistingAsync, runId => TryNoteRecoveredCompletion(store, runId), RunStore.MayPass);

    /// <summary>A run a recovery completed must not go on reporting that it ended awaiting the ACCEPT. A note about the run, never state, so failing to write it changes nothing.</summary>
    private void TryNoteRecoveredCompletion(RunStore store, TaskId runId)
    {
        try
        {
            store.WriteOutcome(runId, new RunOutcomeRecord(
                RunOutcomeRecord.CurrentVersion,
                nameof(RunOutcome.Completed),
                ExitCodes.Success,
                "accepted: the accepted finalization was completed by recovery",
                Clock.UtcNow,
                0));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error.WriteLine($"warning: the run outcome could not be recorded ({e.GetType().Name}).");
        }
    }

    public required IClock Clock { get; init; }

    public required IIdSource Ids { get; init; }

    /// <summary>An optional signal outside the console for a person who is not reading it. Off (a no-op) unless composed otherwise; see <see cref="CliEnvironment.NotifyVariable"/>.</summary>
    public IHumanAttentionNotifier Notifier { get; init; } = NoHumanAttentionNotifier.Instance;

    /// <summary>How <c>aw ctl</c> starts a controller that is not running. Null (the default) starts a detached copy of this program; tests substitute their own.</summary>
    public IControllerLauncher? ControllerLauncher { get; init; }

    /// <summary>
    /// The same services for work the controller runs on nobody's console: nothing is written to a terminal (the run's report is its durable state, which clients read), warnings go
    /// to <paramref name="error"/>, no person is assumed to be at a terminal, and the runtime factory and the working directory (where a relative path of a request is resolved)
    /// may be replaced. Each call is one operation of the controller, so it asks the installed harnesses afresh (<see cref="IAgentRuntimeFactory.ForOperation"/>).
    /// </summary>
    public CliServices ForSupervision(TextWriter error, string? currentDirectory = null, IAgentRuntimeFactory? runtimeFactory = null) => new()
    {
        Out = TextWriter.Null,
        Error = error,
        IsTerminal = false,
        IsSupervised = true,
        CurrentDirectory = currentDirectory ?? CurrentDirectory,
        GetEnvironmentVariable = GetEnvironmentVariable,
        LocalApplicationData = LocalApplicationData,
        RuntimeFactory = runtimeFactory ?? RuntimeFactory.ForOperation(),
        Verifier = Verifier,
        CommandTrust = CommandTrust,
        Workspace = Workspace,
        Finalizer = Finalizer,
        PendingFinalizations = PendingFinalizations,
        Clock = Clock,
        Ids = Ids,
        Notifier = Notifier,
        ControllerLauncher = ControllerLauncher,
    };

    /// <summary>What a warning may say about a failure: its message at a terminal, and only its type under supervision, because a message can carry a path or a task's text.</summary>
    public string Describe(Exception failure) => IsSupervised ? failure.GetType().Name : failure.Message;

    /// <summary>
    /// How a workspace is observed: Git's working tree, where a configuration change a person saved through <c>aw project update</c> is not part of any task's work
    /// (<see cref="ProjectConfigLedger"/>).
    /// </summary>
    public static IImplementationStateProvider WorkspaceState(Func<string, string?> getEnvironmentVariable, string localApplicationData)
        => new GitImplementationStateProvider(authorizedChanges: ProjectConfigLedger.For(getEnvironmentVariable, localApplicationData), authority: PendingFinalizationStore.For(getEnvironmentVariable, localApplicationData));

    public static CliServices Production()
    {
        var environment = new Func<string, string?>(Environment.GetEnvironmentVariable);
        var localApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var clock = new SystemClock();

        var streams = StandardStreams.Open();

        return new CliServices
        {
            Out = streams.Out,
            Error = streams.Error,
            Input = streams.Input,
            IsTerminal = !Console.IsInputRedirected && !Console.IsOutputRedirected,
            CurrentDirectory = Directory.GetCurrentDirectory(),
            GetEnvironmentVariable = environment,
            LocalApplicationData = localApplicationData,
            RuntimeFactory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(environment)),
            Verifier = new LocalVerificationRunner(),
            CommandTrust = new LocalCommandTrust(() => RunStore.ResolveRoot(environment, localApplicationData), clock),
            Workspace = WorkspaceState(environment, localApplicationData),
            Clock = clock,
            Ids = new GuidIdSource(),
            Notifier = HumanAttentionNotifiers.Select(environment),
        };
    }
}
