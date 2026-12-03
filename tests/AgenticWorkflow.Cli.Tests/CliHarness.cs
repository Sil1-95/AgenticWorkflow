using System.Diagnostics;
using AgenticWorkflow.Application;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Cli;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Cli.Trust;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Execution.Local;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>A scripted <see cref="IAgentRuntime"/>: what each turn does to the workspace and how it ends is decided by the test. No model, no Herdr.</summary>
internal sealed class ScriptedRuntime : IAgentRuntime, IImplementationGuard
{
    private readonly HashSet<AgentSessionId> _locked = [];

    /// <summary>For every working agent's prompt, in order, whether its session was locked against changes. A scripted turn reads it to stand for a harness that refuses edits.</summary>
    public List<bool> LockedPrompts { get; } = [];

    /// <summary>True while the working agent's last prompt was sent to a locked session.</summary>
    public bool IsLocked => LockedPrompts.Count > 0 && LockedPrompts[^1];

    public bool CanGuard(ProfileId profile, AgentSessionPurpose purpose) => true;

    public Task SetWriteAuthorityAsync(AgentSessionId session, WriteAuthority authority, CancellationToken cancellationToken = default)
    {
        if (!authority.IsImplementation)
            _locked.Add(session);
        else
            _locked.Remove(session);

        return Task.CompletedTask;
    }

    public List<AgentSessionRequest> StartRequests { get; } = [];

    public List<string> Prompts { get; } = [];

    /// <summary>What was sent to the independent reviewer sessions, in order; the working agent's prompts stay in <see cref="Prompts"/>.</summary>
    public List<string> ReviewerPrompts { get; } = [];

    /// <summary>Called for each turn of an independent reviewer session, with the workspace path. It is where a test makes the reviewer touch the workspace or fail.</summary>
    public Func<int, string, CancellationToken, Task<AgentTurnOutcome>> ReviewerTurn { get; set; } = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

    /// <summary>What was sent to the independent prover sessions, in order.</summary>
    public List<string> ProverPrompts { get; } = [];

    /// <summary>Called for each turn of an independent prover session, with the workspace path. It is where a test makes the prover touch the workspace or fail.</summary>
    public Func<int, string, CancellationToken, Task<AgentTurnOutcome>> ProverTurn { get; set; } = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

    public List<AgentSessionId> Stopped { get; } = [];

    /// <summary>Called for turn 1, 2, ... with the workspace path. Return the turn's outcome.</summary>
    public Func<int, string, CancellationToken, Task<AgentTurnOutcome>> Turn { get; set; } = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

    /// <summary>The workspace of a runtime that has only resumed sessions, as one continuing a run recorded elsewhere does.</summary>
    public string? ResumedWorkspace { get; set; }

    /// <summary>When set, starting the session fails like a runtime that never became ready.</summary>
    public Exception? StartFailure { get; set; }

    /// <summary>Why the session asked for cannot be launched, or null: a profile whose harness cannot be run. Such a session never starts and is not counted.</summary>
    public Func<AgentSessionRequest, string?>? LaunchProblem { get; set; }

    /// <summary>Called while a session starts, with the request: where a test plays a harness that needs a person before it is ready (it may use <see cref="AgentSessionRequest.StartupInteractions"/>).</summary>
    public Func<AgentSessionRequest, CancellationToken, Task>? OnStart { get; set; }

    private int _turns;
    private int _reviewers;
    private int _provers;

    /// <summary>The id of a Worker's session. Its prompts and turns are the working agents' (<see cref="Prompts"/>, <see cref="Turn"/>).</summary>
    public const string WorkerSession = "scripted-worker";

    /// <summary>The scripted id of a reviewer session; the Primary's session is always <c>scripted-1</c>.</summary>
    public static bool IsReviewer(AgentSessionId session) => session.Value.StartsWith(ReviewerSessionPrefix, StringComparison.Ordinal);

    public const string ReviewerSessionPrefix = "scripted-review-";

    /// <summary>The scripted id of a prover session.</summary>
    public static bool IsProver(AgentSessionId session) => session.Value.StartsWith(ProverSessionPrefix, StringComparison.Ordinal);

