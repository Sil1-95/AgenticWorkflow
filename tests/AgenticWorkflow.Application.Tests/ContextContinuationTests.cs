using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// What a conversation is sent as a task goes on: what is new reaches it directly; where the task stands and what is in force accompany every message; what was
/// decided earlier is not repeated but can be read whole, in order and in the recorded words, by whoever is acting; and nothing is called invalidated, approved
/// or provisional that the record does not say is.
/// </summary>
public sealed class ContextContinuationTests
{
    private const string Question = "Which dessert should the menu offer?";
    private const string Answer = "Tiramisu.";
    private const string First = "Keep the alias for one release.";
    private const string Second = "Mention the rename in the changelog.";
    private const string Evidence = "The checker rejects any call that is not routed through the audit log.";

    private static AgentReviewSubmission ReviewPass() => new("PASS", "Complete and correct.", [], null);

    private static AgentProveRequestSignal Contract()
        => new("Callers must keep compiling.", [new AgentProofClaim("c1", "No caller of GetMeal() is left behind.", [new AgentProofEvidenceRequirement("verification", DirectHarness.TestsCheck.Value)], "The suite passes.")]);

    private static AgentProofSubmission ProofPass() => new("Every claim holds.", [new AgentProofClaimResult("c1", "pass", ["verification:tests"], "Established.")]);

    private static void AssertInOrder(string prompt, params string[] parts)
    {
        var at = -1;

        foreach (var part in parts)
        {
            var next = prompt.IndexOf(part, at + 1, StringComparison.Ordinal);
            Assert.True(next > at, $"'{part}' is missing or out of order in:{Environment.NewLine}{prompt}");
            at = next;
        }
    }

    /// <summary>A question is answered, the result is reviewed, and changes are requested once: the ACCEPT gate is open again after a resumed rework.</summary>
    private static async Task<(ContextRig Rig, string Resumed)> ReworkedOnceAsync()
    {
        var rig = await ContextRig.CreateAsync(review: true);
        rig.Signals.OnTurn(1, new AgentClarificationSignal(Question, "The name is not in the repository."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        Assert.Equal(DirectRunStatus.AwaitingClarification, (await rig.RunAsync()).Status);
        await rig.AnswerAsync(Answer);

        rig.Signals.OnTurn(3, ReviewPass());
        rig.H.Runtime.Enqueue(rig.H.Renames(), DirectHarness.DoesNothing());
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.ContinueAsync()).Status);
        await rig.RequestChangesAsync(First);

        rig.Signals.OnTurn(5, ReviewPass());
        rig.H.Runtime.Enqueue(rig.H.Reworks(), DirectHarness.DoesNothing());
        var result = await rig.ContinueAsync();
        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);

