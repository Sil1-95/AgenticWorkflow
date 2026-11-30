using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Application.Tests;

/// <summary>A task with every role selected, driven through the real runner, so that what each conversation is sent can be compared.</summary>
internal sealed class ContextRig
{
    public const string PrimaryProfile = DirectHarness.ProfileName;

    public const string WorkerProfile = "local-worker";

    public const string ReviewerProfile = "claude-reviewer";

    public const string ProverProfile = "claude-prover";

    public const string WhatHeading = "The approved WHAT in force:";

    public const string HowHeading = "The approved HOW in force:";

    public required DirectHarness H { get; init; }

    public required TurnSignals Signals { get; init; }

    public required FakeConversationRuntime Conversations { get; init; }

    public InMemoryConversationStore PrimaryStore { get; } = new();

    public InMemoryConversationStore WorkerStore { get; } = new();

    public FakeBaselineSink Baselines { get; } = new();

    public static async Task<ContextRig> CreateAsync(
        bool what = false,
        bool how = false,
        bool review = false,
        bool prove = false,
        AcceptanceRequirement acceptance = AcceptanceRequirement.HumanRequired,
        ExecutionStrategy strategy = ExecutionStrategy.Adaptive)
    {
        var h = await DirectHarness.CreateAsync(
            acceptance: acceptance, whatRequired: what, howRequired: how, reviewRequired: review, reviewerProfile: review ? ReviewerProfile : null,
            proveRequired: prove, proverProfile: prove ? ProverProfile : null, strategy: strategy);
        h.Snapshot = (await h.Service.BindRoleAsync(
            h.Snapshot, DirectPathRoles.Worker, Fixture.Profile(WorkerProfile, "code_edit", "repository_tools", "fresh_context"), Fixture.Launch)).Snapshot;

        WhatFixtures.Seed(h.Workspace);
        HowFixtures.Write(h.Workspace);

        var rig = new ContextRig { H = h, Signals = new TurnSignals(h.Runtime), Conversations = new FakeConversationRuntime(h.Runtime) };
        rig.Baselines.Observe(h);
        return rig;
    }

    /// <summary>How many turns have been sent, to any conversation.</summary>
    public int Turns => H.Runtime.Sends.Count;

    public string LastPrompt => H.Runtime.Sends[^1].Prompt;

    public DirectTaskDefinition Definition(int maxTurns = 8)
        => H.Definition(maxTurns) with
        {
            Reviewer = Fixture.Configured(Fixture.Profile(ReviewerProfile, "repository_tools")),
            Prover = Fixture.Configured(Fixture.Profile(ProverProfile, "repository_tools")),
            WorkerProfile = new ProfileId(WorkerProfile),
        };

    /// <summary>The prompt of the <paramref name="turn"/>th turn sent, counting from one.</summary>
    public string Prompt(int turn) => H.Runtime.Sends[turn - 1].Prompt;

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
            guard: H.Runtime, taskContext: H.TaskContext);

    public Task<DirectRunResult> RunAsync() => Runner().RunAsync(Fixture.TaskOne, Definition());

    /// <summary>The latest state the runner kept a continuation to be judged against: the one of a gate it raised, or else the one the task began with.</summary>
    private ImplementationState Baseline => Baselines.Saved.Count > 0 ? Baselines.Saved[^1].Baseline : Baselines.Original[0].Baseline;

    public Task<DirectRunResult> ContinueAsync() => Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, Definition(), Baseline);

    /// <summary>What <c>aw continue</c> does: back to RUNNING, then the same work again.</summary>
    public async Task<DirectRunResult> RetryAsync()
    {
        await new ContinuationRecoveryService(H.Service).ResumeAsync(Fixture.TaskOne);

        return await Runner().RecoverHumanInputAsync(Fixture.TaskOne, Definition(), Baseline);
    }

    public Task<WorkflowTask> LoadAsync() => H.ReloadAsync();

    /// <summary>What the conversation that was sent the <paramref name="turn"/>th turn, counting from one, could read of the task while it worked on it.</summary>
    public TaskContextView ReadableAt(int turn)
        => H.TaskContext.Published.Last(p => p.TurnsSent == turn - 1 && p.Session == H.Runtime.Sends[turn - 1].Session).Context;

    /// <summary>The whole semantic history as that conversation could read it, page by page.</summary>
    public string HistoryReadableAt(int turn)
        => string.Join(Environment.NewLine, FakeTaskContext.ReadAll(ReadableAt(turn), TaskContextPages.HistorySection).Select(p => p.Text));

    public async Task<GateId> PendingAsync() => (await LoadAsync()).PendingGate!.Id;

    public async Task RequestChangesAsync(string feedback)
        => await new AcceptGateService(H.Service, H.Workspace).RequestChangesAsync(Fixture.TaskOne, await PendingAsync(), feedback);

    public async Task AnswerAsync(string answer)
        => await H.Questions.AnswerAsync(Fixture.TaskOne, await PendingAsync(), answer, DirectHarness.WorkspacePath);

    /// <summary>Proposes and approves whichever of the WHAT and the HOW the task requires, WHAT first. Returns the task's first stretch results through the gates.</summary>
    public async Task ApproveStagesAsync()
    {
        var task = await LoadAsync();
        var started = false;

        if (task.WhatRequired)
        {
            Signals.OnTurn(Turns + 1, WhatFixtures.Signal());
            await ProposeAsync(started, DirectRunStatus.AwaitingWhat);
            await H.Whats.ApproveAsync(Fixture.TaskOne, await PendingAsync(), DirectHarness.WorkspacePath);
            started = true;
        }

        if (task.HowRequired)
        {
            Signals.OnTurn(Turns + 1, HowFixtures.Signal());
            await ProposeAsync(started, DirectRunStatus.AwaitingHow);
            await H.Hows.ApproveAsync(Fixture.TaskOne, await PendingAsync(), DirectHarness.WorkspacePath);
        }
    }

    /// <summary>The block of <paramref name="prompt"/> that begins with <paramref name="heading"/>, up to the next blank line; null when there is none.</summary>
    public static string? Block(string prompt, string heading)
    {
        var start = prompt.IndexOf(heading, StringComparison.Ordinal);

        if (start < 0)
            return null;

        var end = prompt.IndexOf(Environment.NewLine + Environment.NewLine, start, StringComparison.Ordinal);

        return end < 0 ? prompt[start..] : prompt[start..end];
    }

    private async Task ProposeAsync(bool started, DirectRunStatus expected)
    {
        H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var result = started ? await ContinueAsync() : await RunAsync();

        Assert.True(result.Status == expected, result.Reason);
    }
}
