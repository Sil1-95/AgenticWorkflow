using System.Text.Json;
using AgenticWorkflow.Application.Evidence;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

/// <summary>Where and how a Claude Code session's evidence hooks are installed.</summary>
public sealed record ClaudeEvidenceOptions
{
    /// <summary>The AgenticWorkflow-owned hook executable Claude Code starts for each observed event.</summary>
    public required string HookExecutable { get; init; }

    /// <summary>Directory under which per-session channels are created. Outside any workspace. Defaults to a folder in the user's temp directory.</summary>
    public string? EvidenceRoot { get; init; }

    /// <summary>
    /// Whether sessions are also given the workflow's clarification tool: an MCP server hosted by the same executable, a hook that records the agent's
    /// question and stops its turn, and an allow rule for exactly that tool. Off means the agent has no way to ask and is not told it may.
    /// </summary>
    public bool OfferClarification { get; init; }

    /// <summary>
    /// Whether sessions are also given the workflow's WHAT tool, through the same MCP server and hook executable: the agent can propose the WHAT of the task
    /// for a person to approve, and its turn is stopped once the proposal is recorded. Off means the agent has no way to propose and is not told it may.
    /// </summary>
    public bool OfferWhat { get; init; }

    /// <summary>
    /// Whether sessions are also given the workflow's HOW tool, through the same MCP server and hook executable: the agent can propose its implementation
    /// strategy for a person to approve, and its turn is stopped once the proposal is recorded. Off means the agent has no way to propose and is not told it may.
    /// </summary>
    public bool OfferHow { get; init; }

    /// <summary>
    /// Whether sessions are also given the workflow's reclassification tool, through the same MCP server and hook executable: the agent can report new evidence that
    /// invalidates a stage the workflow already settled, and its turn is stopped once the report is recorded so no further edit is made under the stale assumption.
    /// It can only add rigor. Off means the agent has no way to report and is not told it may.
    /// </summary>
    public bool OfferReclassification { get; init; }

    /// <summary>
    /// Whether sessions are also given the workflow's review-request tool: the agent can ask for an independent review of its verified work. It is additive, never
    /// stops the turn and cannot be withdrawn. Off means the agent has no way to ask and is not told it may.
    /// </summary>
    public bool OfferReviewRequest { get; init; }

    /// <summary>
    /// Whether sessions are given the review-report tool, and only that: the session is an independent reviewer, and its turn is stopped once its structured report
    /// is recorded. Set on the profile used for review sessions, never on a working agent's.
    /// </summary>
    public bool OfferReview { get; init; }

    /// <summary>
    /// Whether sessions are also given the workflow's Proof Contract tool: the working agent can submit the structured contract an independent prover will judge. It is additive,
    /// never stops the turn and cannot be withdrawn. Off means the agent has no way to submit one and is not told it may.
    /// </summary>
    public bool OfferProveRequest { get; init; }

    /// <summary>
    /// Whether sessions are given the proof-report tool, and only that: the session is an independent prover, and its turn is stopped once its structured proof is recorded.
    /// Set on the profile used for prove sessions, never on a working agent's.
    /// </summary>
    public bool OfferProve { get; init; }

    /// <summary>
    /// Whether sessions are also given the delegation tool, and by whose authority a delegation is then made: the Primary hands execution to a Worker, and its turn is
    /// stopped once that is recorded. A delegation the Primary chooses (<see cref="DelegationOrigin.Adaptive"/>) must state its concrete reason; one the person
    /// required need not. Null means the tool is not offered. Set only on the profile used for the Primary.
    /// </summary>
    public DelegationOrigin? OfferDelegation { get; init; }

    /// <summary>
    /// Whether sessions are also given the handback tool: the Worker returns delegated work it cannot complete, and its turn is stopped once that is recorded. Set only
    /// on the profile used for the Worker.
    /// </summary>
    public bool OfferHandback { get; init; }

    /// <summary>
    /// Whether sessions are also given the no-change tool: the Primary concludes that the task needs no project change, with evidence, and its turn is stopped once
    /// that is recorded. Set only on the profile used for the Primary.
    /// </summary>
    public bool OfferNoChange { get; init; }

    /// <summary>
    /// Whether sessions are also given the task context reader, through the same MCP server: the agent can read the durable context of the task it works on, which
    /// the controller publishes into the session's channel. It reads only. Off means the agent has no way to read it, so a task that changed since it was given
    /// cannot be worked on or judged by that session.
    /// </summary>
    public bool OfferTaskContext { get; init; }

    /// <summary>
    /// Whether the session's harness asks AgenticWorkflow before every tool (<see cref="ToolGuardHook"/>), so that the controller can lock the session
    /// against changes. Without a lock in place only the commands every session refuses are refused (the workflow's own command line and the prohibited commands),
    /// which every session with a channel asks about. Set only on the profile used for the Primary.
    /// </summary>
    public bool Guarded { get; init; }