        return (rig, rig.Prompt(4));
    }

    // ---- what people added ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_resumed_conversation_is_told_what_is_new_with_where_the_task_stands_and_nothing_earlier()
    {
        var (_, resumed) = await ReworkedOnceAsync();

        Assert.Contains(First, resumed, StringComparison.Ordinal);
        Assert.Contains("Semantic revision 3 (human_request_changes).", resumed, StringComparison.Ordinal);
        Assert.Contains("Your assignment now: implement", resumed, StringComparison.Ordinal);
        Assert.Contains(AgentTaskContextReader.ToolName, resumed, StringComparison.Ordinal);
        Assert.DoesNotContain("Task:", resumed, StringComparison.Ordinal);
        Assert.DoesNotContain(Answer, resumed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fresh_Primary_and_the_Reviewer_read_every_question_answer_and_request_in_order_instead_of_being_told_them()
    {
        var (rig, _) = await ReworkedOnceAsync();
        await rig.RequestChangesAsync(Second);
        rig.PrimaryStore.Records.Clear();
        rig.Signals.OnTurn(7, ReviewPass());
        rig.H.Runtime.Enqueue(rig.H.Reworks(), DirectHarness.DoesNothing());

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(AgentContinuationKind.FreshSession, result.Continuation!.Kind);

        foreach (var turn in new[] { 6, 7 })
        {
            var prompt = rig.Prompt(turn);

            Assert.Contains($"Task: {DirectHarness.Intent}", prompt, StringComparison.Ordinal);
            Assert.Contains(AgentTaskContextReader.ToolName, prompt, StringComparison.Ordinal);
            Assert.Contains("those changes are not repeated here", prompt, StringComparison.Ordinal);
            Assert.DoesNotContain(Answer, prompt, StringComparison.Ordinal);
            Assert.DoesNotContain(First, prompt, StringComparison.Ordinal);
            Assert.DoesNotContain("Done.", prompt, StringComparison.Ordinal);
            AssertInOrder(rig.HistoryReadableAt(turn), Question, Answer, First, Second);
        }

        // What the new Primary is there to act on was recorded after anything it could know, so it is given that one directly. The judge is given none.
        Assert.Contains("You are a new session", rig.Prompt(6), StringComparison.Ordinal);
        Assert.Contains(Second, rig.Prompt(6), StringComparison.Ordinal);
        Assert.DoesNotContain(Second, rig.Prompt(7), StringComparison.Ordinal);
        Assert.DoesNotContain("Your assignment now: implement", rig.Prompt(7), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Prover_reads_what_people_added()
    {
        var rig = await ContextRig.CreateAsync(prove: true);
        rig.Signals.OnTurn(1, Contract());
        rig.Signals.OnTurn(3, ProofPass());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.RunAsync()).Status);
        await rig.RequestChangesAsync(First);

        rig.Signals.OnTurn(4, Contract());
        rig.Signals.OnTurn(6, ProofPass());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Reworks(), DirectHarness.DoesNothing());
        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Contains("record the Proof Contract", rig.Prompt(4), StringComparison.Ordinal);
        Assert.Contains("Your assignment now: implement", rig.Prompt(5), StringComparison.Ordinal);   // the same conversation, moved on
        Assert.StartsWith("You are the independent PROVER", rig.Prompt(6), StringComparison.Ordinal);
        Assert.Contains(AgentTaskContextReader.ToolName, rig.Prompt(6), StringComparison.Ordinal);
        Assert.DoesNotContain(First, rig.Prompt(6), StringComparison.Ordinal);
        Assert.Contains(First, rig.HistoryReadableAt(6), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Worker_is_briefed_whole_whether_or_not_its_conversation_is_resumed_and_reads_what_changed(bool resumed)
    {
        var rig = await ContextRig.CreateAsync(strategy: ExecutionStrategy.DelegateExecution);
        rig.Signals.OnTurn(1, new AgentDelegationSignal("Rename it."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames());
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.RunAsync()).Status);
        await rig.RequestChangesAsync(First);

        if (!resumed)
            rig.WorkerStore.Records.Clear();

        rig.Signals.OnTurn(3, new AgentDelegationSignal("Keep the alias."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Reworks());
        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        var worker = rig.Prompt(4);
        Assert.Contains("Keep the alias.", worker, StringComparison.Ordinal);
        Assert.Contains("carry out the work the Primary's brief delegates to you", worker, StringComparison.Ordinal);
        Assert.Contains($"Task: {DirectHarness.Intent}", worker, StringComparison.Ordinal);
        Assert.Contains(AgentTaskContextReader.ToolName, worker, StringComparison.Ordinal);
        Assert.Contains(First, rig.HistoryReadableAt(4), StringComparison.Ordinal);

        // Only a conversation that was delegated to before is given the change recorded last, and told where its own knowledge ends as a place to read on from.
        Assert.Equal(resumed, worker.Contains(First, StringComparison.Ordinal));
        Assert.Equal(resumed, worker.Contains("Your previous delegation was made at semantic revision 1", StringComparison.Ordinal));
        Assert.Equal(resumed, worker.Contains("cursor \"history:1\"", StringComparison.Ordinal));
    }

    // ---- recovery and repair ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_new_conversation_whose_first_message_was_never_delivered_is_briefed_again_when_it_is_resumed()
    {
        var (rig, _) = await ReworkedOnceAsync();
        await rig.RequestChangesAsync(Second);
        rig.PrimaryStore.Records.Clear();
        rig.H.Runtime.FailSend = new AgentRuntimeException("the connection was lost");
        await rig.ContinueAsync();
        rig.H.Runtime.FailSend = null;
        rig.Signals.OnTurn(8, ReviewPass());
        rig.H.Runtime.Enqueue(rig.H.Reworks(), DirectHarness.DoesNothing());

        var result = await rig.RetryAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(AgentContinuationKind.ResumedNative, result.Continuation!.Kind);
        var prompt = rig.Prompt(7);
        Assert.Contains($"Task: {DirectHarness.Intent}", prompt, StringComparison.Ordinal);
        Assert.Contains(AgentTaskContextReader.ToolName, prompt, StringComparison.Ordinal);
        Assert.Contains(Second, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(First, prompt, StringComparison.Ordinal);
        Assert.Contains("Your assignment now: implement", prompt, StringComparison.Ordinal);
        AssertInOrder(rig.HistoryReadableAt(7), Question, Answer, First, Second);
    }

    [Fact]
    public async Task A_recovery_after_a_reopened_stage_carries_the_task_and_what_is_still_approved_and_can_read_the_earlier_feedback()
    {
        var rig = await ContextRig.CreateAsync(what: true, how: true);
        await rig.ApproveStagesAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames());
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.ContinueAsync()).Status);
        await rig.RequestChangesAsync(First);

        // The design drifts before the requested changes are worked on, and the message that says so never arrives.
        HowFixtures.Write(rig.H.Workspace, "Rewrite the greeting service.");
        rig.H.Runtime.FailSend = new AgentRuntimeException("the connection was lost");
        await rig.ContinueAsync();
        rig.H.Runtime.FailSend = null;
        var task = await rig.LoadAsync();
        Assert.Equal(ReclassificationOrigin.Controller, task.Reclassifications.Single().Origin);
        rig.Signals.OnTurn(rig.Turns + 1, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var result = await rig.RetryAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        Assert.Equal(AgentContinuationKind.ResumedNative, result.Continuation!.Kind);
        var prompt = rig.LastPrompt;
        Assert.Contains($"Task: {DirectHarness.Intent}", prompt, StringComparison.Ordinal);
        Assert.Contains("The controller observed that the approved HOW no longer matches the project files", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(First, prompt, StringComparison.Ordinal);
        AssertInOrder(rig.HistoryReadableAt(rig.Turns), First, "The controller observed that approved files no longer matched", "the approved HOW was invalidated");

        var inForce = ContextRenderer.Render(ContextProjection.Current(task, rig.Definition(), new ContextReader(AgentSessionPurpose.Primary, new(ContextRig.PrimaryProfile), WriteAuthority.None)));

        foreach (var heading in new[] { ContextRig.WhatHeading, "Semantic revision " })
            Assert.Equal(ContextRig.Block(inForce, heading), ContextRig.Block(prompt, heading));

        Assert.NotNull(ContextRig.Block(prompt, ContextRig.WhatHeading));
        Assert.DoesNotContain(ContextRig.HowHeading, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Done.", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_repair_after_a_failed_verification_carries_what_is_in_force()
    {
        var rig = await ContextRig.CreateAsync(what: true, how: true);
        await rig.ApproveStagesAsync();
        var before = rig.Turns;
        rig.H.Runtime.Enqueue(rig.H.LeavesUnfinished(), rig.H.Renames());

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        var approval = rig.Prompt(before + 1);
        var repair = rig.Prompt(before + 2);

        foreach (var heading in new[] { ContextRig.WhatHeading, ContextRig.HowHeading, "Semantic revision " })
            Assert.Equal(ContextRig.Block(approval, heading), ContextRig.Block(repair, heading));

        Assert.Contains("Your assignment now: implement", repair, StringComparison.Ordinal);
        Assert.DoesNotContain("Task:", repair, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("resumed")]
    [InlineData("fresh")]
    [InlineData("recovered")]
    public async Task Every_way_of_continuing_after_an_approval_carries_the_same_anchors(string path)
    {
        var rig = await ContextRig.CreateAsync(what: true, how: true);
        await rig.ApproveStagesAsync();
        var task = await rig.LoadAsync();
        var expected = ContextRenderer.Render(ContextProjection.Current(task, rig.Definition(), new ContextReader(AgentSessionPurpose.Primary, new(ContextRig.PrimaryProfile), WriteAuthority.Implementation)));

        if (path == "fresh")
            rig.PrimaryStore.Records.Clear();

        if (path == "recovered")
        {
            rig.H.Runtime.FailSend = new AgentRuntimeException("the connection was lost");
            await rig.ContinueAsync();
            rig.H.Runtime.FailSend = null;
        }

        rig.H.Runtime.Enqueue(rig.H.Renames());
        var result = path == "recovered" ? await rig.RetryAsync() : await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);

        foreach (var heading in new[] { ContextRig.WhatHeading, ContextRig.HowHeading, "Semantic revision " })
        {
            Assert.NotNull(ContextRig.Block(expected, heading));
            Assert.Equal(ContextRig.Block(expected, heading), ContextRig.Block(rig.LastPrompt, heading));
        }
    }

    // ---- wording ----------------------------------------------------------------------------------------------------------------

    /// <summary>A task that required no stage, whose agent reports evidence that makes one required, proposes it and has it approved.</summary>
    private static async Task<ContextRig> StageAddedAsync(ReclassificationStage stage, bool provisional)
    {
        var rig = await ContextRig.CreateAsync();
        rig.Signals.OnTurn(1, new AgentReclassificationSignal(Evidence, stage, "A person has to decide how it is routed."));
        rig.Signals.OnTurn(2, stage == ReclassificationStage.What ? WhatFixtures.Signal() : HowFixtures.Signal());
        rig.H.Runtime.Enqueue(
            provisional ? new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// provisional") : DirectHarness.DoesNothing(),
            DirectHarness.DoesNothing());

        var result = await rig.RunAsync();

        Assert.True(result.Status == (stage == ReclassificationStage.What ? DirectRunStatus.AwaitingWhat : DirectRunStatus.AwaitingHow), result.Reason);
        return rig;
    }

    [Theory]
    [InlineData(ReclassificationStage.What, "WHAT")]
    [InlineData(ReclassificationStage.How, "HOW")]
    public async Task A_stage_that_new_evidence_adds_is_said_to_be_required_and_never_invalidated(ReclassificationStage stage, string name)
    {
        var rig = await StageAddedAsync(stage, provisional: false);

        Assert.Contains($"a human-approved {name} is now required.", rig.Prompt(2), StringComparison.Ordinal);
        Assert.Contains($"made a human-approved {name} required", (await rig.LoadAsync()).CurrentSemanticRevision.Explanation, StringComparison.Ordinal);

        if (stage == ReclassificationStage.What)
            await rig.H.Whats.ApproveAsync(Fixture.TaskOne, await rig.PendingAsync(), DirectHarness.WorkspacePath);
        else
            await rig.H.Hows.ApproveAsync(Fixture.TaskOne, await rig.PendingAsync(), DirectHarness.WorkspacePath);

        rig.PrimaryStore.Records.Clear();
        rig.H.Runtime.Enqueue(rig.H.Renames());
        await rig.ContinueAsync();

        Assert.Contains($"a human-approved {name} became required", rig.HistoryReadableAt(rig.Turns), StringComparison.Ordinal);
        Assert.All(rig.H.Runtime.Sends, send => Assert.DoesNotContain("invalidated", send.Prompt, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provisional_work_is_mentioned_exactly_when_the_record_says_there_is_some(bool provisional)
    {
        var rig = await StageAddedAsync(ReclassificationStage.How, provisional);

        Assert.Equal(provisional, (await rig.LoadAsync()).Reclassifications.Single().ProvisionalWork);
        Assert.Equal(provisional, rig.Prompt(2).Contains("provisional work", StringComparison.Ordinal));
        Assert.DoesNotContain("assumptions that the new evidence invalidated", rig.Prompt(2), StringComparison.Ordinal);

        await rig.H.Hows.ApproveAsync(Fixture.TaskOne, await rig.PendingAsync(), DirectHarness.WorkspacePath);
        rig.H.Runtime.Enqueue(rig.H.Reworks());
        await rig.ContinueAsync();

        var approved = rig.Prompt(3);
        Assert.Equal(provisional, approved.Contains("The workspace still holds work done under", StringComparison.Ordinal));
    }
}