    public const string ProverSessionPrefix = "scripted-prove-";

    /// <summary>An observation that the agent is waiting for a person in its own interface (the session stays alive; nothing here can answer it).</summary>
    public static AgentTurnOutcome Wait(string what = "approve Bash: rm -rf build")
        => Wait(what, new NativeAttachTarget("scripted-core", "scripted-1"));

    /// <summary>As <see cref="Wait(string)"/> with an explicit attach target (null: the runtime does not know where the person answers).</summary>
    public static AgentTurnOutcome Wait(string what, NativeAttachTarget? target)
        => AgentTurnOutcome.AwaitingHuman(new AgentInteraction(AgentInteractionKind.Permission, what, target));

    public async Task<AgentSessionId> StartSessionAsync(AgentSessionRequest request, CancellationToken cancellationToken = default)
    {
        if (LaunchProblem?.Invoke(request) is { } problem)
            throw new AgentRuntimeException(problem);

        StartRequests.Add(request);

        if (StartFailure is { } failure)
            throw failure;

        if (OnStart is { } onStart)
            await onStart(request, cancellationToken);

        return new AgentSessionId(request.Purpose switch
        {
            AgentSessionPurpose.Review => $"{ReviewerSessionPrefix}{++_reviewers}",
            AgentSessionPurpose.Prove => $"{ProverSessionPrefix}{++_provers}",
            AgentSessionPurpose.Worker => WorkerSession,
            _ => "scripted-1",
        });
    }

    public Task<AgentTurnNumber> SendTurnAsync(AgentSessionId session, string prompt, CancellationToken cancellationToken = default)
    {
        (IsReviewer(session) ? ReviewerPrompts : IsProver(session) ? ProverPrompts : Prompts).Add(prompt);

        if (!IsReviewer(session) && !IsProver(session))
            LockedPrompts.Add(_locked.Contains(session));

        return Task.FromResult(new AgentTurnNumber(++_turns));
    }

    public Task<AgentTurnOutcome> WaitForTurnAsync(AgentSessionId session, AgentTurnNumber turn, TimeSpan timeout, CancellationToken cancellationToken = default)
        => (IsReviewer(session) ? ReviewerTurn : IsProver(session) ? ProverTurn : Turn)(turn.Value, StartRequests.FirstOrDefault()?.WorkspacePath ?? ResumedWorkspace!, cancellationToken);

    public Task StopSessionAsync(AgentSessionId session, CancellationToken cancellationToken = default)
    {
        Stopped.Add(session);
        return Task.CompletedTask;
    }
}

/// <summary>
/// The optional resume capability of the scripted runtime: the first session's conversation is named after the profile, and a resume attaches a new session
/// to whatever conversation it is given (the test decides what that is).
/// </summary>
internal sealed class ScriptedConversations(ScriptedRuntime runtime) : IAgentConversationRuntime
{
    public const string RuntimeKind = "scripted";

    public const string FirstReference = "scripted-conversation-1";

    public const string WorkerReference = "scripted-worker-conversation";

    private readonly Dictionary<AgentSessionId, AgentConversationRef> _resumed = [];

    public List<(AgentSessionRequest Request, AgentConversationRef Conversation)> Resumes { get; } = [];

    /// <summary>When set, resuming fails with it (a runtime that cannot be reached, or says the conversation does not exist).</summary>
    public Exception? ResumeFailure { get; set; }

    public bool CanResume(ProfileId profile) => true;

