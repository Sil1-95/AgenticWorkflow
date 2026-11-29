using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// Signals scripted by the turn that raises them (the n-th turn sent by the whole run, 1-based), so a script does not depend on how often the runner reads.
/// </summary>
internal sealed class TurnSignals(FakeAgentRuntime runtime) : IAgentSignalSource
{
    private readonly Dictionary<int, List<object>> _raised = [];

    /// <summary>Which (profile, purpose) launches can signal; null means all.</summary>
    public Func<ProfileId, AgentSessionPurpose, bool>? Capability { get; set; }

    public void OnTurn(int turn, params object[] signals)
    {
        if (!_raised.TryGetValue(turn, out var list))
            _raised[turn] = list = [];

        list.AddRange(signals);
    }

    public bool CanSignal(ProfileId profile) => CanSignal(profile, AgentSessionPurpose.Primary);

    public bool CanSignal(ProfileId profile, AgentSessionPurpose purpose) => Capability?.Invoke(profile, purpose) ?? true;

    public Task<IReadOnlyList<AgentClarificationSignal>> CollectClarificationsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentClarificationSignal>();

    public Task<IReadOnlyList<AgentWhatSignal>> CollectWhatProposalsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentWhatSignal>();

    public Task<IReadOnlyList<AgentHowSignal>> CollectHowProposalsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentHowSignal>();

    public Task<IReadOnlyList<AgentReclassificationSignal>> CollectReclassificationsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentReclassificationSignal>();

    public Task<IReadOnlyList<AgentNoChangeSignal>> CollectNoChangeReportsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentNoChangeSignal>();

    public Task<IReadOnlyList<AgentDelegationSignal>> CollectDelegationsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentDelegationSignal>();

    public Task<IReadOnlyList<AgentHandbackSignal>> CollectHandbacksAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentHandbackSignal>();

    public Task<IReadOnlyList<AgentReviewSubmission>> CollectReviewSubmissionsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentReviewSubmission>();

    public Task<IReadOnlyList<AgentReviewRequestSignal>> CollectReviewRequestsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentReviewRequestSignal>();

    public Task<IReadOnlyList<AgentProveRequestSignal>> CollectProveRequestsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentProveRequestSignal>();

    public Task<IReadOnlyList<AgentProofSubmission>> CollectProofSubmissionsAsync(AgentSessionId session, AgentTurnNumber turn, CancellationToken cancellationToken = default) => Raised<AgentProofSubmission>();

    private Task<IReadOnlyList<T>> Raised<T>()
        => Task.FromResult<IReadOnlyList<T>>(_raised.TryGetValue(runtime.Sends.Count, out var signals) ? [.. signals.OfType<T>()] : []);
}

/// <summary>
/// How EXECUTE is composed: the Primary always starts and keeps the work unless the task's execution strategy and a recorded delegation say otherwise; a Worker is a
/// separate conversation that exists only then; which profiles are selected decides nothing; whatever needs deciding returns to the Primary's own conversation.
/// Also: a first attempt the runtime could not carry out can be retried.
/// </summary>
public sealed class ExecutionCompositionRunnerTests
{
    private const string PrimaryProfileName = "strong-primary";
    private const string WorkerProfileName = "local-worker";
    private const string Brief = "Rename GetMeal() to GetFood() in src and tests.";
    private const string Rationale = "The local worker has the repository tooling this rename needs.";

    private sealed class Rig
    {
        public required DirectHarness H { get; init; }

        public required string Primary { get; init; }

        public required string? Worker { get; init; }

        public required TurnSignals Signals { get; init; }

        public required FakeConversationRuntime Conversations { get; init; }

        public InMemoryConversationStore PrimaryStore { get; } = new();

        public InMemoryConversationStore WorkerStore { get; } = new();

        public FakeBaselineSink Baselines { get; } = new();

        public DirectTaskDefinition Definition(int maxTurns = 3)
        {
            var good = H.Definition(maxTurns);

            return new DirectTaskDefinition(good.Objective, good.WorkspacePath, new ProfileId(Primary), good.Scope, good.Checks, maxTurns)
            {
                Specification = good.Specification,
                WorkerProfile = Worker is null ? null : new ProfileId(Worker),
            };
        }

        /// <summary>A new runner over the same durable state, as a restarted controller builds one.</summary>
        public DirectPathRunner Runner()
            => new(
                H.Service,
                H.Runtime,
                H.Workspace,
                H.Verifier,
                options: null,
                evidence: null,
                new AgentConversationSupport(Conversations, PrimaryStore) { WorkerStore = WorkerStore },
                new AgentClarificationSupport(Signals, Baselines, H.Snapshots, H.UnjudgedTurns),
                guard: H.Runtime);

        public Task<DirectRunResult> RunAsync(int maxTurns = 3) => Runner().RunAsync(Fixture.TaskOne, Definition(maxTurns));

        public Task<DirectRunResult> ContinueAsync(int maxTurns = 3) => Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, Definition(maxTurns), Baselines.Original[0].Baseline);

        public Task<WorkflowTask> LoadAsync() => H.ReloadAsync();

        public IReadOnlyList<(string Profile, AgentSessionPurpose Purpose)> Starts => [.. H.Runtime.Starts.Select(s => (s.Profile.Value, s.Purpose))];

