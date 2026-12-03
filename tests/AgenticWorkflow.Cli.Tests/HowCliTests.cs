using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using System.Text.Json;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// The HOW through the real CLI composition: <c>aw run --require how</c> ends at a durable HOW gate over the design file (exit 22) before anything is
/// implemented, with no WHAT; a later, fresh <c>aw</c> process shows the proposal and <c>aw approve</c> / <c>aw request-changes</c> decide it once, resume the
/// same native conversation and, only after approval, let the work proceed. With both stages required the WHAT comes first. Only the agent runtime is scripted.
/// </summary>
public sealed class HowCliTests
{
    private const string Choice = "Write the symbol through a single helper and keep the file format unchanged?";
    private const string Revised = "Write the symbol into src/Feature.txt directly, with no helper?";

    private static AgentHowSignal How(string choice = Choice) => ScriptedHow.Signal(choice);

    private static AgentWhatSignal What() => ScriptedWhat.Signal();

    private static Func<int, string, CancellationToken, Task<AgentTurnOutcome>> Writes(string content = CliHarness.Symbol)
        => (_, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), content + "\n");
            return Task.FromResult(AgentTurnOutcome.Done);
        };

    private static CliHarness NewHarness(string? acceptance = "none")
    {
        var harness = new CliHarness(CliHarness.ValidConfig(acceptance: acceptance));
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();

        return harness;
    }

    /// <summary>A run that requires a HOW whose first turn proposed it without touching the implementation. Exit 22.</summary>
    private static async Task<(CliHarness Harness, TaskId RunId, GateId HowId)> ProposedAsync(string? acceptance = "none")
    {
        var harness = NewHarness(acceptance);
        harness.Factory.Signals!.HowByTurn[1] = How();
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

        Assert.Equal(22, await harness.RunAsync("run", "task", "--require", "how"));

        var result = (harness, harness.PrintedRunId(), harness.PrintedWhatId());
        harness.ResetOutput();

        return result;
    }

    /// <summary>A run that requires both stages: the WHAT proposed in its first turn, not touching the implementation. Exit 20.</summary>
    private static async Task<(TaskId RunId, GateId WhatId)> WhatProposedAsync(CliHarness harness)
    {
        harness.Factory.Signals!.WhatByTurn[1] = What();
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

        Assert.Equal(20, await harness.RunAsync("run", "task", "--require", "what,how"));

        var result = (harness.PrintedRunId(), harness.PrintedWhatId());
        harness.ResetOutput();

        return result;
    }

    /// <summary>
    /// An approved design always ends at a human ACCEPT, even for a run configured without acceptance: accepting finalizes it into the current specifications. This is
    /// that acceptance, naming the preview the person was shown.
    /// </summary>
    private static async Task<int> AcceptAsync(CliHarness harness, TaskId runId)
    {
        var task = await LoadAsync(harness, runId);
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));
        using var document = JsonDocument.Parse(harness.Out.ToString());
        var shown = document.RootElement.GetProperty("operational").GetProperty("finalization").GetProperty("fingerprint").GetString()!;
        harness.ResetOutput();

        return await harness.RunAsync("accept", runId.ToString(), "--gate", task.PendingGate!.Id.ToString(), "--finalization", shown);
    }

    private static string DesignOf(TaskId runId) => $"openspec/changes/aw-{runId.Value:N}/specs/feature/design.md";

    private static async Task<WorkflowTask> LoadAsync(CliHarness harness, TaskId runId)
        => (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Task;

    // ---- the proposal ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_HOW_gate_shows_the_decisions_the_design_files_the_approved_WHAT_and_the_three_actions_and_no_design_text()
    {
        var harness = NewHarness();
        using var _ = harness;
        var (runId, what) = await WhatProposedAsync(harness);
        harness.Factory.Signals!.HowByTurn[2] = How();

        var exit = await harness.RunAsync("approve", runId.ToString(), "--gate", what.ToString());

        var output = harness.Out.ToString();
        Assert.Equal(22, exit);
        Assert.Contains("HOW PROPOSED - AWAITING YOUR APPROVAL", output);
        Assert.Contains($"Designed against the approved WHAT: gate {what}", output);
        Assert.Contains("Decisions for you:", output);
        Assert.Contains(Choice, output);
        Assert.Contains($"{DesignOf(runId)} (change design)", output);
        Assert.Contains("semantic revision 2", output);
        Assert.Contains($"aw spec show {runId}", output);
        Assert.Contains("aw approve", output);
        Assert.Contains("aw request-changes", output);
        Assert.Contains("aw abort", output);
        Assert.DoesNotContain("Detail only the design file states", output);
        Assert.DoesNotContain("hc attach", output);
        Assert.DoesNotContain("aw answer", output);
        Assert.DoesNotContain("aw accept", output);
        Assert.DoesNotContain("COMPLETED", output);

        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.AwaitingHuman, task.WorkflowState);
        Assert.True(task.HowRequired);
        Assert.True(task.WhatRequired);
        Assert.Equal(GateType.How, task.PendingGate!.Type);
        Assert.Empty(task.ImplementationRevisions);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString()));
        Assert.Contains($"Designed against the approved WHAT: gate {what}", harness.Out.ToString());
        Assert.Contains("Files of its WHAT: match this WHAT", harness.Out.ToString());
    }

    [Fact]
    public async Task A_run_that_requires_a_HOW_alone_ends_at_the_HOW_gate_without_any_WHAT()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Signals!.HowByTurn[1] = How();
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

        var exit = await harness.RunAsync("run", "task", "--require", "how");

        var output = harness.Out.ToString();
        Assert.Equal(22, exit);
        Assert.Contains("Required: HOW approval", output);
        Assert.DoesNotContain("Required: WHAT", output);
        Assert.Contains("HOW PROPOSED - AWAITING YOUR APPROVAL", output);
        Assert.Contains("Designed against semantic intent revision 1", output);
        Assert.Contains("without a WHAT specification", output);
        Assert.DoesNotContain("approved WHAT", output);
        Assert.Contains(Choice, output);

        var runId = harness.PrintedRunId();
        var task = await LoadAsync(harness, runId);
        Assert.False(task.WhatRequired);
        Assert.False(task.HasWhatStage);
        Assert.Equal(GateType.How, Assert.Single(task.Gates).Type);
        Assert.Null(task.PendingGate!.How!.Artifacts.Basis.What);
        Assert.Equal(task.CurrentSemanticRevisionId, task.PendingGate.How.Artifacts.Basis.Intent);
        Assert.Equal(
            ["design.md"],
            Directory.EnumerateFiles(Path.Combine(harness.Workspace, "openspec", "changes", $"aw-{runId.Value:N}"), "*", SearchOption.AllDirectories).Select(Path.GetFileName));

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString()));
        var shown = harness.Out.ToString();
        Assert.Contains("Designed against semantic intent revision 1", shown);
        Assert.DoesNotContain("approved WHAT", shown);
        Assert.DoesNotContain("Files of its WHAT", shown);
    }

    [Fact]
    public async Task The_requirement_accepts_what_how_or_both_and_nothing_else()
    {
        var harness = NewHarness();
        using var _ = harness;

        Assert.Equal(2, await harness.RunAsync("run", "task", "--require", "how,ship"));
        Assert.Equal(2, await harness.RunAsync("run", "task", "--require", "how,how"));
        Assert.Equal(2, await harness.RunAsync("run", "task", "--require", "what,"));
        Assert.Equal(2, await harness.RunAsync("run", "task", "--require", "all"));
        Assert.Empty(harness.Factory.Runtime.StartRequests);

        harness.Factory.Signals!.WhatByTurn[1] = What();
        Assert.Equal(20, await harness.RunAsync("run", "task", "--require", "how,what"));   // order is irrelevant; the WHAT still comes first
        var both = await LoadAsync(harness, harness.PrintedRunId());
        Assert.True(both.WhatRequired);
        Assert.True(both.HowRequired);
    }

    [Fact]
    public async Task A_runtime_that_cannot_signal_is_refused_before_anything_starts()
    {
        var plain = new CliHarness(CliHarness.ValidConfig(acceptance: "none"));
        using var _ = plain;

        var exit = await plain.RunAsync("run", "task", "--require", "how");

        Assert.NotEqual(0, exit);
        Assert.Empty(plain.Factory.Runtime.StartRequests);
        Assert.Contains("how_unavailable", plain.Out + plain.Error.ToString());
    }

    [Fact]
    public async Task Work_done_before_a_design_is_proposed_blocks_the_run_with_exit_23_and_is_never_verified_or_completed()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Runtime.Turn = Writes();

        var exit = await harness.RunAsync("run", "task", "--require", "how");

        var output = harness.Out.ToString();
        var runId = harness.PrintedRunId();
        Assert.Equal(23, exit);
        Assert.Contains("BLOCKED - HOW STAGE VIOLATED", output);
        Assert.Contains("aw abort", output);
        Assert.DoesNotContain("aw continue", output);

        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Null(task.CurrentVerification);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains("HOW stage", harness.Out.ToString());
        Assert.NotEqual(0, await harness.RunAsync("continue", runId.ToString()));
    }

    // ---- status and runs, from a fresh process --------------------------------------------------------------------------------------

    [Fact]
    public async Task Status_shows_the_pending_HOW_its_decisions_and_files_the_binding_and_exactly_the_three_actions()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));

        var status = harness.Out.ToString();
        Assert.Contains("AWAITING_HUMAN", status);
        Assert.Contains("Required: HOW approval", status);
        Assert.Contains("Pending gate: HOW", status);
        Assert.Contains(Choice, status);
        Assert.Contains(DesignOf(runId), status);
        Assert.Contains("HOW files: as offered", status);
        Assert.Contains("without a WHAT specification", status);
        Assert.DoesNotContain("Required: WHAT", status);
        Assert.DoesNotContain("approved WHAT", status);
        Assert.Contains("binding: current", status);
        Assert.Contains("content ", status);
        Assert.Contains($"aw approve {runId} --gate {howId}", status);
        Assert.Contains($"aw request-changes {runId} --gate {howId}", status);
        Assert.Contains($"aw abort {runId}", status);
        Assert.DoesNotContain("Detail only the design file states", status);
        Assert.DoesNotContain("hc attach", status);
        Assert.DoesNotContain("aw answer", status);
        Assert.DoesNotContain("aw accept", status);
    }

    [Fact]
    public async Task The_status_json_carries_the_review_of_the_pending_HOW_for_the_cockpit_by_capability_and_without_hashes()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));

        using var document = JsonDocument.Parse(harness.Out.ToString());
        var review = document.RootElement.GetProperty("operational").GetProperty("review");
        Assert.Equal(howId.ToString(), review.GetProperty("gateId").GetString());
        Assert.Equal("HOW", review.GetProperty("stage").GetString());
        Assert.Equal(JsonValueKind.Null, review.GetProperty("reviewed").ValueKind);
        var section = Assert.Single(review.GetProperty("sections").EnumerateArray());
        Assert.Equal("new_artifact", section.GetProperty("kind").GetString());
        Assert.Equal("feature", section.GetProperty("capability").GetString());
        Assert.DoesNotContain("sha256", section.ToString());
    }

    [Fact]
    public async Task A_design_edited_after_the_gate_opened_is_reported_and_cannot_be_approved()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;
        File.AppendAllText(Path.Combine(harness.Workspace, DesignOf(runId)), "A second thought.\n");
        var before = (await LoadAsync(harness, runId)).LastSequence;

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains("HOW files: CHANGED since they were offered", harness.Out.ToString());
        harness.ResetOutput();

        Assert.Equal(18, await harness.RunAsync("approve", runId.ToString(), "--gate", howId.ToString()));

        Assert.Contains("Nothing was recorded", harness.Out + harness.Error.ToString());
        var task = await LoadAsync(harness, runId);
        Assert.Equal(before, task.LastSequence);
        Assert.Equal(howId, task.PendingGate!.Id);
    }

    [Fact]
    public async Task Spec_show_shows_the_offered_design_in_full_and_keeps_showing_it_after_the_file_changed()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;
        var offered = ScriptedHow.Body(How());
        var line = offered.Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1];

        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString()));
        Assert.Contains("Project files: match this HOW", harness.Out.ToString());
        Assert.DoesNotContain("Files of its WHAT", harness.Out.ToString());
        Assert.DoesNotContain(line, harness.Out.ToString());   // the description, not the design
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString(), "--all"));
        Assert.Contains(line, harness.Out.ToString());
        harness.ResetOutput();

        File.WriteAllText(Path.Combine(harness.Workspace, DesignOf(runId)), "Something else entirely.\n");

        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString(), "--gate", howId.ToString(), "--all"));

        var shown = harness.Out.ToString();
        Assert.Contains(line, shown);                                    // what was offered, byte for byte
        Assert.DoesNotContain("Something else entirely.", shown);
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString()));
        Assert.Contains("Project files: DIFFER from this HOW", harness.Out.ToString());
    }

    [Fact]
    public async Task Runs_annotates_a_pending_HOW_from_durable_state_alone()
    {
        var (harness, runId, _) = await ProposedAsync();
        using var _ = harness;

        Assert.Equal(0, await harness.RunAsync("runs"));

        var line = harness.Out.ToString().Split('\n').First(l => l.Contains(runId.ToString(), StringComparison.Ordinal));
        Assert.Contains("AWAITING_HUMAN (HOW)", line);
    }

    [Fact]
    public async Task A_design_far_larger_than_a_message_adds_neither_its_text_nor_its_size_to_the_history_the_prompts_or_the_report()
    {
        const string Current = "openspec/specs/feature/design.md";
        var harness = NewHarness();
        using var _ = harness;
        var large = string.Concat(Enumerable.Range(0, 30_000).Select(n => $"### Component {n}\n\nComponent {n} answers case {n} on its own.\n\n"));
        Assert.True(large.Length > 2_000_000);
        var path = Path.Combine(harness.Workspace, Current.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, large);
        harness.Factory.Signals!.HowByTurn[1] = How() with { BaseDesigns = [Current] };
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

        Assert.Equal(22, await harness.RunAsync("run", "task", "--require", "how"));
        var runId = harness.PrintedRunId();
        var how = harness.PrintedWhatId();
        harness.Factory.Runtime.Turn = Writes();
        Assert.Equal(17, await harness.RunAsync("approve", runId.ToString(), "--gate", how.ToString()));

        var task = await LoadAsync(harness, runId);
        Assert.Contains(task.ApprovedHow!.Artifacts.Artifacts, a => a.Path == Current);
        Assert.DoesNotContain("answers case", harness.Out.ToString());
        Assert.All(harness.Factory.Runtime.Prompts, prompt =>
        {
            Assert.DoesNotContain("answers case", prompt);
            Assert.True(prompt.Length < 20_000, $"A prompt of {prompt.Length} characters.");
        });

        // The run keeps the exact bytes beside its history, never in it.
        var history = Directory.EnumerateFiles(harness.Home, "*.db*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);
        Assert.InRange(history, 1, large.Length / 2);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString(), "--gate", how.ToString(), "--artifact", Current));
        Assert.Equal(large, harness.Out.ToString());
    }

    // ---- aw approve ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Approving_resumes_the_same_conversation_pointed_at_the_approved_design_and_then_the_work_completes()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;
        harness.Factory.Runtime.Turn = Writes();

        var exit = await harness.RunAsync("approve", runId.ToString(), "--gate", howId.ToString());

        var output = harness.Out.ToString();
        Assert.Equal(17, exit);   // configured without acceptance, yet the approved design is finalized only by a human ACCEPT
        Assert.Contains("HOW proposal", output);
        Assert.Contains("approved", output);
        Assert.Contains("Nothing is implemented, verified or complete yet", output);
        Assert.Contains("Agent continuation: resumed native conversation", output);
        Assert.Equal(0, await AcceptAsync(harness, runId));

        Assert.All(harness.Factory.Conversations!.Resumes, r => Assert.Equal(ScriptedConversations.FirstReference, r.Conversation.Reference));
        Assert.Single(harness.Factory.Runtime.StartRequests);

        var task = await LoadAsync(harness, runId);
        var prompt = harness.Factory.Runtime.Prompts[^1];
        Assert.StartsWith("The HOW proposal was approved.", prompt, StringComparison.Ordinal);
        Assert.Contains(task.ApprovedHow!.Artifacts.Identity.Value, prompt);
        Assert.Contains(DesignOf(runId), prompt);
        Assert.Contains("Continue from the current workspace, implementing that design.", prompt);
        Assert.Contains($"Designed against semantic intent revision {task.ApprovedHow.Artifacts.Basis.Intent}", prompt);
        Assert.DoesNotContain("WHAT set:", prompt);
        Assert.DoesNotContain("The approved WHAT in force", prompt);
        Assert.DoesNotContain("Detail only the design file states", prompt);

        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.Equal(2, task.GateDecisions.Length);
        Assert.Equal(
            [SemanticChangeKind.Initial, SemanticChangeKind.HumanHowApproval],
            task.SemanticRevisions.Select(r => r.Kind).ToArray());
        Assert.Equal(task.CurrentSemanticRevisionId, task.CurrentImplementationRevision!.SemanticRevisionId);
    }

    [Fact]
    public async Task With_human_acceptance_approval_leads_to_the_ordinary_ACCEPT_gate_never_to_acceptance()
    {
        var (harness, runId, howId) = await ProposedAsync(acceptance: "human");
        using var _ = harness;
        harness.Factory.Runtime.Turn = Writes();

        var exit = await harness.RunAsync("approve", runId.ToString(), "--gate", howId.ToString());

        Assert.Equal(17, exit);
        var task = await LoadAsync(harness, runId);
        Assert.Equal(GateType.Accept, task.PendingGate!.Type);
        Assert.Equal(WorkflowState.AwaitingHuman, task.WorkflowState);
    }

    [Fact]
    public async Task A_second_a_wrong_or_an_unknown_approval_is_refused_and_records_nothing()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;
        harness.Factory.Runtime.Turn = Writes();

        Assert.Equal(2, await harness.RunAsync("approve", runId.ToString()));
        Assert.Equal(18, await harness.RunAsync("approve", runId.ToString(), "--gate", Guid.NewGuid().ToString()));
        Assert.Empty((await LoadAsync(harness, runId)).GateDecisions);
        Assert.Empty(harness.Factory.Conversations!.Resumes);

        harness.Factory.Runtime.Turn = Writes();
        Assert.Equal(17, await harness.RunAsync("approve", runId.ToString(), "--gate", howId.ToString()));
        harness.ResetOutput();

        Assert.Equal(18, await harness.RunAsync("approve", runId.ToString(), "--gate", howId.ToString()));
        Assert.Contains("already decided", harness.Out + harness.Error.ToString());
        var task = await LoadAsync(harness, runId);
        Assert.Single(task.GateDecisions);
        Assert.Equal(2, task.SemanticRevisions.Length);
    }

    [Fact]
    public async Task Answer_and_accept_do_not_decide_a_HOW_gate()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;

        Assert.Equal(18, await harness.RunAsync("answer", runId.ToString(), "--question", howId.ToString(), "--text", "yes"));
        Assert.Equal(18, await harness.RunAsync("accept", runId.ToString(), "--gate", howId.ToString()));
        Assert.Empty((await LoadAsync(harness, runId)).GateDecisions);
    }

    // ---- aw request-changes ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task One_round_of_changes_keeps_v1_historical_v2_current_and_implements_only_after_the_second_approval()
    {
        var (harness, runId, v1) = await ProposedAsync();
        using var _ = harness;
        harness.Factory.Signals!.HowByTurn[2] = How(Revised);
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);   // revising changes nothing but the design

        var changes = await harness.RunAsync("request-changes", runId.ToString(), "--gate", v1.ToString(), "--feedback", "No helper; write it inline.");

        var output = harness.Out.ToString();
        Assert.Equal(22, changes);   // the revision is a new proposal, not an implementation
        Assert.Contains(Revised, output);
        var prompt = harness.Factory.Runtime.Prompts[^1];
        Assert.StartsWith("The human requested changes to the HOW proposal:", prompt, StringComparison.Ordinal);
        Assert.Contains("No helper; write it inline.", prompt);
        Assert.Contains("Do not implement yet.", prompt);

        var v2 = harness.PrintedWhatId();
        Assert.NotEqual(v1, v2);
        var mid = await LoadAsync(harness, runId);
        Assert.Equal(GateStatus.ChangesRequested, mid.StatusOf(mid.Gates[0]));
        Assert.Equal(Choice, mid.Gates[0].How!.Surface.Decisions[0].Choice);
        Assert.Equal(Revised, mid.PendingGate!.How!.Surface.Decisions[0].Choice);
        Assert.NotEqual(mid.Gates[0].How!.Artifacts.Identity, mid.PendingGate.How.Artifacts.Identity);
        Assert.Empty(mid.ImplementationRevisions);

        harness.ResetOutput();
        Assert.Equal(18, await harness.RunAsync("approve", runId.ToString(), "--gate", v1.ToString()));

        harness.Factory.Runtime.Turn = Writes();
        Assert.Equal(17, await harness.RunAsync("approve", runId.ToString(), "--gate", v2.ToString()));
        Assert.Equal(0, await AcceptAsync(harness, runId));

        var done = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Completed, done.WorkflowState);
        Assert.Equal(
            [SemanticChangeKind.Initial, SemanticChangeKind.HumanHowChanges, SemanticChangeKind.HumanHowApproval],
            done.SemanticRevisions.Select(r => r.Kind).ToArray());
        Assert.Equal(2, harness.Factory.Conversations!.Resumes.Count);
        Assert.All(harness.Factory.Conversations.Resumes, r => Assert.Equal(ScriptedConversations.FirstReference, r.Conversation.Reference));

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();
        Assert.Contains("No helper; write it inline.", status);   // the feedback history is shown, in order
        Assert.True(status.IndexOf(Choice, StringComparison.Ordinal) < status.IndexOf(Revised, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_agent_that_implements_instead_of_revising_violates_the_HOW_stage()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;
        harness.Factory.Runtime.Turn = Writes();
        harness.Factory.Signals!.HowByTurn[2] = How(Revised);

        Assert.Equal(23, await harness.RunAsync("request-changes", runId.ToString(), "--gate", howId.ToString(), "--feedback", "Narrower."));

        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Empty(task.ImplementationRevisions);
        Assert.False(task.MayImplement);
    }

    // ---- abort and recovery ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Aborting_cancels_the_pending_HOW_and_it_can_no_longer_be_approved()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;

        var exit = await harness.RunAsync("abort", runId.ToString());

        Assert.Equal(16, exit);
        Assert.Contains("HOW", harness.Out.ToString());
        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Cancelled, task.WorkflowState);
        Assert.Equal(GateStatus.Cancelled, task.StatusOf(task.Gates[^1]));
        Assert.Equal(18, await harness.RunAsync("approve", runId.ToString(), "--gate", howId.ToString()));
    }

    [Fact]
    public async Task A_resume_failure_after_the_approval_is_BLOCKED_and_continue_finishes_it_without_a_second_decision_or_revision()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;
        harness.Factory.Conversations!.ResumeFailure = new AgentRuntimeException("the core is unreachable");

        Assert.Equal(14, await harness.RunAsync("approve", runId.ToString(), "--gate", howId.ToString()));

        var blocked = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Blocked, blocked.WorkflowState);
        Assert.Equal(GateAction.Approve, blocked.DecisionFor(howId)!.Action);
        Assert.Empty(blocked.ImplementationRevisions);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();
        Assert.Contains($"aw continue {runId}", status);
        Assert.Contains("HOW", status);

        harness.Factory.Conversations.ResumeFailure = null;
        harness.Factory.Runtime.Turn = Writes();
        harness.ResetOutput();

        Assert.Equal(17, await harness.RunAsync("continue", runId.ToString()));
        Assert.Equal(0, await AcceptAsync(harness, runId));

        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.Equal(2, task.GateDecisions.Length);   // the approval and the acceptance, each once
        Assert.Equal(2, task.SemanticRevisions.Length);
        Assert.Equal([GateType.How, GateType.Accept], task.Gates.Select(g => g.Type).ToArray());
        Assert.Contains("The HOW proposal was approved.", harness.Factory.Runtime.Prompts[^1]);
    }

    [Fact]
    public async Task A_design_changed_by_a_turn_that_never_ended_blocks_the_continuation_and_the_kept_turn_says_what_was_approved()
    {
        var (harness, runId, howId) = await ProposedAsync();
        using var _ = harness;
        harness.Factory.Runtime.Turn = (_, workspace, _) =>
        {
            File.AppendAllText(Path.Combine(workspace, DesignOf(runId)), "The agent's own thought.\n");

            throw new AgentRuntimeException("the agent process disappeared");
        };

        await harness.RunAsync("approve", runId.ToString(), "--gate", howId.ToString());

        var store = new RunUnjudgedTurnStore(new RunStore(harness.Home), harness.Services().Clock);
        var kept = (await store.FindAsync(runId))!;
        Assert.Equal(ApprovedSpecification.How, kept.Approved);

        var prompts = harness.Factory.Runtime.Prompts.Count;
        harness.Factory.Runtime.Turn = Writes();
        harness.ResetOutput();

        Assert.Equal(38, await harness.RunAsync("continue", runId.ToString()));
        Assert.Contains(DesignOf(runId), harness.Out.ToString());
        Assert.Equal(prompts, harness.Factory.Runtime.Prompts.Count);
        Assert.Empty((await LoadAsync(harness, runId)).ImplementationRevisions);

        foreach (var approved in new[] { ApprovedSpecification.Nothing, ApprovedSpecification.What, ApprovedSpecification.How, ApprovedSpecification.What | ApprovedSpecification.How })
        {
            await store.SaveAsync(runId, new UnjudgedTurn(kept.Before, approved));

            Assert.Equal(approved, (await store.FindAsync(runId))!.Approved);
        }

        var path = store.PathOf(runId);
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"What, How\"", "7", StringComparison.Ordinal));

        await Assert.ThrowsAsync<InvalidDataException>(() => store.FindAsync(runId));
    }

    // ---- WHAT then HOW ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Requiring_both_runs_the_WHAT_first_then_the_HOW_and_implements_only_after_both_are_approved()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Signals!.WhatByTurn[1] = What();
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);

        Assert.Equal(20, await harness.RunAsync("run", "task", "--require", "what,how"));
        var runId = harness.PrintedRunId();
        var whatId = harness.PrintedWhatId();
        Assert.Contains("Required: WHAT approval", harness.Out.ToString());
        Assert.Contains("Required: HOW approval", harness.Out.ToString());
        harness.ResetOutput();

        // approving the WHAT does not permit implementation: the agent is told the HOW is still required and proposes it
        harness.Factory.Signals.HowByTurn[2] = How();
        Assert.Equal(22, await harness.RunAsync("approve", runId.ToString(), "--gate", whatId.ToString()));
        var afterWhat = await LoadAsync(harness, runId);
        Assert.True(afterWhat.WhatApproved);
        Assert.False(afterWhat.MayImplement);
        Assert.Equal(GateType.How, afterWhat.PendingGate!.Type);
        Assert.Contains("The WHAT is approved. HOW approval is still required: do not implement yet.", harness.Factory.Runtime.Prompts[^1]);
        Assert.Empty(afterWhat.ImplementationRevisions);
        var howId = harness.PrintedWhatId();
        harness.ResetOutput();

        harness.Factory.Runtime.Turn = Writes();
        Assert.Equal(17, await harness.RunAsync("approve", runId.ToString(), "--gate", howId.ToString()));
        Assert.Equal(0, await AcceptAsync(harness, runId));

        var done = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Completed, done.WorkflowState);
        Assert.Equal(
            [SemanticChangeKind.Initial, SemanticChangeKind.HumanWhatApproval, SemanticChangeKind.HumanHowApproval],
            done.SemanticRevisions.Select(r => r.Kind).ToArray());
        Assert.Equal([GateType.What, GateType.How, GateType.Accept], done.Gates.Select(g => g.Type).ToArray());
        Assert.StartsWith("The HOW proposal was approved.", harness.Factory.Runtime.Prompts[^1], StringComparison.Ordinal);
        Assert.All(harness.Factory.Conversations!.Resumes, r => Assert.Equal(ScriptedConversations.FirstReference, r.Conversation.Reference));
    }

    // ---- everything else is unchanged ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_the_requirement_a_task_the_agent_does_not_propose_for_runs_directly_and_is_never_asked_for_a_stage()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Runtime.Turn = Writes();

        var exit = await harness.RunAsync("run", "task");

        var output = harness.Out.ToString();
        Assert.Equal(0, exit);
        Assert.DoesNotContain("Required: HOW", output);
        Assert.Contains("COMPLETED", output);
        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.False(task.HowRequired);
        Assert.Empty(task.Gates);
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
    }

    [Fact]
    public async Task A_design_proposed_for_a_task_without_the_stage_opens_no_gate()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Signals!.HowByTurn[1] = How();
        harness.Factory.Runtime.Turn = (n, workspace, token) => n == 2 ? Writes()(n, workspace, token) : Task.FromResult(AgentTurnOutcome.Done);

        Assert.Equal(0, await harness.RunAsync("run", "task"));

        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.False(task.HasHowStage);
        Assert.Empty(task.Gates);
        Assert.Contains("this task has no HOW stage", harness.Factory.Runtime.Prompts[1]);
    }

    [Fact]
    public async Task Help_documents_the_HOW_requirement_and_its_exit_codes()
    {
        var harness = NewHarness();
        using var _ = harness;

        Assert.Equal(0, await harness.RunAsync("help"));

        var help = harness.Out.ToString();
        Assert.Contains("--require what|how|review|prove|what,how,review,prove", help);
        Assert.Contains("22 the agent proposed the HOW", help);
        Assert.Contains("23 the HOW stage was violated", help);
        Assert.Contains("docs/concepts.md", help);
    }
}