    public AgentConversationRef? ConversationOf(AgentSessionId session)
    {
        if (ScriptedRuntime.IsReviewer(session))
        {
            // an independent reviewer is always a conversation of its own, named after its session
            var reviewer = runtime.StartRequests.First(r => r.Purpose == AgentSessionPurpose.Review);
            return new AgentConversationRef(reviewer.Profile, RuntimeKind, $"scripted-conversation-of-{session.Value}");
        }

        if (ScriptedRuntime.IsProver(session))
        {
            // an independent prover is always a conversation of its own, named after its session
            var prover = runtime.StartRequests.First(r => r.Purpose == AgentSessionPurpose.Prove);
            return new AgentConversationRef(prover.Profile, RuntimeKind, $"scripted-conversation-of-{session.Value}");
        }

        // a resumed session is the conversation it was attached to
        if (_resumed.TryGetValue(session, out var resumed))
            return resumed;

        if (session.Value == ScriptedRuntime.WorkerSession)
            return new AgentConversationRef(runtime.StartRequests.First(r => r.Purpose == AgentSessionPurpose.Worker).Profile, RuntimeKind, WorkerReference);

        var start = runtime.StartRequests.FirstOrDefault(r => r.Purpose == AgentSessionPurpose.Primary);
        return start is null ? null : new AgentConversationRef(start.Profile, RuntimeKind, FirstReference);
    }

    public Task<AgentSessionId> ResumeSessionAsync(AgentSessionRequest request, AgentConversationRef conversation, CancellationToken cancellationToken = default)
    {
        Resumes.Add((request, conversation));
        runtime.ResumedWorkspace ??= request.WorkspacePath;

        if (ResumeFailure is { } failure)
            return Task.FromException<AgentSessionId>(failure);

        var session = new AgentSessionId(request.Purpose == AgentSessionPurpose.Worker ? "scripted-worker-resumed" : "scripted-resumed");
        _resumed[session] = conversation;
        return Task.FromResult(session);
    }
}

/// <summary>
/// The optional signal capability of the scripted runtime: a turn can "raise" a clarification (the test decides which turns), exactly as a runtime would
/// report one for that session and turn.
/// </summary>
internal sealed class ScriptedSignals : IAgentSignalSource
{
    /// <summary>The question reported for the n-th turn collected (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentClarificationSignal> ByTurn { get; } = [];

    private int _collected;

    /// <summary>The WHAT proposal reported for the n-th WHAT collection (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentWhatSignal> WhatByTurn { get; } = [];

    private int _whatCollected;

    /// <summary>The HOW proposal reported for the n-th HOW collection (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentHowSignal> HowByTurn { get; } = [];

    private int _howCollected;

    /// <summary>Writes the design a scripted proposal is about before it is reported, as <see cref="Author"/> does for a WHAT.</summary>
    public Func<AgentHowSignal, AgentHowSignal> HowAuthor { get; set; } = signal => signal;

    public Task<IReadOnlyList<AgentHowSignal>> CollectHowProposalsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentHowSignal>>(HowByTurn.TryGetValue(++_howCollected, out var signal) ? [HowAuthor(signal)] : []);

    /// <summary>The reclassification reported for the n-th reclassification collection (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentReclassificationSignal> ReclassByTurn { get; } = [];

    private int _reclassCollected;

    public Task<IReadOnlyList<AgentReclassificationSignal>> CollectReclassificationsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentReclassificationSignal>>(ReclassByTurn.TryGetValue(++_reclassCollected, out var signal) ? [signal] : []);

    /// <summary>The review report submitted by the n-th reviewer turn collected (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentReviewSubmission> ReviewByCall { get; } = [];

    private int _reviewCollected;

    public Task<IReadOnlyList<AgentReviewSubmission>> CollectReviewSubmissionsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentReviewSubmission>>(ReviewByCall.TryGetValue(++_reviewCollected, out var submission) ? [submission] : []);

    /// <summary>The review request the agent raised in the n-th working agent turn collected (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentReviewRequestSignal> ReviewRequestByTurn { get; } = [];

    private int _reviewRequestCollected;

    public Task<IReadOnlyList<AgentReviewRequestSignal>> CollectReviewRequestsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentReviewRequestSignal>>(ReviewRequestByTurn.TryGetValue(++_reviewRequestCollected, out var signal) ? [signal] : []);

    /// <summary>The Proof Contract the agent submitted in the n-th working agent turn collected (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentProveRequestSignal> ProveRequestByTurn { get; } = [];

    private int _proveRequestCollected;