        public string Prompt(int turn) => H.Runtime.Sends[turn - 1].Prompt;
    }

    private static async Task<Rig> NewRigAsync(
        ExecutionStrategy strategy = ExecutionStrategy.Adaptive,
        string primary = PrimaryProfileName,
        string? worker = WorkerProfileName,
        bool whatRequired = false,
        bool reviewRequired = false,
        string? reviewerProfile = null,
        bool proveRequired = false,
        string? proverProfile = null)
    {
        var h = await DirectHarness.CreateAsync(
            bindPrimary: false,
            whatRequired: whatRequired,
            reviewRequired: reviewRequired,
            reviewerProfile: reviewerProfile,
            proveRequired: proveRequired,
            proverProfile: proverProfile,
            strategy: strategy);

        WhatFixtures.Seed(h.Workspace);

        h.Snapshot = (await h.Service.BindRoleAsync(h.Snapshot, DirectPathRoles.Primary, Profile(primary), Fixture.Launch)).Snapshot;

        if (worker is not null)
            h.Snapshot = (await h.Service.BindRoleAsync(h.Snapshot, DirectPathRoles.Worker, Profile(worker), Fixture.Launch)).Snapshot;

        var rig = new Rig { H = h, Primary = primary, Worker = worker, Signals = new TurnSignals(h.Runtime), Conversations = new FakeConversationRuntime(h.Runtime) };
        rig.Baselines.Observe(h);
        return rig;
    }

    private static Core.Roles.Profile Profile(string id) => Fixture.Profile(id, "code_edit", "repository_tools", "fresh_context");

    private static AgentDelegationSignal Delegate(string brief = Brief) => new(brief, DelegationReasonCategory.Specialization, Rationale);

    /// <summary>What a Primary that must delegate sends: a brief alone, the reason being the person's.</summary>
    private static AgentDelegationSignal ForcedDelegation(string brief = Brief) => new(brief);

    private static AgentWhatSignal What() => WhatFixtures.Signal();

    private static AgentHowSignal How()
        => new("Rename in place.", "Greeting and its tests.", null, null, "Callers must follow.", null, "Two strategies are plausible.");

    private static AgentProveRequestSignal ProofContract()
        => new(
            "The rename must keep every caller compiling.",
            [new AgentProofClaim("c1", "No caller of GetMeal() is left behind.", [new AgentProofEvidenceRequirement("verification", DirectHarness.TestsCheck.Value)], "The suite passes.")]);

    /// <summary>The Worker's profile cannot be launched until the returned repair is run.</summary>
    private static Action MakeWorkerUnavailable(Rig rig)
    {
        rig.H.Runtime.RefuseStart = request => request.Purpose == AgentSessionPurpose.Worker ? new AgentRuntimeException("the local model server is not installed") : null;

        return () => rig.H.Runtime.RefuseStart = null;
    }

    /// <summary>Puts a blocked task back to work and retries it, as 'aw continue' does.</summary>
    private static async Task<DirectRunResult> RetryAsync(Rig rig)
    {
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        return await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), rig.Baselines.Original[0].Baseline);
    }

    /// <summary>The Primary delegates in turn 1 and the Worker renames in turn 2: the ACCEPT gate is open.</summary>
    private static async Task<Rig> DelegatedAndImplementedAsync(ExecutionStrategy strategy = ExecutionStrategy.Adaptive)
    {
        var rig = await NewRigAsync(strategy);
        rig.Signals.OnTurn(1, Delegate());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.RunAsync()).Status);
        return rig;
    }

    // ---- Adaptive: the work stays with the Primary -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(WorkerProfileName)]
    [InlineData(PrimaryProfileName)]
    [InlineData(null)]
    public async Task An_adaptive_task_starts_only_the_Primary_which_implements_itself_whatever_Worker_is_selected(string? worker)
    {
        var rig = await NewRigAsync(worker: worker);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary)], rig.Starts);
        Assert.Single(rig.H.Runtime.Sends);
        Assert.Contains("Work in this session by default", rig.Prompt(1), StringComparison.Ordinal);
        Assert.Contains("delegate_execution", rig.Prompt(1), StringComparison.Ordinal);
        Assert.Empty(rig.WorkerStore.Records);

        var model = TaskReadModelProjector.Project(await rig.LoadAsync());
        Assert.Empty(model.Delegations);
        Assert.Equal("primary", model.Executor);
        Assert.True(model.Roles.Single(r => r.Role == "primary").Materialized);

        var selected = model.Roles.SingleOrDefault(r => r.Role == "worker");
        Assert.Equal(worker, selected?.Profile);
        Assert.False(selected?.Materialized ?? false);
    }

    [Fact]
    public async Task A_change_across_many_files_alone_does_not_start_a_Worker()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();

            for (var i = 0; i < 120; i++)
                rig.H.Workspace.Files[$"src/Generated{i}.cs"] = $"// caller {i} uses GetFood";
        }));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Single(rig.H.Runtime.Starts);
        Assert.Empty((await rig.LoadAsync()).Delegations);
    }

    // ---- delegation ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_delegation_for_a_concrete_reason_starts_a_separate_Worker_conversation_only_after_the_Primary_stopped()
    {
        var rig = await NewRigAsync();
        var startsAtFirstStop = new List<int>();
        rig.H.Runtime.OnStop = () =>
        {
            startsAtFirstStop.Add(rig.H.Runtime.Starts.Count);
            return Task.CompletedTask;
        };
        rig.Signals.OnTurn(1, Delegate());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary), (WorkerProfileName, AgentSessionPurpose.Worker)], rig.Starts);

        // one writer at a time: the Primary's session is stopped before the Worker's is even started
        Assert.Equal(rig.H.Runtime.Sends[0].Session, rig.H.Runtime.Stops[0]);
        Assert.Equal(1, startsAtFirstStop[0]);
        Assert.NotEqual(rig.H.Runtime.Sends[0].Session, rig.H.Runtime.Sends[1].Session);

        Assert.Equal(new ProfileId(PrimaryProfileName), rig.PrimaryStore.Records[Fixture.TaskOne].Conversation.Profile);
        Assert.Equal(new ProfileId(WorkerProfileName), rig.WorkerStore.Records[Fixture.TaskOne].Conversation.Profile);
    }

    [Fact]
    public async Task A_delegation_is_recorded_with_its_revision_profiles_brief_and_reason()
    {
        var rig = await DelegatedAndImplementedAsync();
        var task = await rig.LoadAsync();

        var delegation = Assert.Single(task.Delegations);
        Assert.Equal(task.CurrentSemanticRevisionId, delegation.SemanticRevisionId);
        Assert.Equal((new ProfileId(PrimaryProfileName), new ProfileId(WorkerProfileName)), (delegation.PrimaryProfile, delegation.WorkerProfile));
        Assert.Equal((DelegationOrigin.Adaptive, DelegationReasonCategory.Specialization, Rationale, Brief), (delegation.Origin, delegation.Category, delegation.Rationale, delegation.Brief));
        Assert.Equal(rig.H.Runtime.Sends[0].Session.Value, delegation.PrimarySession);

        var model = TaskReadModelProjector.Project(task);
        Assert.Equal("worker", model.Executor);
        var view = Assert.Single(model.Delegations);
        Assert.True(view.IsActive);
        Assert.Equal(Rationale, view.Reason);
        Assert.True(model.Roles.Single(r => r.Role == "worker").Materialized);
    }

    [Fact]
    public async Task The_Worker_receives_a_bounded_context_packet_and_not_the_Primarys_prompt()
    {
        var rig = await DelegatedAndImplementedAsync();
        var packet = rig.Prompt(2);

        Assert.Contains("You are the Worker", packet, StringComparison.Ordinal);
        Assert.Contains("Rename the public method", packet, StringComparison.Ordinal);
        Assert.Contains(Brief, packet, StringComparison.Ordinal);
        Assert.Contains(Rationale, packet, StringComparison.Ordinal);
        Assert.Contains("return_execution", packet, StringComparison.Ordinal);
        Assert.DoesNotContain("Work in this session by default", packet, StringComparison.Ordinal);
        Assert.DoesNotContain("delegate_execution", packet, StringComparison.Ordinal);
        Assert.DoesNotContain("propose_what", packet, StringComparison.Ordinal);
        Assert.DoesNotContain("propose_how", packet, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Work_the_Primary_did_before_delegating_is_kept_and_shown_to_the_Worker()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, Delegate());
        rig.H.Runtime.Enqueue(new TurnScript(() => rig.H.Workspace.Files["src/Prepared.cs"] = "// prepared"), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.True(rig.H.Workspace.Files.ContainsKey("src/Prepared.cs"));
        Assert.Contains("src/Prepared.cs", rig.Prompt(2), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_adaptive_delegation_without_a_concrete_reason_records_nothing()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, new AgentDelegationSignal(Brief));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("delegation_invalid", result.Reason, StringComparison.Ordinal);
        Assert.Single(rig.H.Runtime.Starts);
        Assert.Empty((await rig.LoadAsync()).Delegations);
    }

    [Fact]
    public async Task A_delegation_raised_with_another_signal_records_nothing()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, Delegate(), new AgentClarificationSignal("Which name?", "It is not in the repository."));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.Contains("delegation_conflict", result.Reason, StringComparison.Ordinal);
        Assert.Empty((await rig.LoadAsync()).Delegations);
        Assert.Empty((await rig.LoadAsync()).Gates);
    }

    [Fact]
    public async Task A_delegation_with_no_Worker_selected_pauses_the_task_until_one_is_bound()
    {
        var rig = await NewRigAsync(worker: null);
        rig.Signals.OnTurn(1, Delegate());

        var paused = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.WorkerUnbound, paused.Status);
        Assert.Single(rig.H.Runtime.Starts);
        var blocked = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, blocked.WorkflowState);
        Assert.Empty(blocked.Delegations);
        var missing = Assert.Single(TaskReadModelProjector.Project(blocked).MissingBindings);
        Assert.Equal(("worker", "delegation_requested"), (missing.Role, missing.Reason));

        var resumed = (await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne)).Snapshot;
        await rig.H.Service.BindRoleAsync(resumed, DirectPathRoles.Worker, Profile(WorkerProfileName), Fixture.Launch);
        rig.Signals.OnTurn(2, Delegate());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());
        var definition = rig.Definition() with { WorkerProfile = new ProfileId(WorkerProfileName) };

        var result = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, definition, rig.Baselines.Original[0].Baseline);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary), (WorkerProfileName, AgentSessionPurpose.Worker)], rig.Starts);
    }

    [Fact]
    public async Task A_task_paused_for_want_of_a_Worker_may_be_continued_by_the_Primary_without_one()
    {
        var rig = await NewRigAsync(worker: null);
        rig.Signals.OnTurn(1, Delegate());
        await rig.RunAsync();
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), rig.Baselines.Original[0].Baseline);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Single(rig.H.Runtime.Starts);
        Assert.Single(rig.Conversations.Resumes);
    }

    [Fact]
    public async Task A_run_that_names_another_Worker_than_the_bound_one_is_refused_before_any_agent_starts()
    {
        var rig = await NewRigAsync();

        var result = await rig.Runner().RunAsync(Fixture.TaskOne, rig.Definition() with { WorkerProfile = new ProfileId("another-worker") });

        Assert.Equal(DirectRunStatus.Rejected, result.Status);
        Assert.Contains("profile_mismatch", result.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.H.Runtime.Starts);
    }

    // ---- a selected Worker that cannot be started --------------------------------------------------------------------------------------

    [Fact]
    public async Task An_unavailable_Worker_is_never_asked_for_while_the_Primary_does_the_work()
    {
        var rig = await NewRigAsync();
        var asked = new List<AgentSessionPurpose>();
        rig.H.Runtime.RefuseStart = request =>
        {
            asked.Add(request.Purpose);
            return null;
        };
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal([AgentSessionPurpose.Primary], asked);
    }

    [Theory]
    [InlineData(ExecutionStrategy.Adaptive)]
    [InlineData(ExecutionStrategy.DelegateExecution)]
    public async Task A_delegation_to_a_Worker_that_cannot_be_started_records_nothing_and_keeps_the_Primarys_conversation(ExecutionStrategy strategy)
    {
        var rig = await NewRigAsync(strategy);
        MakeWorkerUnavailable(rig);
        rig.Signals.OnTurn(1, Delegate());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.WorkerUnavailable, result.Status);
        Assert.StartsWith("worker_unavailable:", result.Reason, StringComparison.Ordinal);
        Assert.Contains("the local model server is not installed", result.Reason, StringComparison.Ordinal);
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary)], rig.Starts);   // nothing stood in for the Worker
        Assert.Single(rig.H.Runtime.Sends);
        Assert.Equal(new ProfileId(PrimaryProfileName), rig.PrimaryStore.Records[Fixture.TaskOne].Conversation.Profile);
        Assert.Empty(rig.WorkerStore.Records);

        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.True(WorkerUnavailableBlock.IsBlockedBy(task));
        Assert.Empty(task.Delegations);
        Assert.Null(task.ActiveDelegation);
        Assert.Equal(HumanInputKind.OriginalTask, RecoverableContinuation.Find(task)!.Kind);

        var model = TaskReadModelProjector.Project(task);
        Assert.Equal("primary", model.Executor);
        Assert.False(model.Roles.Single(r => r.Role == "worker").Materialized);
        Assert.Contains(RecoveryAction.Continue, model.Recovery!.Actions);
    }

    [Fact]
    public async Task Once_the_Worker_can_be_started_the_Primarys_own_conversation_resumes_and_delegates_again()
    {
        var rig = await NewRigAsync();
        var repair = MakeWorkerUnavailable(rig);
        rig.Signals.OnTurn(1, Delegate());
        await rig.RunAsync();
        var primaryConversation = rig.PrimaryStore.Records[Fixture.TaskOne].Conversation;

        repair();
        rig.Signals.OnTurn(2, Delegate());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await RetryAsync(rig);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        var resume = Assert.Single(rig.Conversations.Resumes);
        Assert.Equal((AgentSessionPurpose.Primary, primaryConversation), (resume.Request.Purpose, resume.Conversation));
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary), (WorkerProfileName, AgentSessionPurpose.Worker)], rig.Starts);
        Assert.Contains("No delegation is active", rig.Prompt(2), StringComparison.Ordinal);
        Assert.Single((await rig.LoadAsync()).Delegations);
    }

    [Fact]
    public async Task A_Primary_may_finish_the_work_itself_when_its_Worker_still_cannot_be_started()
    {
        var rig = await NewRigAsync();
        MakeWorkerUnavailable(rig);
        rig.Signals.OnTurn(1, Delegate());
        await rig.RunAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await RetryAsync(rig);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Single(rig.H.Runtime.Starts);
        Assert.Empty((await rig.LoadAsync()).Delegations);
    }

    [Fact]
    public async Task A_second_delegation_to_a_Worker_whose_conversation_cannot_be_resumed_records_nothing()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, Delegate());
        rig.Signals.OnTurn(2, new AgentHandbackSignal("The brief is too narrow."));
        rig.Signals.OnTurn(3, Delegate("Rename it in the tests as well."));
        rig.Conversations.RefuseResume = request => request.Purpose == AgentSessionPurpose.Worker ? new AgentRuntimeException("the local model server went away") : null;

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.WorkerUnavailable, result.Status);
        Assert.Equal(2, rig.H.Runtime.Starts.Count);   // the lost conversation was not silently replaced by a fresh Worker
        var task = await rig.LoadAsync();
        Assert.Single(task.Delegations);
        Assert.Null(task.ActiveDelegation);
        Assert.True(WorkerUnavailableBlock.IsBlockedBy(task));
    }

    // ---- which roles materialized ------------------------------------------------------------------------------------------------------

    private static string Reference(Rig rig, int turn) => rig.Conversations.ConversationOf(rig.H.Runtime.Sends[turn - 1].Session)!.Reference;

    private static IEnumerable<(string Role, string Profile, string Session)> Instances(WorkflowTask task)
        => task.RoleInstances.Select(i => (i.Role.Value, i.Profile.Value, i.Session));

    [Fact]
    public async Task Each_role_is_recorded_as_materialized_with_its_own_conversation_when_it_starts()
    {
        var rig = await DelegatedAndImplementedAsync();

        Assert.Equal(
            [("primary", PrimaryProfileName, Reference(rig, 1)), ("worker", WorkerProfileName, Reference(rig, 2))],
            Instances(await rig.LoadAsync()));
    }

    [Fact]
    public async Task A_Worker_that_could_not_be_started_is_not_materialized_and_may_be_rebound_before_it_is_delegated_to_again()
    {
        var rig = await NewRigAsync();
        var repair = MakeWorkerUnavailable(rig);
        rig.Signals.OnTurn(1, Delegate());
        await rig.RunAsync();

        var blocked = await rig.LoadAsync();
        Assert.Equal(["primary"], blocked.RoleInstances.Select(i => i.Role.Value));
        Assert.False(blocked.HasMaterialized(WellKnownRoles.Worker));

        await rig.H.Service.RebindRoleAsync(await rig.H.Service.LoadAsync(Fixture.TaskOne), DirectPathRoles.Worker, Profile("other-worker"), BindingChangeOrigin.Human, Fixture.Launch);
        repair();
        rig.Signals.OnTurn(2, Delegate());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        var result = await rig.Runner().RecoverHumanInputAsync(
            Fixture.TaskOne, rig.Definition() with { WorkerProfile = new ProfileId("other-worker") }, rig.Baselines.Original[0].Baseline);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary), ("other-worker", AgentSessionPurpose.Worker)], rig.Starts);
        Assert.Equal(AgentSessionPurpose.Primary, Assert.Single(rig.Conversations.Resumes).Request.Purpose);

        // the resumed Primary is the instance already recorded: nothing is recorded for it twice
        Assert.Equal(["primary", "worker"], (await rig.LoadAsync()).RoleInstances.Select(i => i.Role.Value));
    }

    [Theory]
    [InlineData("reviewer")]
    [InlineData("prover")]
    public async Task A_judge_materializes_only_once_a_conversation_of_it_has_started(string role)
    {
        var review = role == "reviewer";
        var rig = await NewRigAsync(
            ExecutionStrategy.PrimaryOnly,
            reviewRequired: review,
            reviewerProfile: review ? "independent-reviewer" : null,
            proveRequired: !review,
            proverProfile: review ? null : "independent-prover");

        if (!review)
            rig.Signals.OnTurn(1, ProofContract());

        rig.H.Runtime.RefuseStart = request => request.Purpose is AgentSessionPurpose.Review or AgentSessionPurpose.Prove
            ? new AgentRuntimeException("the judge is not installed")
            : null;
        rig.H.Runtime.Enqueue(review ? [rig.H.Renames()] : [DirectHarness.DoesNothing(), rig.H.Renames()]);

        await rig.RunAsync();

        Assert.False((await rig.LoadAsync()).HasMaterialized(new RoleId(role)));

        var started = await NewRigAsync(
            ExecutionStrategy.PrimaryOnly,
            reviewRequired: review,
            reviewerProfile: review ? "independent-reviewer" : null,
            proveRequired: !review,
            proverProfile: review ? null : "independent-prover");

        if (!review)
            started.Signals.OnTurn(1, ProofContract());

        started.H.Runtime.Enqueue(review ? [started.H.Renames()] : [DirectHarness.DoesNothing(), started.H.Renames()]);

        await started.RunAsync();   // the judge starts and submits nothing

        var task = await started.LoadAsync();
        Assert.Empty(task.Reviews);
        Assert.Empty(task.Proofs);
        Assert.True(task.HasMaterialized(new RoleId(role)));
        Assert.Equal($"independent-{role}", task.LatestInstanceOf(new RoleId(role))!.Profile.Value);
    }

    // ---- delegation asks for no formal proof of its own --------------------------------------------------------------------------------

    [Fact]
    public async Task A_trivial_forced_delegation_completes_through_a_separate_Worker_without_any_Proof_Contract()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution);
        rig.Signals.OnTurn(1, ForcedDelegation("Say hi."));
        rig.H.Verifier.Override = _ => new CheckExecution(0, false, TimeSpan.FromMilliseconds(1), "hi", string.Empty);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Reworks());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary), (WorkerProfileName, AgentSessionPurpose.Worker)], rig.Starts);
        Assert.NotEqual(rig.H.Runtime.Sends[0].Session, rig.H.Runtime.Sends[1].Session);
        var task = await rig.LoadAsync();
        Assert.False(task.IsProveRequired);
        Assert.Empty(task.ProofContracts);
        Assert.Empty(task.Proofs);
    }

    [Fact]
    public async Task Work_that_requires_formal_proof_is_not_delegated_before_its_Proof_Contract_exists()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution, proveRequired: true, proverProfile: "independent-prover");
        rig.Signals.OnTurn(1, ForcedDelegation());
        rig.Signals.OnTurn(2, ForcedDelegation());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ProofContractMissing, result.Status);
        Assert.Contains("request_prove", rig.Prompt(2), StringComparison.Ordinal);
        Assert.Single(rig.H.Runtime.Starts);

        var task = await rig.LoadAsync();
        Assert.Empty(task.Delegations);
        Assert.Empty(task.ImplementationRevisions);
    }

    [Fact]
    public async Task Work_that_requires_formal_proof_is_delegated_once_the_Primary_bound_the_contract_which_the_Worker_works_under()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution, proveRequired: true, proverProfile: "independent-prover");
        rig.Signals.OnTurn(1, ForcedDelegation());
        rig.Signals.OnTurn(2, ProofContract(), ForcedDelegation());
        rig.Signals.OnTurn(4, new AgentProofSubmission("Every claim holds.", [new AgentProofClaimResult("c1", "pass", [$"verification:{DirectHarness.TestsCheck.Value}"], "Established.")]));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(
            [AgentSessionPurpose.Primary, AgentSessionPurpose.Worker, AgentSessionPurpose.Prove],
            rig.Starts.Select(s => s.Purpose));
        Assert.Contains("No caller of GetMeal() is left behind.", rig.Prompt(3), StringComparison.Ordinal);
        Assert.DoesNotContain("request_prove", rig.Prompt(3), StringComparison.Ordinal);
        Assert.Single((await rig.LoadAsync()).ProofContracts);
    }

    // ---- what a Worker may ask of the workflow ---------------------------------------------------------------------------------------

    [Fact]
    public async Task A_Worker_is_offered_a_review_recommendation_but_no_Proof_Contract()
    {
        var rig = await DelegatedAndImplementedAsync();
        var packet = rig.Prompt(2);

        Assert.Contains("request_review: recommend an independent review", packet, StringComparison.Ordinal);
        Assert.Contains("you approve nothing", packet, StringComparison.Ordinal);
        Assert.Contains("Any Proof Contract is the Primary's to write.", packet, StringComparison.Ordinal);
        Assert.DoesNotContain("request_prove", packet, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Workers_review_recommendation_is_met_by_a_fresh_reviewer_the_controller_starts_after_verification()
    {
        var rig = await NewRigAsync(reviewerProfile: "independent-reviewer");
        rig.Signals.OnTurn(1, Delegate());
        rig.Signals.OnTurn(2, new AgentReviewRequestSignal("The old name may be part of a public contract."));
        rig.Signals.OnTurn(3, new AgentReviewSubmission("PASS", "The rename is complete.", [], null));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());
        var definition = rig.Definition() with { Reviewer = Fixture.Configured(Fixture.Profile("independent-reviewer", "repository_tools")) };

        var result = await rig.Runner().RunAsync(Fixture.TaskOne, definition);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(
            [AgentSessionPurpose.Primary, AgentSessionPurpose.Worker, AgentSessionPurpose.Review],
            rig.Starts.Select(s => s.Purpose));
        Assert.Contains(result.Notes, note => note.StartsWith("the Worker recommended an independent review", StringComparison.Ordinal));

        var task = await rig.LoadAsync();
        Assert.True(task.IsReviewRequired);
        Assert.Equal(new ProfileId("independent-reviewer"), Assert.Single(task.Reviews).ReviewerProfile);
        Assert.Empty(task.ProofContracts);
    }

    [Fact]
    public async Task A_Workers_review_recommendation_with_no_reviewer_selected_waits_for_one_and_the_Worker_judges_nothing()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, Delegate());
        rig.Signals.OnTurn(2, new AgentReviewRequestSignal("The old name may be part of a public contract."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ReviewerUnbound, result.Status);
        Assert.Equal(2, rig.H.Runtime.Starts.Count);
        Assert.Empty((await rig.LoadAsync()).Reviews);
    }

    [Fact]
    public async Task A_Proof_Contract_raised_by_a_Worker_is_not_recorded()
    {
        var rig = await NewRigAsync(proverProfile: "independent-prover");
        rig.Signals.OnTurn(1, Delegate());
        rig.Signals.OnTurn(2, ProofContract());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());
        var definition = rig.Definition() with { Prover = Fixture.Configured(Fixture.Profile("independent-prover", "repository_tools")) };

        var result = await rig.Runner().RunAsync(Fixture.TaskOne, definition);

        var task = await rig.LoadAsync();
        Assert.Empty(task.ProofContracts);
        Assert.False(task.IsProveRequired);
        Assert.DoesNotContain(rig.H.Runtime.Starts, s => s.Purpose == AgentSessionPurpose.Prove);
        Assert.Contains(result.Notes, note => note.Contains("execution is delegated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_formal_proof_need_the_Worker_found_returns_to_the_Primary_which_binds_the_contract_and_delegates_again()
    {
        var rig = await NewRigAsync(proverProfile: "independent-prover");
        rig.Signals.OnTurn(1, Delegate());
        rig.Signals.OnTurn(2, new AgentHandbackSignal("'No caller is left behind' needs formal proof."));
        rig.Signals.OnTurn(3, ProofContract(), Delegate("Finish the rename under the Proof Contract."));
        rig.Signals.OnTurn(5, new AgentProofSubmission("Every claim holds.", [new AgentProofClaimResult("c1", "pass", [$"verification:{DirectHarness.TestsCheck.Value}"], "Established.")]));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Renames());
        var definition = rig.Definition(maxTurns: 5) with { Prover = Fixture.Configured(Fixture.Profile("independent-prover", "repository_tools")) };

        var result = await rig.Runner().RunAsync(Fixture.TaskOne, definition);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Contains("'No caller is left behind' needs formal proof.", rig.Prompt(3), StringComparison.Ordinal);
        Assert.Contains("submit the Proof Contract with request_prove", rig.Prompt(3), StringComparison.Ordinal);
        Assert.Contains("No caller of GetMeal() is left behind.", rig.Prompt(4), StringComparison.Ordinal);
        Assert.Equal(
            [AgentSessionPurpose.Primary, AgentSessionPurpose.Worker, AgentSessionPurpose.Prove],
            rig.Starts.Select(s => s.Purpose));

        var task = await rig.LoadAsync();
        Assert.Single(task.ProofContracts);
        Assert.Equal(2, task.Delegations.Length);
    }

    // ---- Primary only ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_primary_only_task_is_implemented_by_the_Primary_which_is_not_offered_delegation()
    {
        var rig = await NewRigAsync(ExecutionStrategy.PrimaryOnly);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary)], rig.Starts);
        Assert.DoesNotContain("delegate_execution", rig.Prompt(1), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_primary_only_task_refuses_a_delegation_and_never_starts_a_Worker()
    {
        var rig = await NewRigAsync(ExecutionStrategy.PrimaryOnly);
        rig.Signals.OnTurn(1, Delegate());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("delegation_refused", result.Reason, StringComparison.Ordinal);
        Assert.Single(rig.H.Runtime.Starts);
        Assert.Empty((await rig.LoadAsync()).Delegations);
    }

    [Fact]
    public async Task A_primary_only_task_still_gets_an_independent_reviewer()
    {
        var rig = await NewRigAsync(ExecutionStrategy.PrimaryOnly, reviewRequired: true, reviewerProfile: "independent-reviewer");
        rig.Signals.OnTurn(2, new AgentReviewSubmission("PASS", "The rename is complete.", [], null));
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary), ("independent-reviewer", AgentSessionPurpose.Review)], rig.Starts);
    }

    [Fact]
    public async Task A_primary_only_task_still_gets_an_independent_prover()
    {
        var rig = await NewRigAsync(ExecutionStrategy.PrimaryOnly, proveRequired: true, proverProfile: "independent-prover");
        rig.Signals.OnTurn(1, new AgentProveRequestSignal(
            "The rename must keep every caller compiling.",
            [new AgentProofClaim("c1", "No caller of GetMeal() is left behind.", [new AgentProofEvidenceRequirement("verification", DirectHarness.TestsCheck.Value)], "The suite passes.")]));
        rig.Signals.OnTurn(3, new AgentProofSubmission("Every claim holds.", [new AgentProofClaimResult("c1", "pass", [$"verification:{DirectHarness.TestsCheck.Value}"], "Established.")]));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary), ("independent-prover", AgentSessionPurpose.Prove)], rig.Starts);
    }

    // ---- Delegate execution ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(WorkerProfileName)]
    [InlineData(PrimaryProfileName)]
    public async Task Delegated_execution_is_two_separate_conversations_with_the_Primary_first_even_under_one_profile(string worker)
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution, worker: worker);
        rig.Signals.OnTurn(1, ForcedDelegation());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal([(PrimaryProfileName, AgentSessionPurpose.Primary), (worker, AgentSessionPurpose.Worker)], rig.Starts);
        Assert.Contains("this task requires delegated execution", rig.Prompt(1), StringComparison.Ordinal);
        Assert.NotEqual(rig.PrimaryStore.Records[Fixture.TaskOne].Conversation, rig.WorkerStore.Records[Fixture.TaskOne].Conversation);

        var delegation = Assert.Single((await rig.LoadAsync()).Delegations);
        Assert.Equal((DelegationOrigin.UserForced, DelegationReasonCategory.UserForced), (delegation.Origin, delegation.Category));
    }

    [Fact]
    public async Task A_trivial_delegated_task_needs_only_the_delegation_and_invents_no_stages()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution);
        rig.Signals.OnTurn(1, ForcedDelegation("Say hi."));
        rig.H.Verifier.Override = _ => new CheckExecution(0, false, TimeSpan.FromMilliseconds(1), "hi", string.Empty);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Reworks());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(2, rig.H.Runtime.Sends.Count);

        var task = await rig.LoadAsync();
        Assert.Equal(GateType.Accept, Assert.Single(task.Gates).Type);
        Assert.Empty(task.Reviews);
        Assert.Empty(task.ProofContracts);
        Assert.Single(task.SemanticRevisions);
    }

    [Fact]
    public async Task A_Primary_that_must_delegate_and_never_does_is_reminded_and_then_blocked_with_nothing_implemented()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution);

        var result = await rig.RunAsync(maxTurns: 2);

        Assert.Equal(DirectRunStatus.ExecutionStrategyViolation, result.Status);
        Assert.Contains("without delegating", rig.Prompt(2), StringComparison.Ordinal);
        Assert.Single(rig.H.Runtime.Starts);

        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Equal(BlockKind.ExecutionStrategyViolated, TaskReadModelProjector.Project(task).Block!.Kind);
    }

    [Fact]
    public async Task A_Primary_that_must_delegate_and_changes_the_workspace_is_refused_even_when_it_also_delegates()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution);
        rig.Signals.OnTurn(1, ForcedDelegation());
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionStrategyViolation, result.Status);
        Assert.Single(rig.H.Runtime.Starts);

        var task = await rig.LoadAsync();
        Assert.Empty(task.Delegations);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
    }

    [Fact]
    public async Task Delegated_execution_is_refused_up_front_when_the_Primarys_delegation_could_not_be_received()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution);
        rig.Signals.Capability = (_, purpose) => purpose != AgentSessionPurpose.Primary;

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Rejected, result.Status);
        Assert.StartsWith("delegation_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.H.Runtime.Starts);
    }

    [Fact]
    public async Task A_Primary_cannot_delegate_before_the_required_WHAT_is_approved_and_the_Worker_receives_the_approved_one()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution, whatRequired: true);
        rig.Signals.OnTurn(1, ForcedDelegation());
        rig.Signals.OnTurn(2, What());

        var proposed = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingWhat, proposed.Status);
        Assert.Contains("propose_what", rig.Prompt(2), StringComparison.Ordinal);
        Assert.Empty((await rig.LoadAsync()).Delegations);

        var task = proposed.Task!;
        await rig.H.Service.ApproveWhatAsync(task, task.Task.PendingGate!.Id);
        rig.Signals.OnTurn(3, ForcedDelegation());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        var continued = await rig.Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, rig.Definition(), rig.Baselines.Saved[^1].Baseline);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, continued.Status);

        // the Primary's own conversation was resumed with the approval and the rule that it delegates; the Worker is told what was approved
        var resume = Assert.Single(rig.Conversations.Resumes);
        Assert.Equal(AgentSessionPurpose.Primary, resume.Request.Purpose);
        Assert.Contains("delegate_execution", rig.Prompt(3), StringComparison.Ordinal);
        Assert.Contains("Approved WHAT:", rig.Prompt(4), StringComparison.Ordinal);
        Assert.Contains(task.Task.PendingGate!.What!.Artifacts.Identity.Value, rig.Prompt(4), StringComparison.Ordinal);
        Assert.Contains(WhatFixtures.Delta, rig.Prompt(4), StringComparison.Ordinal);
        Assert.DoesNotContain("The method SHALL be GetFood().", rig.Prompt(4), StringComparison.Ordinal);
    }

    // ---- no project change ---------------------------------------------------------------------------------------------------------------

    private static AgentNoChangeSignal NoChange() => new(NoChangeCategory.AlreadySatisfied, "The rename is already in place.", "Searched src/ and tests/: no occurrence of GetMeal().");

    [Fact]
    public async Task A_Worker_that_finds_nothing_to_change_hands_the_work_back_and_only_the_Primary_concludes_it()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution);
        rig.H.Workspace.RenameToGetFood();
        rig.Signals.OnTurn(1, ForcedDelegation());
        rig.Signals.OnTurn(2, NoChange(), new AgentHandbackSignal("Nothing to change: no occurrence of GetMeal() is left."));
        rig.Signals.OnTurn(3, NoChange());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal([AgentSessionPurpose.Primary, AgentSessionPurpose.Worker, AgentSessionPurpose.Primary], rig.H.Runtime.Sends.Select(s => rig.H.Runtime.RequestOf(s.Session)?.Purpose ?? AgentSessionPurpose.Primary));
        Assert.Equal(new ProfileId(PrimaryProfileName), Assert.Single(task.NoChanges).PrimaryProfile);
        Assert.NotNull(task.CurrentNoChange);
        Assert.False(task.HasMaterialImplementation);
    }

    [Fact]
    public async Task A_Workers_own_conclusion_completes_nothing()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution);
        rig.H.Workspace.RenameToGetFood();
        rig.Signals.OnTurn(1, ForcedDelegation());
        rig.Signals.OnTurn(2, NoChange());
        rig.Signals.OnTurn(3, NoChange());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.UnchangedWithoutConclusion, result.Status);
        Assert.Contains(AgentHandbackSignal.ToolName, rig.Prompt(3), StringComparison.Ordinal);   // the Worker is reminded to hand it back, not to conclude it
        Assert.DoesNotContain(AgentNoChangeSignal.ToolName, rig.Prompt(3), StringComparison.Ordinal);
        var task = await rig.LoadAsync();
        Assert.Empty(task.NoChanges);
        Assert.Empty(task.Gates);
    }

    [Fact]
    public async Task Forced_delegation_is_not_collapsed_into_the_Primary_concluding_on_its_own()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution);
        rig.H.Workspace.RenameToGetFood();
        rig.Signals.OnTurn(1, NoChange());
        rig.Signals.OnTurn(2, NoChange());
        rig.Signals.OnTurn(3, NoChange());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionStrategyViolation, result.Status);
        Assert.Empty((await rig.LoadAsync()).NoChanges);
    }

    // ---- repair and return to the Primary ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_failed_verification_is_repaired_by_the_same_Worker_session_with_all_its_turns()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, Delegate());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.LeavesUnfinished(), DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync(maxTurns: 3);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(2, rig.H.Runtime.Starts.Count);
        Assert.Single(rig.H.Runtime.Sends.Skip(1).Select(s => s.Session).Distinct());
        Assert.Equal(4, rig.H.Runtime.Sends.Count);   // delegating did not use up one of the work's three turns
        Assert.Empty(rig.Conversations.Resumes);
    }

    [Fact]
    public async Task Review_findings_on_delegated_work_are_repaired_in_the_Workers_own_conversation()
    {
        var rig = await NewRigAsync(reviewRequired: true, reviewerProfile: "independent-reviewer");
        rig.Signals.OnTurn(1, Delegate());
        rig.Signals.OnTurn(3, new AgentReviewSubmission("CHANGES_REQUIRED", "One defect.", [new AgentReviewFinding("Alias missing", "Callers break.", "Builds fail.", "Keep a forwarder.", null)], null));
        rig.Signals.OnTurn(5, new AgentReviewSubmission("PASS", "Now fine.", [], null));
        rig.H.Runtime.Enqueue(
            DirectHarness.DoesNothing(),
            rig.H.Renames(),
            DirectHarness.DoesNothing(),
            new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// forwarder kept"));

        var result = await rig.RunAsync(maxTurns: 5);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(
            [AgentSessionPurpose.Primary, AgentSessionPurpose.Worker, AgentSessionPurpose.Review, AgentSessionPurpose.Review],
            rig.Starts.Select(s => s.Purpose));
        Assert.Equal(rig.H.Runtime.Sends[1].Session, rig.H.Runtime.Sends[3].Session);   // the Worker that did the work repairs it
        Assert.Contains("Alias missing", rig.Prompt(4), StringComparison.Ordinal);
        Assert.Single((await rig.LoadAsync()).Delegations);
    }

    [Fact]
    public async Task Evidence_that_invalidates_the_approach_stops_the_Worker_and_returns_to_the_Primarys_conversation()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, Delegate());
        rig.Signals.OnTurn(2, new AgentReclassificationSignal("GetMeal() is part of a public contract.", ReclassificationStage.How, "Renaming in place breaks callers."));
        rig.Signals.OnTurn(3, How());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingHow, result.Status);
        Assert.Equal(2, rig.H.Runtime.Starts.Count);   // neither agent was started again
        var resume = Assert.Single(rig.Conversations.Resumes);
        Assert.Equal((AgentSessionPurpose.Primary, rig.PrimaryStore.Records[Fixture.TaskOne].Conversation), (resume.Request.Purpose, resume.Conversation));
        Assert.Equal(rig.H.Runtime.Sends[1].Session, rig.H.Runtime.Stops[1]);   // the Worker stopped before the Primary went on

        var toPrimary = rig.Prompt(3);
        Assert.Contains("The Worker, executing your delegation, reported new evidence", toPrimary, StringComparison.Ordinal);
        Assert.Contains("GetMeal() is part of a public contract.", toPrimary, StringComparison.Ordinal);

        var task = await rig.LoadAsync();
        Assert.Equal(GateType.How, task.PendingGate!.Type);
        Assert.Null(task.ActiveDelegation);
        var model = TaskReadModelProjector.Project(task);
        Assert.Equal("primary", model.Executor);
        Assert.False(Assert.Single(model.Delegations).IsActive);
    }

    [Fact]
    public async Task An_ambiguous_requirement_reported_by_the_Worker_reopens_the_WHAT()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, Delegate());
        rig.Signals.OnTurn(2, new AgentReclassificationSignal("The task does not say whether the old name stays.", ReclassificationStage.What, "Both readings are plausible."));
        rig.Signals.OnTurn(3, What());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingWhat, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(GateType.What, task.PendingGate!.Type);
        Assert.Null(task.ActiveDelegation);
        Assert.Empty(task.ImplementationRevisions);
    }

    [Fact]
    public async Task The_answer_to_a_Workers_question_goes_to_the_Primary_which_may_delegate_again()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, Delegate());
        rig.Signals.OnTurn(2, new AgentClarificationSignal("Does the old name stay?", "The task does not say."));

        var asked = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingClarification, asked.Status);
        var task = asked.Task!;
        await rig.H.Service.AnswerClarificationAsync(task, task.Task.PendingGate!.Id, "No, remove it.");
        rig.Signals.OnTurn(3, Delegate("Remove the old name entirely."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, rig.Definition(), rig.Baselines.Saved[^1].Baseline);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(2, rig.H.Runtime.Starts.Count);
        Assert.Equal([AgentSessionPurpose.Primary, AgentSessionPurpose.Worker], rig.Conversations.Resumes.Select(r => r.Request.Purpose));
        Assert.Contains("The Worker, executing your delegation, asked the question below.", rig.Prompt(3), StringComparison.Ordinal);
        Assert.Contains("No, remove it.", rig.Prompt(4), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_handback_returns_the_work_to_the_Primary_which_may_finish_it_itself()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, Delegate());
        rig.Signals.OnTurn(2, new AgentHandbackSignal("The tooling needed is not available to me."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(2, rig.H.Runtime.Starts.Count);
        Assert.Equal(AgentSessionPurpose.Primary, Assert.Single(rig.Conversations.Resumes).Request.Purpose);
        Assert.Contains("handed the delegated work back", rig.Prompt(3), StringComparison.Ordinal);
        Assert.Contains("The tooling needed is not available to me.", rig.Prompt(3), StringComparison.Ordinal);

        var task = await rig.LoadAsync();
        Assert.Null(task.ActiveDelegation);
        Assert.Single(task.SemanticRevisions);   // a handback changes no meaning
        Assert.Equal("The tooling needed is not available to me.", Assert.Single(TaskReadModelProjector.Project(task).Delegations).HandbackReason);
    }

    [Fact]
    public async Task Work_handed_back_under_required_delegation_is_delegated_again_to_the_same_Worker_conversation()
    {
        var rig = await NewRigAsync(ExecutionStrategy.DelegateExecution);
        rig.Signals.OnTurn(1, ForcedDelegation());
        rig.Signals.OnTurn(2, new AgentHandbackSignal("The brief is too narrow."));
        rig.Signals.OnTurn(3, ForcedDelegation("Rename it in the tests as well."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(2, rig.H.Runtime.Starts.Count);
        Assert.Equal([AgentSessionPurpose.Primary, AgentSessionPurpose.Worker], rig.Conversations.Resumes.Select(r => r.Request.Purpose));
        Assert.Contains("The brief is too narrow.", rig.Prompt(4), StringComparison.Ordinal);
        Assert.Equal(2, (await rig.LoadAsync()).Delegations.Length);
    }

    [Fact]
    public async Task Requested_changes_go_to_the_Primary_whose_delegation_resumes_the_Workers_own_conversation()
    {
        var rig = await DelegatedAndImplementedAsync();
        var workerConversation = rig.WorkerStore.Records[Fixture.TaskOne].Conversation;
        var snapshot = await rig.H.Service.LoadAsync(Fixture.TaskOne);
        await rig.H.Service.RequestChangesAsync(snapshot, snapshot.Task.PendingGate!.Id, "Also rename the documentation references.");

        rig.Signals.OnTurn(3, Delegate("Rename the documentation references too."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), new TurnScript(() => rig.H.Workspace.Files["src/Docs.cs"] = "// GetFood"));

        var result = await rig.Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, rig.Definition());

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(2, rig.H.Runtime.Starts.Count);   // neither conversation was started again
        Assert.Equal([AgentSessionPurpose.Primary, AgentSessionPurpose.Worker], rig.Conversations.Resumes.Select(r => r.Request.Purpose));
        Assert.Equal(workerConversation, rig.Conversations.Resumes[1].Conversation);
        Assert.Contains("Also rename the documentation references.", rig.Prompt(3), StringComparison.Ordinal);
        Assert.Contains("Further work of the same task is delegated to you", rig.Prompt(4), StringComparison.Ordinal);
        Assert.Equal(2, (await rig.LoadAsync()).Delegations.Length);
    }

    // ---- restart during delegated execution ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_restarted_controller_recovers_delegated_execution_in_the_Workers_conversation_without_new_agents()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, Delegate());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), new TurnScript(WhileWorking: () => throw new AgentRuntimeException("the local model server is down")));

        await rig.RunAsync();

        var blocked = await rig.LoadAsync();
        Assert.Equal(HumanInputKind.OriginalTask, RecoverableContinuation.Find(blocked)!.Kind);
        Assert.NotNull(blocked.ActiveDelegation);   // the ownership of the work is durable

        rig.H.Runtime.Enqueue(rig.H.Renames());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        var result = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), rig.Baselines.Original[0].Baseline);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(2, rig.H.Runtime.Starts.Count);
        var resume = Assert.Single(rig.Conversations.Resumes);
        Assert.Equal((AgentSessionPurpose.Worker, rig.WorkerStore.Records[Fixture.TaskOne].Conversation), (resume.Request.Purpose, resume.Conversation));
        Assert.Contains("Continue the work delegated to you", rig.H.Runtime.Sends[^1].Prompt, StringComparison.Ordinal);
        Assert.Single((await rig.LoadAsync()).Delegations);
    }

    // ---- independent roles are judged by their own launch capability ------------------------------------------------------------------

    [Fact]
    public async Task A_reviewer_with_a_profile_of_its_own_is_judged_by_what_its_review_launch_can_report()
    {
        var rig = await NewRigAsync(worker: null, reviewRequired: true, reviewerProfile: "independent-reviewer");
        rig.Signals.Capability = (profile, purpose) => profile.Value == "independent-reviewer" ? purpose == AgentSessionPurpose.Review : purpose == AgentSessionPurpose.Primary;
        rig.Signals.OnTurn(2, new AgentReviewSubmission("PASS", "The rename is complete.", [], null));
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var definition = rig.Definition() with { Reviewer = Fixture.Configured(Fixture.Profile("independent-reviewer", "repository_tools")) };
        var result = await rig.Runner().RunAsync(Fixture.TaskOne, definition);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(AgentSessionPurpose.Review, rig.H.Runtime.Starts[^1].Purpose);
    }

    // ---- recovering a first attempt ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_first_attempt_the_runtime_could_not_carry_out_is_blocked_as_recoverable_and_resumes_the_same_conversation()
    {
        var rig = await NewRigAsync(worker: null);
        rig.H.Runtime.FailWait = new AgentRuntimeException("connect ECONNREFUSED");

        var failed = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, failed.Status);
        var blocked = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, blocked.WorkflowState);
        var pending = RecoverableContinuation.Find(blocked)!;
        Assert.Equal(HumanInputKind.OriginalTask, pending.Kind);
        var model = TaskReadModelProjector.Project(blocked);
        Assert.Equal(BlockKind.RecoverableContinuation, model.Block!.Kind);
        Assert.Contains(RecoveryAction.Continue, model.Recovery!.Actions);

        rig.H.Runtime.FailWait = null;
        rig.H.Runtime.Enqueue(rig.H.Renames());
        var (_, baseline) = Assert.Single(rig.Baselines.Original);
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        var result = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), baseline);

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Equal(AgentContinuation.Resumed, result.Continuation);
        Assert.Single(rig.H.Runtime.Starts);   // no second agent
        Assert.Single(rig.Conversations.Resumes);
        var prompt = rig.H.Runtime.Sends[^1].Prompt;
        Assert.Contains("interrupted by a runtime failure", prompt, StringComparison.Ordinal);
        Assert.Contains("Rename the public method", prompt, StringComparison.Ordinal);
        Assert.Empty((await rig.LoadAsync()).GateDecisions);   // retrying records no decision
    }

    [Fact]
    public async Task A_retry_of_a_first_attempt_that_fails_again_stays_recoverable()
    {
        var rig = await NewRigAsync(worker: null);
        rig.H.Runtime.FailWait = new AgentRuntimeException("still unreachable");
        await rig.RunAsync();
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        var again = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), rig.Baselines.Original[0].Baseline);

        Assert.Equal(DirectRunStatus.ExecutionFailure, again.Status);
        Assert.Equal(HumanInputKind.OriginalTask, RecoverableContinuation.Find(await rig.LoadAsync())!.Kind);
    }

    [Fact]
    public async Task Without_a_kept_starting_state_a_failed_first_attempt_promises_no_recovery()
    {
        var rig = await NewRigAsync(worker: null);
        rig.Baselines.Fail = new IOException("disk full");
        rig.H.Runtime.FailWait = new AgentRuntimeException("connect ECONNREFUSED");

        await rig.RunAsync();

        var task = await rig.LoadAsync();
        Assert.True(RuntimeFailureBlock.IsBlockedBy(task));
        Assert.Null(RecoverableContinuation.Find(task));
    }
}