    /// <summary>Commands the session's guard refuses besides the product's own (<see cref="ProhibitedCommands"/>): those its tool policy adds.</summary>
    public IReadOnlyList<string> AlsoProhibited { get; init; } = [];

    /// <summary>How the session's harness is told about the channel. Null means Claude Code, the original contract.</summary>
    public IEvidenceChannelHarness? Harness { get; init; }
}

/// <summary>
/// The controller-owned, ephemeral evidence channel of ONE Claude Code session. It owns a directory outside the workspace, the
/// per-session <c>--settings</c> file that points Claude Code's hooks at the AgenticWorkflow hook executable, and the session
/// id the controller chose (<c>--session-id</c>), which the recording hook uses to refuse events of any other session.
/// <para>
/// Nothing global or project-level is touched: the hooks exist only because the session was launched with the settings file
/// as an additional, session-only settings source; Claude Code merges hooks from every source, so existing user and project
/// hooks keep running. The recording hooks are observational and decide nothing; the one hook that can refuse a tool is the guard
/// (<see cref="ToolGuardHook"/>): the workflow's own command line and the prohibited commands always, everything that changes the project while the controller has the session locked. The
/// directory is deleted when the channel is disposed (the session ended).
/// </para>
/// </summary>
public sealed class ClaudeEvidenceChannel : IDisposable
{
    private readonly string _directory;
    private readonly string _runId;
    private readonly string _sessionId;
    private readonly string _settingsPath;
    private readonly string? _mcpConfigPath;
    private readonly IEvidenceChannelHarness _harness;
    private readonly ChannelLaunchFiles _files;
    private readonly bool _clarification;
    private readonly bool _what;
    private readonly bool _how;
    private readonly bool _reclassification;
    private readonly bool _reviewRequest;
    private readonly bool _review;
    private readonly bool _proveRequest;
    private readonly bool _prove;
    private readonly bool _delegation;
    private readonly bool _handback;
    private readonly bool _noChange;
    private readonly bool _guard;
    private readonly bool _taskContext;
    private readonly ChannelOffers _offers;
    private bool _disposed;

    private ClaudeEvidenceChannel(string directory, string runId, string sessionId, IEvidenceChannelHarness harness, ChannelLaunchFiles files, ChannelOffers offers)
    {
        _harness = harness;
        _files = files;
        var settingsPath = files.LaunchFilePath;
        var mcpConfigPath = files.McpConfigPath;
        _reviewRequest = offers.ReviewRequest;
        _review = offers.Review;
        _proveRequest = offers.ProveRequest;
        _prove = offers.Prove;
        _delegation = offers.Delegation is not null;
        _handback = offers.Handback;
        _noChange = offers.NoChange;
        _guard = offers.Guard;
        _taskContext = offers.TaskContext;
        _offers = offers;
        _directory = directory;
        _runId = runId;
        _sessionId = sessionId;
        _settingsPath = settingsPath;
        _mcpConfigPath = mcpConfigPath;
        _clarification = offers.Clarification;
        _what = offers.What;
        _how = offers.How;
        _reclassification = offers.Reclassification;
    }

    /// <summary>The session-only MCP configuration that hosts the workflow tools (clarification, WHAT), or null when the session was given none.</summary>
    public string? McpConfigPath => _mcpConfigPath;

    /// <summary>True when this session was launched with the clarification tool, so its questions can be collected.</summary>
    public bool OffersClarification => _clarification;

    /// <summary>True when this session was launched with the WHAT tool, so its proposals can be collected.</summary>
    public bool OffersWhat => _what;

    /// <summary>True when this session was launched with the HOW tool, so its proposals can be collected.</summary>
    public bool OffersHow => _how;

    public bool OffersReclassification => _reclassification;

    /// <summary>True when this session was launched with the review-request tool, so its requests can be collected.</summary>
    public bool OffersReviewRequest => _reviewRequest;

    /// <summary>True when this session was launched with the review-report tool, so its report can be collected.</summary>
    public bool OffersReview => _review;

    /// <summary>True when this session was launched with the Proof Contract tool, so its contract can be collected.</summary>
    public bool OffersProveRequest => _proveRequest;

    /// <summary>True when this session was launched with the proof-report tool, so its proof can be collected.</summary>
    public bool OffersProve => _prove;

    /// <summary>True when this session was launched with the delegation tool, so the Primary's delegations can be collected.</summary>
    public bool OffersDelegation => _delegation;

    /// <summary>True when this session was launched with the handback tool, so the Worker's handbacks can be collected.</summary>
    public bool OffersHandback => _handback;