    public Task<IReadOnlyList<AgentProveRequestSignal>> CollectProveRequestsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentProveRequestSignal>>(ProveRequestByTurn.TryGetValue(++_proveRequestCollected, out var signal) ? [signal] : []);

    /// <summary>The proof submitted by the n-th prover turn collected (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentProofSubmission> ProofByCall { get; } = [];

    private int _proofCollected;

    public Task<IReadOnlyList<AgentProofSubmission>> CollectProofSubmissionsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentProofSubmission>>(ProofByCall.TryGetValue(++_proofCollected, out var submission) ? [submission] : []);

    public bool CanSignal(ProfileId profile) => true;

    /// <summary>The delegation the Primary raised in the n-th Primary turn collected (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentDelegationSignal> DelegationByTurn { get; } = [];

    private int _delegationCollected;

    public Task<IReadOnlyList<AgentDelegationSignal>> CollectDelegationsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentDelegationSignal>>(DelegationByTurn.TryGetValue(++_delegationCollected, out var signal) ? [signal] : []);

    /// <summary>The handback the Worker raised in the n-th Worker turn collected (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentHandbackSignal> HandbackByTurn { get; } = [];

    private int _handbackCollected;

    public Task<IReadOnlyList<AgentHandbackSignal>> CollectHandbacksAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentHandbackSignal>>(HandbackByTurn.TryGetValue(++_handbackCollected, out var signal) ? [signal] : []);

    /// <summary>The no-change conclusion the Primary raised in the n-th Primary turn collected (1-based across the run's processes), if any.</summary>
    public Dictionary<int, AgentNoChangeSignal> NoChangeByTurn { get; } = [];

    private int _noChangeCollected;

    public Task<IReadOnlyList<AgentNoChangeSignal>> CollectNoChangeReportsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentNoChangeSignal>>(NoChangeByTurn.TryGetValue(++_noChangeCollected, out var signal) ? [signal] : []);

    /// <summary>Writes the files a scripted proposal is about before it is reported, as the proposing agent would have.</summary>
    public Func<AgentWhatSignal, AgentWhatSignal> Author { get; set; } = signal => signal;

    public Task<IReadOnlyList<AgentWhatSignal>> CollectWhatProposalsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentWhatSignal>>(WhatByTurn.TryGetValue(++_whatCollected, out var signal) ? [Author(signal)] : []);

    public Task<IReadOnlyList<AgentClarificationSignal>> CollectClarificationsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AgentClarificationSignal>>(ByTurn.TryGetValue(++_collected, out var signal) ? [signal] : []);
}

/// <summary>Hands the CLI a <see cref="ScriptedRuntime"/> and records what the CLI created and disposed.</summary>
internal sealed class ScriptedRuntimeFactory : IAgentRuntimeFactory
{
    public ScriptedRuntime Runtime { get; } = new();

    /// <summary>Set to give the runtime the resume capability; null (the default) is a runtime that cannot resume.</summary>
    public ScriptedConversations? Conversations { get; set; }

    /// <summary>Set to give the runtime the signal capability; null (the default) is a runtime the agent cannot ask a question through.</summary>
    public ScriptedSignals? Signals { get; set; }

    /// <summary>The task context reader the runtime offers; null is a runtime whose agents cannot read it.</summary>
    public ScriptedTaskContext? TaskContext { get; set; } = new();

    public int Created { get; private set; }

    public int Disposed { get; private set; }

    /// <summary>The execution settings each host was created with, one entry per host created: the run's recorded ones.</summary>
    public List<RunSettings> Settings { get; } = [];

    /// <summary>Prerequisites to report; empty means everything is present.</summary>
    public List<Prerequisite> Unmet { get; } = [];

    /// <summary>When set, every host this factory creates names this isolated session (as a Herdr-hosted runtime does), so supervision records it.</summary>
    public string? OwnedSession { get; set; }

    /// <summary>The sessions a controller was asked to end because a dead controller left them behind.</summary>
    public List<string> OrphanStops { get; } = [];

    /// <summary>What ending an orphaned session reports: true is "confirmed gone".</summary>
    public bool OrphanStopSucceeds { get; set; } = true;

