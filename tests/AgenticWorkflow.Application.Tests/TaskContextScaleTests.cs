using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using Xunit.Abstractions;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// A task whose decisions far outgrow one response of the task context reader goes on like any other: every role is started or resumed, no message replays the
/// history or grows with it, whoever acts can read every entry of it, and how long it is never stops anything.
/// </summary>
public sealed class TaskContextScaleTests(ITestOutputHelper output)
{
    private const string LaterRequest = "Keep the alias.";

    private static string Decision(int number) => $"Decision {number:D3}: {new string('d', 1_900)} end of decision {number:D3}.";

    /// <summary>The turns of the scenario, by the conversation each one is sent to.</summary>
    private static readonly (int Turn, string Role)[] Turns =
    [
        (2, "resumed Primary"),
        (3, "delegating Primary"),
        (4, "new Worker"),
        (5, "Reviewer"),
        (6, "Prover"),
        (7, "fresh Primary"),
        (8, "recovered Primary"),
        (9, "delegating Primary, again"),
        (10, "resumed Worker"),
        (11, "Reviewer, again"),
        (12, "Prover, again"),
    ];

    [Fact]
    public async Task Every_role_goes_on_over_a_long_history_with_messages_that_do_not_follow_its_size()
    {
        var (_, small, _) = await ScenarioAsync(decisions: 1);
        var (rig, large, decisions) = await ScenarioAsync(decisions: 40);

        var history = TaskContextText.History(TaskContextProjector.Project(await rig.LoadAsync()));
        Assert.True(history.Length > 50_000, $"the history is {history.Length} characters");

        foreach (var (turn, role) in Turns)
        {
            var prompt = rig.Prompt(turn);
            output.WriteLine($"SIZE {role}: history of 1 decision={small[turn]} history of 40 decisions={large[turn]} (history {history.Length} characters)");

            // Only the numbers of the revisions it names differ.
            Assert.InRange(large[turn] - small[turn], -100, 100);
            Assert.Contains(AgentTaskContextReader.ToolName, prompt, StringComparison.Ordinal);
            Assert.All(decisions.Take(decisions.Count - 1), decision => Assert.DoesNotContain(decision, prompt, StringComparison.Ordinal));

            // The conversation the turn went to could read every decision, whole, once and in order.
            var read = rig.HistoryReadableAt(turn);
            var at = -1;

            foreach (var decision in decisions)
            {
                var found = read.IndexOf(decision, StringComparison.Ordinal);
                Assert.True(found > at, $"turn {turn} ({role}) cannot read, in order: {decision[..13]}");
                Assert.Equal(found, read.LastIndexOf(decision, StringComparison.Ordinal));
                at = found;
            }
        }

        // What was decided last is given directly to the conversation that answers it.
        Assert.Contains(decisions[^1], rig.Prompt(2), StringComparison.Ordinal);
        Assert.Contains(LaterRequest, rig.Prompt(7), StringComparison.Ordinal);
        Assert.Contains(LaterRequest, rig.Prompt(10), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_context_is_given_to_a_session_before_every_turn_it_is_sent_as_the_task_then_stands()
    {
        var (rig, _, _) = await ScenarioAsync(decisions: 1);

        Assert.Equal(rig.Turns, rig.H.TaskContext.Published.Count);

        for (var turn = 1; turn <= rig.Turns; turn++)
        {
            var readable = rig.ReadableAt(turn);

            Assert.Contains($"Semantic revision {readable.SemanticRevision.Ordinal} (", rig.Prompt(turn), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_Primary_that_cannot_read_the_task_context_is_not_started_even_for_a_new_task_and_is_once_it_can()
    {
        var rig = await ContextRig.CreateAsync();
        rig.H.TaskContext.Supports = (_, _) => false;

        var result = await rig.RunAsync();

        await AssertBlockedForNoReaderAsync(rig, result);
        Assert.Empty(rig.H.Runtime.Starts);
        Assert.Equal(0, rig.Turns);
        Assert.Empty(rig.H.TaskContext.Published);

        rig.H.TaskContext.Supports = (_, _) => true;
        rig.H.Runtime.Enqueue(rig.H.Renames());
        var retried = await rig.RetryAsync();

        Assert.True(retried.Status == DirectRunStatus.AwaitingAcceptance, retried.Reason);
    }

    [Theory]
    [InlineData(AgentSessionPurpose.Worker)]
    [InlineData(AgentSessionPurpose.Review)]
    [InlineData(AgentSessionPurpose.Prove)]
    public async Task A_role_that_cannot_read_the_task_context_of_a_new_task_is_not_started_and_is_once_it_can(AgentSessionPurpose role)
    {
        var delegates = role == AgentSessionPurpose.Worker;
        var prove = role == AgentSessionPurpose.Prove;
        var rig = await ContextRig.CreateAsync(
            review: role == AgentSessionPurpose.Review, prove: prove,
            strategy: delegates ? ExecutionStrategy.DelegateExecution : ExecutionStrategy.Adaptive);
        rig.H.TaskContext.Supports = (_, purpose) => purpose != role;
        var claim = new AgentProofClaim("c1", "No caller of GetMeal() is left behind.", [new AgentProofEvidenceRequirement("verification", DirectHarness.TestsCheck.Value)], "The suite passes.");

        if (delegates)
            rig.Signals.OnTurn(1, new AgentDelegationSignal("Rename it."));

        if (prove)
        {
            rig.Signals.OnTurn(1, new AgentProveRequestSignal("Callers must keep compiling.", [claim]));
            rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        }

        rig.H.Runtime.Enqueue(delegates ? DirectHarness.DoesNothing() : rig.H.Renames());

        var result = await rig.RunAsync();

        await AssertBlockedForNoReaderAsync(rig, result);
        Assert.DoesNotContain(rig.H.Runtime.Starts, s => s.Purpose == role);
        var task = await rig.LoadAsync();
        Assert.Empty(task.Delegations);
        Assert.Empty(task.Reviews);
        Assert.Empty(task.Proofs);

        rig.H.TaskContext.Supports = (_, _) => true;
        var next = rig.Turns + 1;

        if (delegates)
        {
            rig.Signals.OnTurn(next, new AgentDelegationSignal("Rename it."));
            rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());
        }
        else if (prove)
        {
            rig.Signals.OnTurn(next, new AgentProofSubmission("Every claim holds.", [new AgentProofClaimResult("c1", "pass", ["verification:tests"], "Established.")]));
            rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        }
        else
        {
            rig.Signals.OnTurn(next, new AgentReviewSubmission("PASS", "Complete and correct.", [], null));
            rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        }

        var retried = await rig.RetryAsync();

        Assert.True(retried.Status == DirectRunStatus.AwaitingAcceptance, retried.Reason);
        Assert.Contains(rig.H.Runtime.Starts, s => s.Purpose == role);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_changed_task_is_not_given_to_a_Primary_that_cannot_read_it_and_goes_on_once_it_can(bool resumable)
    {
        var rig = await ContextRig.CreateAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames());
        await rig.RunAsync();
        await rig.RequestChangesAsync(LaterRequest);
        rig.H.TaskContext.Supports = (_, _) => false;

        if (!resumable)
            rig.PrimaryStore.Records.Clear();

        var before = (rig.Turns, rig.H.Runtime.Starts.Count, rig.Conversations.Resumes.Count);

        var result = await rig.ContinueAsync();

        await AssertBlockedForNoReaderAsync(rig, result);
        Assert.Equal(before, (rig.Turns, rig.H.Runtime.Starts.Count, rig.Conversations.Resumes.Count));

        rig.H.TaskContext.Supports = (_, _) => true;
        rig.H.Runtime.Enqueue(rig.H.Reworks());
        var retried = await rig.RetryAsync();

        Assert.True(retried.Status == DirectRunStatus.AwaitingAcceptance, retried.Reason);
    }

    [Theory]
    [InlineData(AgentSessionPurpose.Worker)]
    [InlineData(AgentSessionPurpose.Review)]
    [InlineData(AgentSessionPurpose.Prove)]
    public async Task A_role_that_cannot_read_a_changed_task_is_not_started(AgentSessionPurpose role)
    {
        var delegates = role == AgentSessionPurpose.Worker;
        var rig = await ContextRig.CreateAsync(
            review: role == AgentSessionPurpose.Review, prove: role == AgentSessionPurpose.Prove,
            strategy: delegates ? ExecutionStrategy.DelegateExecution : ExecutionStrategy.Adaptive);
        rig.Signals.OnTurn(1, new AgentClarificationSignal("Does the old name stay?", "The task does not say."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await rig.RunAsync();
        await rig.AnswerAsync("No.");
        rig.H.TaskContext.Supports = (_, purpose) => purpose != role;

        if (delegates)
            rig.Signals.OnTurn(2, new AgentDelegationSignal("Rename it."));

        if (role == AgentSessionPurpose.Prove)
        {
            rig.Signals.OnTurn(2, new AgentProveRequestSignal("Callers must keep compiling.", [new AgentProofClaim("c1", "No caller of GetMeal() is left behind.", [new AgentProofEvidenceRequirement("verification", DirectHarness.TestsCheck.Value)], "The suite passes.")]));
            rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        }

        rig.H.Runtime.Enqueue(delegates ? DirectHarness.DoesNothing() : rig.H.Renames());

        var result = await rig.ContinueAsync();

        await AssertBlockedForNoReaderAsync(rig, result);
        Assert.DoesNotContain(rig.H.Runtime.Starts, s => s.Purpose == role);
        var task = await rig.LoadAsync();
        Assert.Empty(task.Delegations);
        Assert.Empty(task.Reviews);
        Assert.Empty(task.Proofs);
    }

    [Fact]
    public async Task A_context_that_cannot_be_given_stops_before_the_turn_is_sent_and_can_be_retried()
    {
        var rig = await ContextRig.CreateAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames());
        await rig.RunAsync();
        await rig.RequestChangesAsync(LaterRequest);
        rig.H.TaskContext.FailPublish = new AgentRuntimeException("the channel is gone");
        var sent = rig.Turns;

        var result = await rig.ContinueAsync();

        Assert.NotEqual(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Contains("the channel is gone", result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.Turns);
        Assert.Equal(WorkflowState.Blocked, (await rig.LoadAsync()).WorkflowState);

        rig.H.TaskContext.FailPublish = null;
        rig.H.Runtime.Enqueue(rig.H.Reworks());
        var retried = await rig.RetryAsync();

        Assert.True(retried.Status == DirectRunStatus.AwaitingAcceptance, retried.Reason);
    }

    private static async Task AssertBlockedForNoReaderAsync(ContextRig rig, DirectRunResult result)
    {
        Assert.True(result.Status == DirectRunStatus.Rejected, result.Reason);
        Assert.Contains("task_context_unavailable", result.Reason, StringComparison.Ordinal);
        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.StartsWith(RecoverableContinuation.BlockedReasonPrefix, task.StateReason, StringComparison.Ordinal);
    }

    /// <summary>
    /// A delegated task with REVIEW and PROVE over <paramref name="decisions"/> recorded answers: the Primary is resumed and delegates, the Worker implements, both
    /// judges pass, the person asks for changes, a new Primary conversation is interrupted and recovered, it delegates again to the same Worker and both judges
    /// pass again. Returns the length of every message by turn, and the decisions.
    /// </summary>
    private static async Task<(ContextRig Rig, Dictionary<int, int> Sizes, List<string> Decisions)> ScenarioAsync(int decisions)
    {
        var rig = await ContextRig.CreateAsync(review: true, prove: true, strategy: ExecutionStrategy.DelegateExecution);
        var answers = Enumerable.Range(1, decisions).Select(Decision).ToList();

        rig.Signals.OnTurn(1, new AgentClarificationSignal("Which rules apply?", "The task does not say."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        Assert.Equal(DirectRunStatus.AwaitingClarification, (await rig.RunAsync()).Status);

        var snapshot = await rig.H.Service.LoadAsync(Fixture.TaskOne);

        for (var i = 0; i < answers.Count; i++)
        {
            if (i > 0)
                snapshot = (await rig.H.Service.OpenClarifyGateAsync(snapshot, rig.H.Service.NewGateId(), new ClarificationRequest("Which rules apply?", "The task does not say.", 1))).Snapshot;

            snapshot = (await rig.H.Service.AnswerClarificationAsync(snapshot, snapshot.Task.PendingGate!.Id, answers[i])).Snapshot;
        }

        await FinishAsync(rig, first: 2, rig.H.Renames(), rig.ContinueAsync);

        await rig.RequestChangesAsync(LaterRequest);
        rig.PrimaryStore.Records.Clear();
        rig.H.Runtime.FailSend = new AgentRuntimeException("the connection was lost");
        await rig.ContinueAsync();
        rig.H.Runtime.FailSend = null;

        await FinishAsync(rig, first: 8, rig.H.Reworks(), rig.RetryAsync);

        return (rig, Enumerable.Range(1, rig.Turns).ToDictionary(turn => turn, turn => rig.Prompt(turn).Length), answers);
    }

    /// <summary>The five turns from <paramref name="first"/>: the Proof Contract, the delegation, the Worker's work, the review and the proof.</summary>
    private static async Task FinishAsync(ContextRig rig, int first, TurnScript work, Func<Task<DirectRunResult>> proceed)
    {
        rig.Signals.OnTurn(first, new AgentProveRequestSignal("Callers must keep compiling.", [new AgentProofClaim("c1", "No caller of GetMeal() is left behind.", [new AgentProofEvidenceRequirement("verification", DirectHarness.TestsCheck.Value)], "The suite passes.")]));
        rig.Signals.OnTurn(first + 1, new AgentDelegationSignal("Rename it everywhere."));
        rig.Signals.OnTurn(first + 3, new AgentReviewSubmission("PASS", "Complete and correct.", [], null));
        rig.Signals.OnTurn(first + 4, new AgentProofSubmission("Every claim holds.", [new AgentProofClaimResult("c1", "pass", ["verification:tests"], "Established.")]));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), work, DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var result = await proceed();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(first + 4, rig.Turns);
    }
}