    /// <summary>True when this session was launched with the no-change tool, so the Primary's conclusions can be collected.</summary>
    public bool OffersNoChange => _noChange;

    /// <summary>True when this session was launched with the task context reader.</summary>
    public bool OffersTaskContext => _taskContext;

    /// <summary>
    /// Replaces the task context the session's reader serves. It is written whole beside the old one and then put in its place, so a read never sees part of it.
    /// </summary>
    /// <exception cref="IOException">The copy could not be written.</exception>
    public void PublishTaskContext(TaskContextView context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ThrowIfDisposed();

        var temporary = Path.Combine(_directory, $".tmp-{Guid.NewGuid():N}");

        File.WriteAllText(temporary, TaskReadModelJson.Serialize(context));
        File.Move(temporary, Path.Combine(_directory, ClaudeEvidenceFormat.TaskContextFile), overwrite: true);
    }

    /// <summary>True when this session was launched so that it can be locked against changes.</summary>
    public bool IsGuarded => _guard;

    /// <summary>Holds the session to <paramref name="authority"/> for every tool it asks about from now on. Only for a guarded session.</summary>
    public void SetWriteAuthority(WriteAuthority authority)
    {
        ThrowIfDisposed();

        if (!_guard)
            throw new InvalidOperationException("This session was not launched with a lock.");

        ImplementationLock.Set(_directory, authority);
    }

    /// <summary>The Claude session id the session must be launched with.</summary>
    public string SessionId => _sessionId;

    public string Directory => _directory;

    /// <summary>The file the session's harness is launched with: Claude Code's settings file, or Pi's extension.</summary>
    public string SettingsPath => _settingsPath;

    /// <summary>True when this session's tool executions are observed here (<see cref="IEvidenceChannelHarness.ObservesExecutions"/>).</summary>
    public bool ObservesExecutions => _harness.ObservesExecutions(_offers);

    /// <summary>A problem when the launched session did not start as it was asked to (the harness's own report disagrees with the request), null otherwise.</summary>
    public Task<string?> VerifyStartedAsync(CancellationToken cancellationToken) => _harness.VerifyStartedAsync(_directory, _sessionId, _offers, cancellationToken);

    /// <summary>
    /// Creates the channel, or returns null (with <paramref name="failure"/> set) when evidence cannot be set up; the session then
    /// simply runs without it. Nothing here may fail a task.
    /// </summary>
    public static ClaudeEvidenceChannel? TryCreate(
        ClaudeEvidenceOptions options,
        string workspacePath,
        IReadOnlyList<VerificationCheckSpec> checks,
        out string? failure)
        => TryCreate(options, workspacePath, checks, sessionId: null, out failure);

    /// <summary>
    /// As below, optionally also giving the session the clarification tool (<paramref name="clarification"/>). A channel with the tool needs no checks to
    /// observe: the tool is useful to a session that proves nothing.
    /// </summary>
    public static ClaudeEvidenceChannel? TryCreate(
        ClaudeEvidenceOptions options,
        string workspacePath,
        IReadOnlyList<VerificationCheckSpec> checks,
        string? sessionId,
        bool clarification,
        out string? failure)
        => Create(options, workspacePath, checks, sessionId, new ChannelOffers(clarification), out failure);

    /// <summary>As above, also giving the session the WHAT tool (<paramref name="what"/>). A channel with either tool needs no checks to observe.</summary>
    public static ClaudeEvidenceChannel? TryCreate(
        ClaudeEvidenceOptions options,
        string workspacePath,
        IReadOnlyList<VerificationCheckSpec> checks,
        string? sessionId,
        bool clarification,
        bool what,
        out string? failure)
        => Create(options, workspacePath, checks, sessionId, new ChannelOffers(clarification, what), out failure);

    /// <summary>As above, also giving the session the HOW tool (<paramref name="how"/>). A channel with any tool needs no checks to observe.</summary>
    public static ClaudeEvidenceChannel? TryCreate(
        ClaudeEvidenceOptions options,
        string workspacePath,
        IReadOnlyList<VerificationCheckSpec> checks,
        string? sessionId,
        bool clarification,
        bool what,
        bool how,
        out string? failure)
        => Create(options, workspacePath, checks, sessionId, new ChannelOffers(clarification, what, how), out failure);

    /// <summary>As above, also giving the session the reclassification tool (<paramref name="reclassification"/>). A channel with any tool needs no checks to observe.</summary>
    public static ClaudeEvidenceChannel? TryCreate(
        ClaudeEvidenceOptions options,
        string workspacePath,
        IReadOnlyList<VerificationCheckSpec> checks,
        string? sessionId,
        bool clarification,
        bool what,
        bool how,
        bool reclassification,
        out string? failure)
        => Create(options, workspacePath, checks, sessionId, new ChannelOffers(clarification, what, how, reclassification), out failure);