    public Task<bool> StopOrphanedSessionAsync(string session, CancellationToken cancellationToken)
    {
        OrphanStops.Add(session);

        return Task.FromResult(OrphanStopSucceeds);
    }

    /// <summary>Harnesses whose program is missing, with what is reported about each; a check that does not ask about one never sees it.</summary>
    public Dictionary<string, string> MissingHarnesses { get; } = [];

    /// <summary>Profiles whose harness cannot honour them, with what is wrong: refused when checked, and when a session of one is wanted.</summary>
    public Dictionary<string, string> UnlaunchableProfiles { get; } = [];

    public IReadOnlyList<Prerequisite> CheckPrerequisites(IReadOnlyCollection<string> harnesses)
    {
        if (Unmet.Count > 0)
            return Unmet;

        var missing = harnesses.Where(MissingHarnesses.ContainsKey).Select(h => new Prerequisite(h, null, MissingHarnesses[h])).ToList();

        return missing.Count > 0 ? missing : [new Prerequisite("scripted runtime", "in-memory", null)];
    }

    /// <summary>What each runtime was asked to launch, one entry per host created: the run's recorded bindings.</summary>
    public List<RunBindings> Launches { get; } = [];

    /// <summary>What <see cref="ValidateExecution"/> reports for every execution configuration; empty means the scripted runtime honours anything its harness supports.</summary>
    public List<string> ExecutionProblems { get; } = [];

    /// <summary>What <see cref="DescribeHarnesses"/> answers.</summary>
    public IReadOnlyList<HarnessCapabilities> Catalogs { get; set; } = [];

    public IReadOnlyList<HarnessCapabilities> DescribeHarnesses() => Catalogs;

    public IReadOnlyList<string> ValidateExecution(ProfileId profile, ExecutionConfiguration execution)
        => ExecutionProblems.Count > 0
            ? [.. ExecutionProblems]
            : UnlaunchableProfiles.TryGetValue(profile.Value, out var problem) ? [problem]
            : Harnesses.IsSupported(execution.Harness) ? [] : [$"harness '{execution.Harness}' is not supported"];

    /// <summary>Where each host was asked to show its agents, one entry per host created; null is "in an isolated core".</summary>
    public List<RunDisplayRecord?> Displays { get; } = [];

    /// <summary>When set, creating a host fails with this, as an unforeseen failure of the real runtime would.</summary>
    public Exception? CreateFailure { get; set; }

    public AgentRuntimeHost Create(RunSettings settings, TaskId runId, RunBindings bindings, RunDisplayRecord? display = null)
    {
        if (CreateFailure is { } failure)
            throw failure;

        Created++;
        Settings.Add(settings);
        Launches.Add(bindings);
        Displays.Add(display);
        Runtime.LaunchProblem = request => UnlaunchableProfiles.GetValueOrDefault(request.Profile.Value);

        if (Signals is not null)
        {
            Signals.Author = signal => ScriptedWhat.Author(signal, settings.Workspace, Runtime.Prompts);
            Signals.HowAuthor = signal => ScriptedHow.Author(signal, settings.Workspace, Runtime.Prompts);
        }

        return new AgentRuntimeHost(Runtime, null, new Owner(this), Conversations, Signals, OwnedSession, Runtime, TaskContext);
    }

    private sealed class Owner(ScriptedRuntimeFactory factory) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            factory.Disposed++;
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>Keeps what each session was last given to read of its task.</summary>
internal sealed class ScriptedTaskContext : IAgentTaskContextAccess
{
    public List<(AgentSessionId Session, TaskContextView Context)> Published { get; } = [];

    public bool CanReadTaskContext(ProfileId profile, AgentSessionPurpose purpose) => true;

    public Task PublishTaskContextAsync(AgentSessionId session, TaskContextView context, CancellationToken cancellationToken)
    {
        Published.Add((session, context));
        return Task.CompletedTask;
    }
}

/// <summary>Every project's commands are trusted already.</summary>
internal sealed class TrustingCommandTrust : ICommandTrust
{
    public CommandTrustStatus StatusOf(string workspace, CommandPolicy policy) => new(policy.IsEmpty ? CommandTrustState.NotRequired : CommandTrustState.Trusted);

    public void Approve(string workspace, CommandPolicy policy)
    {
    }

    public int Revoke(string workspace) => 0;
}

/// <summary>
/// An <see cref="IHumanAttentionNotifier"/> that never shows anything: it records each notice with the console text at that moment, and can be told to
/// report a problem or to throw.
/// </summary>
internal sealed class RecordingNotifier(Func<string> console) : IHumanAttentionNotifier
{
    private readonly object _gate = new();
    private readonly TaskCompletionSource _called = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<(HumanAttentionNotice Notice, string Console)> Calls { get; } = [];

    /// <summary>Completes when the first notice arrives.</summary>
    public Task Called => _called.Task;

    /// <summary>When set, the notifier reports this as the reason it could not show the notice.</summary>
    public string? Problem { get; set; }

    /// <summary>When set, the notifier throws it.</summary>
    public Exception? Failure { get; set; }

    public Task<string?> NotifyAsync(HumanAttentionNotice notice, CancellationToken cancellationToken)
    {
        lock (_gate)
            Calls.Add((notice, console()));

        _called.TrySetResult();

        if (Failure is { } failure)
            throw failure;

        return Task.FromResult(Problem);
    }
}

/// <summary>
/// The console of a test. The command under test writes it, from its background work too (a desktop notification's outcome), while the test or a test double may be
/// reading it, so every access is serialized as the process console's own writer serializes writes: a plain <see cref="StringWriter"/> read during a write throws.
/// </summary>
internal sealed class TestConsole : StringWriter
{
    private readonly object _gate = new();

    public override void Write(char value)
    {
        lock (_gate)
            base.Write(value);
    }

    public override void Write(char[] buffer, int index, int count)
    {
        lock (_gate)
            base.Write(buffer, index, count);
    }

    public override void Write(string? value)
    {
        lock (_gate)
            base.Write(value);
    }

    public override void WriteLine(string? value)
    {
        lock (_gate)
            base.WriteLine(value);
    }

    public override string ToString()
    {
        lock (_gate)
            return base.ToString();
    }

    /// <summary>Forgets what was written so far.</summary>
    public void Clear()
    {
        lock (_gate)
            GetStringBuilder().Clear();
    }
}

/// <summary>
/// A real Git repository plus a disposable state home, wired into the real CLI composition with every part real except the agent runtime:
/// real SQLite event stream, real Git implementation fingerprints, real <see cref="LocalVerificationRunner"/>, real command code.
/// </summary>
internal sealed class CliHarness : IDisposable
{
    public const string Symbol = "AW_SCRIPTED_SYMBOL";

    private readonly string _root;

    public CliHarness(string? config = null)
    {
        Notifier = new RecordingNotifier(() => Out.ToString());
        _root = Path.Combine(Path.GetTempPath(), "aw-cli-tests-" + Guid.NewGuid().ToString("N")[..12]);
        Workspace = Path.Combine(_root, "repo");
        Home = Path.Combine(_root, "home");

        Directory.CreateDirectory(Workspace);
        Directory.CreateDirectory(Home);

        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "commit.gpgsign", "false");
        Git("config", "core.autocrlf", "false");

        Write("src/Existing.txt", "existing\n");
        Write("README.md", "fixture\n");
        Git("add", "-A");
        Git("commit", "-q", "-m", "initial");

        if (config is not null)
            Write(ProjectControlFiles.ConfigPath, config);
    }

    public string Workspace { get; }

    public string Home { get; }

    public TestConsole Out { get; } = new();

    public TestConsole Error { get; } = new();

    /// <summary>What the CLI reads as standard input (only <c>aw ctl send</c> reads it).</summary>
    public TextReader Input { get; set; } = TextReader.Null;

    /// <summary>Whether input and output look like a terminal to the CLI (a person is then assumed to be attending).</summary>
    public bool IsTerminal { get; set; }

    public ScriptedRuntimeFactory Factory { get; } = new();