    /// <summary>As above, also giving the session the review-request tool (<paramref name="reviewRequest"/>) or, for an independent reviewer, the review-report tool (<paramref name="review"/>).</summary>
    public static ClaudeEvidenceChannel? TryCreate(
        ClaudeEvidenceOptions options,
        string workspacePath,
        IReadOnlyList<VerificationCheckSpec> checks,
        string? sessionId,
        bool clarification,
        bool what,
        bool how,
        bool reclassification,
        bool reviewRequest,
        bool review,
        out string? failure)
        => Create(options, workspacePath, checks, sessionId, new ChannelOffers(clarification, what, how, reclassification, reviewRequest, review), out failure);

    /// <summary>As above, also giving the session the Proof Contract tool (<paramref name="proveRequest"/>) or, for an independent prover, the proof-report tool (<paramref name="prove"/>).</summary>
    public static ClaudeEvidenceChannel? TryCreate(
        ClaudeEvidenceOptions options,
        string workspacePath,
        IReadOnlyList<VerificationCheckSpec> checks,
        string? sessionId,
        bool clarification,
        bool what,
        bool how,
        bool reclassification,
        bool reviewRequest,
        bool review,
        bool proveRequest,
        bool prove,
        out string? failure)
        => Create(options, workspacePath, checks, sessionId, new ChannelOffers(clarification, what, how, reclassification, reviewRequest, review, proveRequest, prove), out failure);

    /// <summary>As above, giving the session exactly the tools <paramref name="offers"/> names.</summary>
    public static ClaudeEvidenceChannel? TryCreate(
        ClaudeEvidenceOptions options,
        string workspacePath,
        IReadOnlyList<VerificationCheckSpec> checks,
        string? sessionId,
        ChannelOffers offers,
        out string? failure)
        => Create(options, workspacePath, checks, sessionId, offers, out failure);

    /// <summary>
    /// As above, for a conversation that already has an id (a resumed one): the hooks are bound to exactly that Claude session id, so evidence of any
    /// other conversation is still ignored. A null <paramref name="sessionId"/> means a new id is generated, which the launch must then be given.
    /// </summary>
    public static ClaudeEvidenceChannel? TryCreate(
        ClaudeEvidenceOptions options,
        string workspacePath,
        IReadOnlyList<VerificationCheckSpec> checks,
        string? sessionId,
        out string? failure)
        => Create(options, workspacePath, checks, sessionId, new ChannelOffers(), out failure);

    private static ClaudeEvidenceChannel? Create(
        ClaudeEvidenceOptions options,
        string workspacePath,
        IReadOnlyList<VerificationCheckSpec> checks,
        string? sessionId,
        ChannelOffers offers,
        out string? failure)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(offers);

        failure = null;
        string? directory = null;