    /// <summary>The finalizer composed instead of the real one, for a test that injects a failure into promoting and archiving.</summary>
    public AgenticWorkflow.Application.Finalization.ISpecificationFinalizer? Finalizer { get; set; }

    /// <summary>The record of an interrupted finalization composed instead of the real one, for a test that injects a crash between its steps.</summary>
    public AgenticWorkflow.Application.Finalization.IPendingFinalizationStore? PendingFinalizations { get; set; }

    /// <summary>The runtime factory composed instead of <see cref="Factory"/>, for a test about the factory itself.</summary>
    public IAgentRuntimeFactory? RuntimeFactory { get; set; }

    /// <summary>Whose commands are trusted. Most tests are about the work of a project the person trusted; <see cref="UseLocalCommandTrust"/> puts the real record in its place.</summary>
    public ICommandTrust CommandTrust { get; private set; } = new TrustingCommandTrust();

    /// <summary>The trust record the product keeps, in this harness's state home: nothing is trusted until a test trusts it.</summary>
    public CliHarness UseLocalCommandTrust()
    {
        CommandTrust = new LocalCommandTrust(() => Home, new SystemClock());

        return this;
    }

    /// <summary>The desktop-notification seam: records instead of showing anything.</summary>
    public RecordingNotifier Notifier { get; }

    /// <summary>How <c>aw ctl</c> starts a controller. Null (the default) is the real detached process; controller tests substitute an in-process one.</summary>
    public AgenticWorkflow.Cli.Controller.IControllerLauncher? ControllerLauncher { get; set; }

    /// <summary>Environment seen by the CLI. <c>AGENTICWORKFLOW_HOME</c> points at the disposable home unless a test removes it.</summary>
    public Dictionary<string, string?> Environment { get; } = [];

    /// <summary>The profile <see cref="ValidConfig"/> defines and selects for the Primary unless a test says otherwise.</summary>
    public const string DefaultProfile = "claude-default";

    private const string DefaultProfiles = """{ "claude-default": { "harness": "claude-code" } }""";

    /// <summary>
    /// A valid project config. A Reviewer or Prover has a default only when one is named. The acceptance policy is stated explicitly (default <c>human</c>: most CLI tests exercise the ACCEPT gate; the product default is
    /// <c>none</c>, covered by <c>AcceptancePolicyCliTests</c>). Pass <c>null</c> to omit the member and get the product default.
    /// </summary>
    public static string ValidConfig(
        string toolchain = "dotnet",
        string profile = DefaultProfile,
        int maxTurns = 3,
        string extra = "",
        string? acceptance = "human",
        string? reviewer = null,
        string? prover = null,
        string profiles = DefaultProfiles)
        => $$"""
            {
              "version": 2,
              {{(acceptance is null ? string.Empty : $"\"acceptance\": \"{acceptance}\",")}}
              "roles": {{Roles(profile, reviewer, prover)}},
              "profiles": {{profiles}},
              "toolchain": "{{toolchain}}",
              "maxTurns": {{maxTurns}},
              {{extra}}
              "verification": [
                { "id": "symbol_present", "executable": "git", "arguments": ["grep", "--untracked", "-q", "-F", "{{Symbol}}", "--", "src"] }
              ],
              "scope": { "writable": ["src/**"], "protected": ["src/locked.txt"] }
            }
            """;

    private static string Roles(string primary, string? reviewer, string? prover)
    {
        var selected = new[] { ("primary", primary), ("reviewer", reviewer), ("prover", prover) }
            .Where(role => role.Item2 is not null)
            .Select(role => $"\"{role.Item1}\": \"{role.Item2}\"");

        return $"{{ {string.Join(", ", selected)} }}";
    }

    public CliServices Services(TextWriter? output = null, TextWriter? error = null)
    {
        Environment.TryAdd(CliEnvironment.HomeVariable, Home);

        // The optional timing diagnostic writes to stderr; a developer's own shell setting must not leak into tests that assert on it. A test can still set it.
        Environment.TryAdd(CliEnvironment.TimingVariable, null);

        var environment = new Func<string, string?>(name => Environment.TryGetValue(name, out var value) ? value : System.Environment.GetEnvironmentVariable(name));
        var localApplicationData = Path.Combine(_root, "localappdata");

        return new CliServices
        {
            Out = output ?? Out,
            Error = error ?? Error,
            Input = Input,
            IsTerminal = IsTerminal,
            CurrentDirectory = Workspace,
            GetEnvironmentVariable = environment,
            LocalApplicationData = localApplicationData,
            RuntimeFactory = RuntimeFactory ?? Factory,
            Verifier = new LocalVerificationRunner(),
            CommandTrust = CommandTrust,
            Workspace = CliServices.WorkspaceState(environment, localApplicationData),
            Finalizer = Finalizer ?? new AgenticWorkflow.Execution.Local.LocalSpecificationFinalizer(),
            PendingFinalizations = PendingFinalizations ?? PendingFinalizationStore.For(environment, localApplicationData),
            Clock = new SystemClock(),
            Ids = new GuidIdSource(),
            Notifier = Notifier,
            ControllerLauncher = ControllerLauncher,
        };
    }

    public Task<int> RunAsync(CancellationToken cancellationToken, params string[] args)
        => new CliApp(Services()).RunAsync(args, cancellationToken);

    /// <summary>Runs a command with its own output writers, as a second terminal would, so it can be used while a run is still going.</summary>
    public async Task<(int Exit, string Out, string Error)> RunSeparatelyAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await new CliApp(Services(output, error)).RunAsync(args, CancellationToken.None);

        return (exit, output.ToString(), error.ToString());
    }

    public Task<int> RunAsync(params string[] args) => RunAsync(CancellationToken.None, args);

    /// <summary>The run id the CLI printed first.</summary>
    public TaskId PrintedRunId()
    {
        var line = Out.ToString().Split('\n').First(l => l.StartsWith("Run: ", StringComparison.Ordinal)).Trim();

        return new TaskId(Guid.Parse(line["Run: ".Length..]));
    }

    /// <summary>The gate id the last output named in its "aw accept ... --gate &lt;id&gt;" action line.</summary>
    public GateId PrintedGateId()
    {
        var line = Out.ToString().Split('\n').Last(l => l.Contains("aw accept ", StringComparison.Ordinal) && l.Contains("--gate ", StringComparison.Ordinal)).Trim();

        return new GateId(Guid.Parse(line[(line.IndexOf("--gate ", StringComparison.Ordinal) + "--gate ".Length)..].Trim()));
    }

    /// <summary>The question id the last output named in its "aw answer ... --question &lt;id&gt;" action line.</summary>
    public GateId PrintedQuestionId()
    {
        var line = Out.ToString().Split('\n').Last(l => l.Contains("aw answer ", StringComparison.Ordinal) && l.Contains("--question ", StringComparison.Ordinal)).Trim();
        var rest = line[(line.IndexOf("--question ", StringComparison.Ordinal) + "--question ".Length)..].Trim();

        return new GateId(Guid.Parse(rest.Split(' ')[0]));
    }

    /// <summary>The proposal id the last output named in its "aw approve ... --gate &lt;id&gt;" action line.</summary>
    public GateId PrintedWhatId()
    {
        var line = Out.ToString().Split('\n').Last(l => l.Contains("aw approve ", StringComparison.Ordinal) && l.Contains("--gate ", StringComparison.Ordinal)).Trim();
        var rest = line[(line.IndexOf("--gate ", StringComparison.Ordinal) + "--gate ".Length)..].Trim();

        return new GateId(Guid.Parse(rest.Split(' ')[0]));
    }

    /// <summary>Forgets what was printed so far, as a new process would start with clean output.</summary>
    public void ResetOutput()
    {
        Out.Clear();
        Error.Clear();
    }

    public void Write(string relative, string content)
    {
        var path = Path.Combine(Workspace, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public string Git(params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = Workspace, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };

        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        return process.ExitCode == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error}");
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);

            Directory.Delete(_root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // temp cleanup is best effort
        }
    }
}