        try
        {
            if (!File.Exists(options.HookExecutable))
            {
                failure = $"the evidence hook executable '{options.HookExecutable}' does not exist";
                return null;
            }

            if (checks.Count == 0 && !offers.Any && !offers.Guard)
            {
                failure = "there are no checks to observe";
                return null;
            }

            var root = options.EvidenceRoot ?? Path.Combine(Path.GetTempPath(), "AgenticWorkflow", "evidence");
            var runId = Guid.NewGuid().ToString("N");
            sessionId ??= Guid.NewGuid().ToString();

            directory = Path.GetFullPath(Path.Combine(root, runId));

            if (IsInside(directory, workspacePath))
            {
                failure = "the evidence directory would be inside the workspace";
                return null;
            }

            System.IO.Directory.CreateDirectory(directory);

            var config = new ChannelConfig
            {
                RunId = runId,
                SessionId = sessionId,
                Workspace = Path.GetFullPath(workspacePath),
                Clarification = offers.Clarification,
                What = offers.What,
                How = offers.How,
                Reclassification = offers.Reclassification,
                ReviewRequest = offers.ReviewRequest,
                Review = offers.Review,
                ProveRequest = offers.ProveRequest,
                Prove = offers.Prove,
                Delegation = offers.Delegation is not null,
                DelegationReason = offers.Delegation == DelegationOrigin.Adaptive,
                Handback = offers.Handback,
                NoChange = offers.NoChange,
                TaskContext = offers.TaskContext,
                EvidenceCandidate = offers.Prove ? offers.EvidenceCandidate : null,
                Candidates = checks
                    .Select(c => new ChannelCandidate { Executable = c.Executable, Arguments = c.Arguments, WorkingDirectory = c.WorkingDirectory })
                    .ToArray(),
            };

            File.WriteAllText(Path.Combine(directory, ClaudeEvidenceFormat.ConfigFile), JsonSerializer.Serialize(config, ClaudeEvidenceFormat.Json));

            var harness = options.Harness ?? ClaudeChannelHarness.Instance;
            var files = harness.Prepare(options.HookExecutable, directory, offers);

            return new ClaudeEvidenceChannel(directory, runId, sessionId, harness, files, offers);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            failure = $"{e.GetType().Name}: {e.Message}";

            TryDelete(directory);
            return null;
        }
    }

    /// <summary>The launch arguments with the session-only settings and session id added right after the executable. The original list is unchanged.</summary>
    public IReadOnlyList<string> Augment(IReadOnlyList<string> argv, bool nameSession = true)
    {
        ArgumentNullException.ThrowIfNull(argv);

        // nameSession=false: the caller's argv already names (or resumes) this channel's conversation, so it is not named twice.
        return _harness.Augment(argv, _files, _sessionId, nameSession);
    }

    /// <summary>
    /// The questions the agent of THIS session raised with the clarification tool, written between <paramref name="fromTicks"/> (inclusive) and
    /// <paramref name="beforeTicks"/> (exclusive; null means "to now"), oldest first. Only records the hook wrote for this channel's own session count: a record
    /// of another session, an unreadable one or a problem record is never a question.
    /// </summary>
    public IReadOnlyList<AgentClarificationSignal> CollectClarifications(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindClarification, Question: { } question, Reason: { } reason }
                ? new AgentClarificationSignal(question, reason)
                : null);

    /// <summary>
    /// The WHAT proposals the agent of THIS session made with the WHAT tool, between <paramref name="fromTicks"/> (inclusive) and <paramref name="beforeTicks"/>
    /// (exclusive; null means "to now"), oldest first, under the same identity rules as <see cref="CollectClarifications"/>.
    /// </summary>
    public IReadOnlyList<AgentWhatSignal> CollectWhatProposals(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindWhat, What: { } what }
                ? new AgentWhatSignal(what.BaseSpecs, what.Summary, SurfaceDecisions(what.Decisions))
                : null);

    /// <summary>
    /// The HOW proposals the agent of THIS session made with the HOW tool, between <paramref name="fromTicks"/> (inclusive) and <paramref name="beforeTicks"/>
    /// (exclusive; null means "to now"), oldest first, under the same identity rules as <see cref="CollectClarifications"/>.
    /// </summary>
    public IReadOnlyList<AgentHowSignal> CollectHowProposals(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindHow, How: { } how }
                ? new AgentHowSignal(how.BaseDesigns, how.Summary, SurfaceDecisions(how.Decisions))
                : null);

    private static IReadOnlyList<AgentSurfaceDecision> SurfaceDecisions(IReadOnlyList<RawSurfaceDecision> recorded)
        => [.. recorded.Select(d => new AgentSurfaceDecision(d.Decision, d.Artifact, d.Section))];

    /// <summary>
    /// The reclassification reports the agent of THIS session made with the reclassification tool, between <paramref name="fromTicks"/> (inclusive) and
    /// <paramref name="beforeTicks"/> (exclusive; null means "to now"), oldest first, under the same identity rules as <see cref="CollectClarifications"/>.
    /// </summary>
    public IReadOnlyList<AgentReclassificationSignal> CollectReclassifications(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindReclassification, Reclassification: { } report }
                ? new AgentReclassificationSignal(report.Evidence, report.Stage == "what" ? ReclassificationStage.What : ReclassificationStage.How, report.Reason)
                : null);

    /// <summary>
    /// The review requests the agent of THIS session made with the review-request tool, between <paramref name="fromTicks"/> (inclusive) and
    /// <paramref name="beforeTicks"/> (exclusive; null means "to now"), oldest first, under the same identity rules as <see cref="CollectClarifications"/>.
    /// </summary>
    public IReadOnlyList<AgentReviewRequestSignal> CollectReviewRequests(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindReviewRequest, Reason: { } reason }
                ? new AgentReviewRequestSignal(reason)
                : null);

    /// <summary>
    /// The delegations the Primary of THIS session made with the delegation tool, between <paramref name="fromTicks"/> (inclusive) and <paramref name="beforeTicks"/>
    /// (exclusive; null means "to now"), oldest first, under the same identity rules as <see cref="CollectClarifications"/>.
    /// </summary>
    public IReadOnlyList<AgentDelegationSignal> CollectDelegations(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindDelegation, Brief: { } brief }
                ? new AgentDelegationSignal(brief, DelegationReasonNames.Parse(record.Category), record.Reason)
                : null);

    /// <summary>The handbacks the Worker of THIS session raised with the handback tool, in the same window and under the same identity rules.</summary>
    public IReadOnlyList<AgentHandbackSignal> CollectHandbacks(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindHandback, Reason: { } reason }
                ? new AgentHandbackSignal(reason)
                : null);

    /// <summary>
    /// The review reports the reviewer of THIS session submitted with the review tool, between <paramref name="fromTicks"/> (inclusive) and
    /// <paramref name="beforeTicks"/> (exclusive; null means "to now"), oldest first, under the same identity rules as <see cref="CollectClarifications"/>. Only records the
    /// hook wrote for this channel's own session count; nothing is read from the terminal or the transcript.
    /// </summary>
    public IReadOnlyList<AgentReviewSubmission> CollectReviewSubmissions(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindReview, Review: { } review }
                ? new AgentReviewSubmission(
                    review.Verdict,
                    review.Summary,
                    [.. review.Findings.Select(f => new AgentReviewFinding(f.Title, f.Evidence, f.Impact, f.Recommendation, f.Location))],
                    review.Notes)
                : null);

    /// <summary>
    /// The Proof Contracts the working agent of THIS session submitted with the contract tool, between <paramref name="fromTicks"/> (inclusive) and
    /// <paramref name="beforeTicks"/> (exclusive; null means "to now"), oldest first, under the same identity rules as <see cref="CollectClarifications"/>.
    /// </summary>
    public IReadOnlyList<AgentProveRequestSignal> CollectProveRequests(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindProveRequest, ProofContract: { } contract }
                ? new AgentProveRequestSignal(
                    contract.Rationale,
                    [.. contract.Claims.Select(c => new AgentProofClaim(
                        c.Id,
                        c.Statement,
                        [.. c.Evidence.Select(e => new AgentProofEvidenceRequirement(e.Kind, e.Subject))],
                        c.AcceptanceCriterion))])
                : null);

    /// <summary>
    /// The proofs the prover of THIS session submitted with the proof tool, between <paramref name="fromTicks"/> (inclusive) and <paramref name="beforeTicks"/>
    /// (exclusive; null means "to now"), oldest first, under the same identity rules as <see cref="CollectClarifications"/>. Only records the hook wrote for this
    /// channel's own session count; nothing is read from the terminal or the transcript.
    /// </summary>
    public IReadOnlyList<AgentProofSubmission> CollectProofSubmissions(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindProof, Proof: { } proof }
                ? new AgentProofSubmission(
                    proof.Summary,
                    [.. proof.Claims.Select(c => new AgentProofClaimResult(c.ClaimId, c.Verdict, [.. c.Evidence], c.Summary))])
                : null);

    /// <summary>The no-change conclusions the Primary of THIS session reported with the no-change tool, in the same window and under the same identity rules.</summary>
    public IReadOnlyList<AgentNoChangeSignal> CollectNoChangeReports(long fromTicks, long? beforeTicks)
        => CollectSignals(
            fromTicks,
            beforeTicks,
            record => record is { Kind: ClaudeEvidenceFormat.KindNoChange, NoChange: { } report } && ClaudeClarificationServer.NoChangeCategoryOf(report.Category) is { } category
                ? new AgentNoChangeSignal(category, report.Rationale, report.Evidence)
                : null);

    private IReadOnlyList<TSignal> CollectSignals<TSignal>(long fromTicks, long? beforeTicks, Func<RawEvent, TSignal?> pick)
        where TSignal : class
    {
        ThrowIfDisposed();

        var found = new List<(long Ticks, string Name, TSignal Signal)>();
        var observed = new HashSet<(string Kind, string ToolUseId)>();

        foreach (var name in System.IO.Directory.EnumerateFiles(_directory, ClaudeEvidenceFormat.EventPrefix + "*").Select(Path.GetFileName).OfType<string>())
        {
            if (ClaudeEvidenceFormat.TicksOf(name, ClaudeEvidenceFormat.EventPrefix) is not { } ticks || ticks < fromTicks || (beforeTicks is { } limit && ticks >= limit))
                continue;

            try
            {
                var record = JsonSerializer.Deserialize<RawEvent>(File.ReadAllText(Path.Combine(_directory, name)), ClaudeEvidenceFormat.Json);

                if (record is not null
                    && string.Equals(record.SessionId, _sessionId, StringComparison.Ordinal)
                    && string.Equals(record.RunId, _runId, StringComparison.Ordinal)
                    && pick(record) is { } signal)
                {
                    // One tool call is one signal, however many times it was observed: a second record of the same call (this session's same tool-use id) never becomes a second signal.
                    if (record.ToolUseId is { Length: > 0 } callId && !observed.Add((record.Kind, callId)))
                        continue;

                    found.Add((ticks, name, signal));
                }
            }
            catch (Exception e) when (e is JsonException or IOException)
            {
                // An unreadable record is not a signal; it cannot make one up.
            }
        }

        return [.. found.OrderBy(f => f.Ticks).ThenBy(f => f.Name, StringComparer.Ordinal).Select(f => f.Signal)];
    }

    /// <summary>Starts a new turn window: records written from now on belong to the next turn.</summary>
    public void MarkTurnStart()
    {
        ThrowIfDisposed();

        var ticks = DateTime.UtcNow.Ticks;
        File.WriteAllText(Path.Combine(_directory, ClaudeEvidenceFormat.MarkFileName(ticks)), string.Empty);
    }

    /// <summary>
    /// Records that the controller sends this session a turn at <paramref name="ticks"/>. A reviewer or prover accepts one structured report, and an author one WHAT
    /// proposal, per turn: the controller may refuse one and ask for a correction in the same conversation, and only a later turn lets the session's tool accept
    /// another. A session that submits nothing of the kind has no use for the record, so none is written.
    /// </summary>
    public void MarkSubmissionTurn(long ticks)
    {
        ThrowIfDisposed();

        if (!_review && !_prove && !_what)
            return;

        File.WriteAllText(Path.Combine(_directory, ClaudeEvidenceFormat.TurnFileName(ticks)), string.Empty);
    }

    /// <summary>What the hooks recorded since the latest <see cref="MarkTurnStart"/>, translated. Never throws for bad records; they become problems.</summary>
    public ObservedTurnEvidence Collect()
    {
        ThrowIfDisposed();

        var problems = new List<string>();
        var names = System.IO.Directory.EnumerateFiles(_directory).Select(Path.GetFileName).OfType<string>().ToList();

        var marks = names.Select(n => ClaudeEvidenceFormat.TicksOf(n, ClaudeEvidenceFormat.MarkPrefix)).OfType<long>().ToList();

        if (marks.Count == 0)
        {
            return new ObservedTurnEvidence(ClaudeEvidenceFormat.RuntimeName, [], ["no_turn_window: no turn was started on this channel"]);
        }

        var windowStart = marks.Max();
        var events = new List<RawEvent>();

        foreach (var name in names.Where(n => n.StartsWith(ClaudeEvidenceFormat.EventPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            if (ClaudeEvidenceFormat.TicksOf(name, ClaudeEvidenceFormat.EventPrefix) is not { } ticks)
            {
                problems.Add($"unrecognised_record: '{name}'");
                continue;
            }

            if (ticks <= windowStart)
            {
                continue; // an earlier turn: never evidence for this one
            }

            try
            {
                var evt = JsonSerializer.Deserialize<RawEvent>(File.ReadAllText(Path.Combine(_directory, name)), ClaudeEvidenceFormat.Json);
                events.Add(evt ?? throw new JsonException("null record"));
            }
            catch (Exception e) when (e is JsonException or IOException)
            {
                problems.Add($"unreadable_record: '{name}' ({e.GetType().Name})");
            }
        }

        // A reviewer or prover is sent one turn per report attempt (a correction or a reminder is a second turn in the same conversation), each with its own prompt.
        var controllerTurns = names.Count(n => ClaudeEvidenceFormat.TicksOf(n, ClaudeEvidenceFormat.TurnPrefix) is { } sent && sent >= windowStart);

        return ClaudeEvidenceTranslator.Translate(_runId, _sessionId, events, problems, controllerTurns);
    }

    /// <summary>The handler time (ms) of every record written so far, for overhead measurement. Diagnostic only.</summary>
    public IReadOnlyList<long> HandlerMilliseconds()
    {
        var result = new List<long>();

        foreach (var path in System.IO.Directory.EnumerateFiles(_directory, ClaudeEvidenceFormat.EventPrefix + "*"))
        {
            try
            {
                if (JsonSerializer.Deserialize<RawEvent>(File.ReadAllText(path), ClaudeEvidenceFormat.Json) is { } evt)
                {
                    result.Add(evt.HandlerMs);
                }
            }
            catch (Exception e) when (e is JsonException or IOException)
            {
                // diagnostics only
            }
        }

        return result;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        TryDelete(_directory);
    }

    /// <summary>The MCP configuration of a session that may ask a question: this executable, started in its MCP-server mode. Session-only; no user or project file is read or written.</summary>
    internal static string McpConfigJson(string hookExecutable, string channelDirectory)
        => JsonSerializer.Serialize(
            new
            {
                mcpServers = new Dictionary<string, object>
                {
                    [ClaudeEvidenceFormat.ServerName] = new { command = Path.GetFullPath(hookExecutable), args = new[] { ClaudeEvidenceFormat.McpModeArgument, channelDirectory } },
                },
            },
            new JsonSerializerOptions { WriteIndented = true });

    /// <summary>
    /// The settings JSON for <c>--settings</c>: observational command hooks, for each workflow tool the session was given the hook that records it and the
    /// allow rule for exactly that tool, the start mark of a session the workflow depends on, and the guard asked before a tool runs. Nothing else.
    /// </summary>
    internal static string SettingsJson(string hookExecutable, string channelDirectory, ChannelOffers offers)
    {
        var command = $"\"{Forward(hookExecutable)}\" \"{Forward(channelDirectory)}\"";

        object Hook() => new { type = "command", command };

        string[] tools =
        [
            .. new (bool Offered, string Tool)[]
            {
                (offers.Clarification, ClaudeEvidenceFormat.ClarificationToolFullName),
                (offers.What, ClaudeEvidenceFormat.WhatToolFullName),
                (offers.How, ClaudeEvidenceFormat.HowToolFullName),
                (offers.Reclassification, ClaudeEvidenceFormat.ReclassificationToolFullName),
                (offers.ReviewRequest, ClaudeEvidenceFormat.ReviewRequestToolFullName),
                (offers.Review, ClaudeEvidenceFormat.ReviewToolFullName),
                (offers.ProveRequest, ClaudeEvidenceFormat.ProveRequestToolFullName),
                (offers.Prove, ClaudeEvidenceFormat.ProofToolFullName),
                (offers.Delegation is not null, ClaudeEvidenceFormat.DelegationToolFullName),
                (offers.Handback, ClaudeEvidenceFormat.HandbackToolFullName),
                (offers.NoChange, ClaudeEvidenceFormat.NoChangeToolFullName),
            }.Where(entry => entry.Offered).Select(entry => entry.Tool),
        ];

        var hooks = new Dictionary<string, object[]>
        {
            // Outcome and duration of command tools only; the batch event carries every tool, so reads cost nothing extra.
            ["PostToolUse"] = [new { matcher = "Bash|PowerShell", hooks = new[] { Hook() } }, .. tools.Select(tool => new { matcher = tool, hooks = new[] { Hook() } })],
            ["PostToolUseFailure"] = [new { matcher = "Bash|PowerShell", hooks = new[] { Hook() } }],
            ["PostToolBatch"] = [new { hooks = new[] { Hook() } }],
        };

        if (offers.Required)
            hooks["SessionStart"] = [new { hooks = new[] { new { type = "command", command = $"{command} {HooksStartedHook.ModeArgument}" } } }];

        // A guard that cannot answer (it cannot be started, fails or hangs) refuses the tool, in a Claude Code that knows "onFailure" (2.1.295 or later).
        var asked = $"{command} {ToolGuardHook.ModeArgument}{string.Concat(offers.AlsoProhibited.Select(prohibited => $" {Quoted(prohibited)}"))}";
        var guard = new[] { new { type = "command", command = asked, timeout = GuardTimeoutSeconds, onFailure = "block" } };

        // No matcher: a locked session is asked about every tool, including ones this product does not know. Any other is asked about the shell.
        hooks["PreToolUse"] = offers.Guard ? [new { hooks = guard }] : [new { matcher = ToolGuardHook.ClaudeShellMatcher, hooks = guard }];

        var settings = new Dictionary<string, object> { ["hooks"] = hooks };

        // The reader is allowed like the signals and, unlike them, no hook observes it: a read is not something the controller records.
        // A prover's file observation is allowed with them: the tool records what it reads itself, so no hook observes it either.
        string[] allowed =
        [
            .. tools,
            .. offers.TaskContext ? [ClaudeEvidenceFormat.TaskContextToolFullName] : Array.Empty<string>(),
            .. offers.Prove ? [ClaudeEvidenceFormat.FileObservationToolFullName] : Array.Empty<string>(),
        ];

        if (allowed.Length > 0)
            settings["permissions"] = new { allow = allowed };

        return JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
    }

    private const int GuardTimeoutSeconds = 60;

    private static string Forward(string path)
    {
        if (path.Contains('"'))
        {
            throw new ArgumentException("A path used in a hook command must not contain a double quote.", nameof(path));
        }

        return path.Replace('\\', '/');
    }

    /// <summary>One argument of a hook command, which a shell reads: plain command words only, so that quoting it is enough.</summary>
    private static string Quoted(string words)
        => words.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '/' or '=')
            ? $"\"{words}\""
            : throw new ArgumentException("A command the guard refuses must be plain words.", nameof(words));

    private static bool IsInside(string path, string container)
    {
        var parent = Path.GetFullPath(container).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

        return Path.GetFullPath(path).StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDelete(string? directory)
    {
        if (directory is null)
        {
            return;
        }

        try
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // best effort: the directory is ephemeral and outside the workspace
        }
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(_disposed, this);
}
