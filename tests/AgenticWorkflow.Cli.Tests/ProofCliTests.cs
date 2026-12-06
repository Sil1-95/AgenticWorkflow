using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// M8 through the real CLI composition: <c>aw run --require prove</c> needs an explicit prover profile (refused before anything exists otherwise), the working agent writes a
/// Proof Contract, a fresh prover session judges the verified work, the run completes only over a current proof PASS, and <c>aw status</c> and the run report show the
/// contract, the rounds in order and the prover's cost without a transcript. Only the agent runtime is scripted.
/// </summary>
public sealed class ProofCliTests
{
    private static AgentProveRequestSignal Contract(string rationale = "The symbol must exist and nothing else may change.")
        => new(
            rationale,
            [
                new AgentProofClaim(
                    "c1",
                    "The symbol is exposed in src/Feature.txt.",
                    [new AgentProofEvidenceRequirement("verification", "symbol_present")],
                    "The file contains the symbol on its own line."),
            ]);

    private static AgentProofSubmission Pass(string summary = "The symbol is exposed and nothing else changed.")
        => new(summary, [new AgentProofClaimResult("c1", "pass", ["verification:symbol_present"], "Established by the controller's check.")]);

    private static AgentProofSubmission Fail()
        => new("One claim does not hold.", [new AgentProofClaimResult("c1", "fail", ["verification:symbol_present"], "Feature.txt has no trailing marker.")]);

    private static CliHarness NewHarness(string? prover = CliHarness.DefaultProfile, string? reviewer = null, string? acceptance = "none", int maxTurns = 3)
    {
        var harness = new CliHarness(CliHarness.ValidConfig(acceptance: acceptance, maxTurns: maxTurns, reviewer: reviewer, prover: prover));
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();
        harness.Factory.Runtime.Turn = (_, workspace, _) =>
        {
            // a locked harness refuses the edit, as the real ones do
            if (!harness.Factory.Runtime.IsLocked)
                File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), CliHarness.Symbol + "\n");

            return Task.FromResult(AgentTurnOutcome.Done);
        };

        return harness;
    }

    private static async Task<WorkflowTask> LoadAsync(CliHarness harness, TaskId runId)
        => (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Task;

    // ---- the requirement and its binding --------------------------------------------------------------------------------------------

    [Fact]
    public async Task require_prove_is_persisted_with_the_explicit_prover_binding_and_implies_nothing_else()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Pass();

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        Assert.Equal(0, exit);
        var output = harness.Out.ToString();
        Assert.Contains("Required: formal PROVE", output);
        Assert.DoesNotContain("Required: WHAT", output);
        Assert.DoesNotContain("Required: HOW", output);
        Assert.DoesNotContain("Required: independent REVIEW", output);

        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.True(task.ProveRequired);
        Assert.True(task.IsProveRequired);
        Assert.False(task.ReviewRequired);
        Assert.False(task.WhatRequired);
        Assert.False(task.HowRequired);
        Assert.Empty(task.Reviews);
        Assert.Equal(new ProfileId("claude-default"), task.RoleBindings[WellKnownRoles.Prover].Profile.Id);
        Assert.False(task.RoleBindings.ContainsKey(WellKnownRoles.Reviewer));
    }

    [Fact]
    public async Task Without_a_selected_prover_a_forced_proof_is_refused_before_any_state_or_session_exists()
    {
        var harness = NewHarness(prover: null);
        using var _ = harness;

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        Assert.Equal(2, exit);
        Assert.Contains("missing_binding", harness.Error.ToString());
        Assert.Contains("prover", harness.Error.ToString());
        Assert.Contains("never", harness.Error.ToString());
        Assert.Empty(harness.Factory.Runtime.StartRequests);
        Assert.Equal(0, harness.Factory.Created);
        Assert.DoesNotContain(Directory.GetFiles(harness.Home, "*", SearchOption.AllDirectories), f => f.EndsWith(".db", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_selected_reviewer_never_stands_in_for_the_prover()
    {
        var harness = NewHarness(prover: null, reviewer: "claude-default");
        using var _ = harness;

        Assert.Equal(2, await harness.RunAsync("run", "task", "--require", "prove"));
        Assert.Empty(harness.Factory.Runtime.StartRequests);
    }

    [Theory]
    [InlineData("prove", true, false, false, false)]
    [InlineData("prove,review", true, false, false, true)]
    [InlineData("review,prove", true, false, false, true)]
    [InlineData("what,prove", true, true, false, false)]
    [InlineData("how,review,prove", true, false, true, true)]
    [InlineData("prove,how,what", true, true, true, false)]
    public async Task The_requirement_composes_in_any_order_and_each_word_stands_for_itself(string value, bool prove, bool what, bool how, bool review)
    {
        var harness = NewHarness(reviewer: "claude-default");
        using var _ = harness;
        harness.Factory.Signals!.WhatByTurn[1] = ScriptedWhat.Signal("Expose the symbol.");
        harness.Factory.Signals.HowByTurn[1] = ScriptedHow.Signal("One write?");

        await harness.RunAsync("run", "task", "--require", value);

        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Equal(prove, task.ProveRequired);
        Assert.Equal(what, task.WhatRequired);
        Assert.Equal(how, task.HowRequired);
        Assert.Equal(review, task.ReviewRequired);
    }

    [Theory]
    [InlineData("prove,prove")]
    [InlineData("prove,ship")]
    [InlineData("prove,")]
    public async Task A_repeated_or_unknown_word_in_the_requirement_is_a_usage_error_and_nothing_starts(string value)
    {
        var harness = NewHarness();
        using var _ = harness;

        Assert.Equal(2, await harness.RunAsync("run", "task", "--require", value));
        Assert.Empty(harness.Factory.Runtime.StartRequests);
    }

    // ---- a proof run -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_passing_proof_completes_the_run_and_the_report_and_status_show_the_contract_and_the_proof_without_any_transcript()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Pass();

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        var output = harness.Out.ToString();
        Assert.Equal(0, exit);
        Assert.Contains("COMPLETED", output);
        Assert.Contains("Proof: PASS (current)", output);
        Assert.Contains("Prover: profile 'claude-default' (explicitly bound", output);
        Assert.Contains("Proof Contract: 1 claim(s)", output);
        Assert.Contains("requires: verification:symbol_present", output);
        Assert.Contains("Proof round 1: PASS (current)", output);
        Assert.Contains("independent of the working conversation", output);
        Assert.Contains("The symbol is exposed and nothing else changed.", output);

        var runId = harness.PrintedRunId();
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();
        Assert.Contains("PROVE: REQUIRED", status);
        Assert.Contains("Proof: PASS (current)", status);
        Assert.DoesNotContain("STALE", status);
        Assert.DoesNotContain("transcript", status, StringComparison.OrdinalIgnoreCase);

        // one working agent session and one prover session, never the same
        Assert.Equal(2, harness.Factory.Runtime.Prompts.Count);            // the task, then the go-ahead once the contract was bound
        Assert.Equal([true, false], harness.Factory.Runtime.LockedPrompts);
        Assert.Single(harness.Factory.Runtime.ProverPrompts);
        Assert.Equal(AgentSessionPurpose.Prove, harness.Factory.Runtime.StartRequests[1].Purpose);
        Assert.DoesNotContain(harness.Factory.Runtime.Prompts[0], harness.Factory.Runtime.ProverPrompts[0]);
        Assert.Contains("Proof Contract", harness.Factory.Runtime.Prompts[0]);   // the working agent is told how to write one
    }

    [Fact]
    public async Task The_run_report_keeps_the_proof_rounds_in_order_when_the_first_proof_failed()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Fail();
        harness.Factory.Signals.ProofByCall[2] = Pass("The marker is present now.");
        harness.Factory.Runtime.Turn = (turn, workspace, _) =>
        {
            if (!harness.Factory.Runtime.IsLocked)
                File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), turn == 2 ? CliHarness.Symbol + "\n" : CliHarness.Symbol + "\n-- end --\n");

            return Task.FromResult(AgentTurnOutcome.Done);
        };

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        var output = harness.Out.ToString();
        Assert.Equal(0, exit);
        Assert.True(output.IndexOf("Proof round 1: FAIL", StringComparison.Ordinal) < output.IndexOf("Proof round 2: PASS", StringComparison.Ordinal));
        Assert.Contains("Feature.txt has no trailing marker", output);
        Assert.Contains("Proof: PASS (current)", output);

        // the SAME working agent session heard the findings; the second prover is a different, fresh session
        Assert.Equal(3, harness.Factory.Runtime.Prompts.Count);
        Assert.StartsWith("Formal PROVE did not establish every claim", harness.Factory.Runtime.Prompts[2], StringComparison.Ordinal);
        Assert.Equal(2, harness.Factory.Runtime.ProverPrompts.Count);
        Assert.Contains("The previous proof (round 1, FAIL)", harness.Factory.Runtime.ProverPrompts[1]);

        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Equal(2, task.Proofs.Length);
        Assert.NotEqual(task.Proofs[0].ProverSession, task.Proofs[1].ProverSession);
        Assert.Equal(task.Proofs[0].WorkingAgentSession, task.Proofs[1].WorkingAgentSession);
        Assert.Single(task.ProofContracts);
        Assert.Equal(ProofStatus.PassedCurrent, task.ProofStatus);
    }

    [Fact]
    public async Task With_REVIEW_and_PROVE_both_required_the_review_passes_first_and_the_report_shows_both()
    {
        var harness = NewHarness(reviewer: "claude-default");
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ReviewByCall[1] = new AgentReviewSubmission("PASS", "Reviewed and fine.", [], null);
        harness.Factory.Signals.ProofByCall[1] = Pass();

        var exit = await harness.RunAsync("run", "task", "--require", "review,prove");

        var output = harness.Out.ToString();
        Assert.Equal(0, exit);
        Assert.Contains("Review: PASS (current)", output);
        Assert.Contains("Proof: PASS (current)", output);
        Assert.Equal([AgentSessionPurpose.Primary, AgentSessionPurpose.Review, AgentSessionPurpose.Prove], harness.Factory.Runtime.StartRequests.Select(r => r.Purpose).ToArray());

        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Equal(task.Reviews[0].Id, task.Proofs[0].ReviewId);
        Assert.Equal(new ProfileId("claude-default"), task.RoleBindings[WellKnownRoles.Prover].Profile.Id);
        Assert.Equal(new ProfileId("claude-default"), task.RoleBindings[WellKnownRoles.Reviewer].Profile.Id);
    }

    // ---- the blocks and their exit codes --------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_prover_that_changes_the_workspace_exits_28_blocked_with_the_workspace_left_exactly_as_it_was()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Pass();
        harness.Factory.Runtime.ProverTurn = (_, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Prover.txt"), "the prover was here\n");
            return Task.FromResult(AgentTurnOutcome.Done);
        };

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        var output = harness.Out.ToString();
        Assert.Equal(28, exit);
        Assert.Contains("BLOCKED - PROVER MODIFIED THE WORKSPACE", output);
        Assert.Contains("nothing was absorbed as an implementation and nothing was reverted", output);
        Assert.True(File.Exists(Path.Combine(harness.Workspace, "src", "Prover.txt")));

        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Empty(task.Proofs);
        Assert.Single(task.ImplementationRevisions);

        // 'aw continue' is not a generic retry: this block is not a recoverable continuation
        harness.ResetOutput();
        Assert.NotEqual(0, await harness.RunAsync("continue", task.Id.ToString()));
    }

    [Fact]
    public async Task A_prover_whose_commands_write_only_what_Git_ignores_has_its_proof_recorded()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Write(".gitignore", "out/\n");
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Pass();
        harness.Factory.Runtime.ProverTurn = (_, workspace, _) =>
        {
            Directory.CreateDirectory(Path.Combine(workspace, "out"));
            File.WriteAllText(Path.Combine(workspace, "out", "verify.log"), "ran\n");
            return Task.FromResult(AgentTurnOutcome.Done);
        };

        Assert.Equal(0, await harness.RunAsync("run", "task", "--require", "prove"));

        Assert.Single((await LoadAsync(harness, harness.PrintedRunId())).Proofs);
    }

    [Fact]
    public async Task A_missing_Proof_Contract_exits_30_blocked_after_one_reminder_with_nothing_implemented()
    {
        var harness = NewHarness();
        using var _ = harness;

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        var output = harness.Out.ToString();
        Assert.Equal(30, exit);
        Assert.Contains("BLOCKED - PROOF CONTRACT MISSING", output);
        Assert.Equal(2, harness.Factory.Runtime.Prompts.Count);   // the task and exactly one reminder
        Assert.Single(harness.Factory.Runtime.StartRequests);     // no prover was started
        Assert.Equal([true, true], harness.Factory.Runtime.LockedPrompts);   // neither turn could change the project

        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Empty(task.ProofContracts);
        Assert.True(task.IsProofContractMissing);
    }

    [Fact]
    public async Task A_proof_that_still_fails_with_no_turn_left_exits_29_incomplete()
    {
        var harness = NewHarness(maxTurns: 1);
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Fail();

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        var output = harness.Out.ToString();
        Assert.Equal(29, exit);
        Assert.Contains("INCOMPLETE - PROOF STILL FAILING", output);
        Assert.Contains("Proof round 1: FAIL", output);

        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.NotEqual(WorkflowState.Completed, task.WorkflowState);
        Assert.Equal(ProofStatus.Failed, task.ProofStatus);
    }

    // ---- a proof that does not pass over a candidate nobody changes --------------------------------------------------------------------

    private static AgentProofSubmission Inconclusive()
        => new("The observation is not possible here.", [new AgentProofClaimResult("c1", "inconclusive", ["verification:symbol_present"], "The staging service the claim observes is unreachable.")]);

    private static async Task<(CliHarness Harness, TaskId RunId)> BlockedInconclusiveAsync()
    {
        var harness = NewHarness(maxTurns: 4);
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Inconclusive();

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        Assert.Equal(39, exit);

        return (harness, harness.PrintedRunId());
    }

    [Fact]
    public async Task An_inconclusive_proof_on_an_unchanged_candidate_exits_39_blocked_and_says_so_without_calling_it_a_failure()
    {
        var (harness, runId) = await BlockedInconclusiveAsync();
        using var _ = harness;

        var output = harness.Out.ToString();
        Assert.Contains("BLOCKED - PROOF INCONCLUSIVE - EVIDENCE REQUIRED", output);
        Assert.DoesNotContain("PROOF STILL FAILING", output);
        Assert.Contains("Proof round 1: INCONCLUSIVE", output);
        Assert.Contains("aw continue", output);
        Assert.Contains("staging service the claim observes is unreachable", output);               // the per-claim reason is shown
        Assert.Single(harness.Factory.Runtime.ProverPrompts);

        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();
        Assert.Contains("INCONCLUSIVE (evidence required", status);
        Assert.DoesNotContain("PROOF STILL FAILING", status);
        Assert.Contains("aw continue", status);
    }

    [Fact]
    public async Task The_turn_limit_before_the_inconclusive_opportunity_says_the_repair_is_pending_not_that_evidence_is_required()
    {
        var harness = NewHarness(maxTurns: 1);
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Inconclusive();

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        var output = harness.Out.ToString();
        Assert.Equal(39, exit);
        Assert.Contains("BLOCKED - PROOF INCONCLUSIVE - REPAIR OPPORTUNITY PENDING", output);
        Assert.DoesNotContain("EVIDENCE REQUIRED", output);
        Assert.DoesNotContain("PROOF STILL FAILING", output);
        Assert.Single(harness.Factory.Runtime.ProverPrompts);

        var runId = harness.PrintedRunId();
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();
        Assert.Contains("one opportunity", status);
        Assert.DoesNotContain("INCONCLUSIVE (evidence required", status);                            // the evidence-required state is a different one
    }

    [Fact]
    public async Task continue_after_an_inconclusive_block_runs_a_fresh_prover_over_the_same_candidate_and_completes_on_a_pass()
    {
        var (harness, runId) = await BlockedInconclusiveAsync();
        using var _ = harness;
        var blocked = await LoadAsync(harness, runId);
        var workingPrompts = harness.Factory.Runtime.Prompts.Count;
        harness.Factory.Signals!.ProofByCall[2] = Pass();
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));

        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.Equal([ProofVerdict.Inconclusive, ProofVerdict.Pass], task.Proofs.Select(p => p.Verdict).ToArray());
        Assert.Equal(blocked.ImplementationRevisions.Length, task.ImplementationRevisions.Length);
        Assert.Equal(task.Proofs[0].ImplementationRevisionId, task.Proofs[1].ImplementationRevisionId);
        Assert.Equal(2, harness.Factory.Runtime.ProverPrompts.Count);
        Assert.Equal(workingPrompts, harness.Factory.Runtime.Prompts.Count);                           // the working agent was not prompted again: no repair turn
        Assert.Contains("fresh independent prover re-proves the same candidate", harness.Out.ToString());
    }

    [Fact]
    public async Task continue_after_an_inconclusive_block_refuses_a_candidate_that_changed_and_never_re_baselines()
    {
        var (harness, runId) = await BlockedInconclusiveAsync();
        using var _ = harness;
        var feature = Path.Combine(harness.Workspace, "src", "Feature.txt");
        var verified = File.ReadAllText(feature);
        File.WriteAllText(feature, verified + "changed while blocked\n");
        harness.Factory.Signals!.ProofByCall[2] = Pass();
        harness.ResetOutput();

        var exit = await harness.RunAsync("continue", runId.ToString());

        Assert.NotEqual(0, exit);
        Assert.Contains("the workspace is not the verified candidate", harness.Out.ToString() + harness.Error.ToString());
        var refused = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Blocked, refused.WorkflowState);
        Assert.Single(refused.Proofs);
        Assert.Single(harness.Factory.Runtime.ProverPrompts);

        File.WriteAllText(feature, verified);
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    [Fact]
    public async Task A_fail_that_a_fresh_prover_confirms_after_an_unchanged_dispute_exits_29_after_exactly_two_proofs()
    {
        var harness = NewHarness(maxTurns: 5);
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Fail();
        harness.Factory.Signals.ProofByCall[2] = Fail();

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        var output = harness.Out.ToString();
        Assert.Equal(29, exit);
        Assert.Contains("INCOMPLETE - PROOF STILL FAILING", output);
        Assert.DoesNotContain("INCONCLUSIVE", output);
        Assert.Equal(2, harness.Factory.Runtime.ProverPrompts.Count);
        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Equal(2, task.Proofs.Length);
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
    }

    // ---- what status says can still be done ----------------------------------------------------------------------------------------------

    private static async Task<string> StatusAsync(CliHarness harness, TaskId runId, params string[] options)
    {
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync(["status", runId.ToString(), .. options]));

        return harness.Out.ToString();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Status_of_a_proof_awaiting_evidence_offers_exactly_the_continue_that_is_accepted(bool baselineLost)
    {
        var (harness, runId) = await BlockedInconclusiveAsync();
        using var _ = harness;

        if (baselineLost)
        {
            foreach (var file in Directory.EnumerateFiles(harness.Home, ContinuationBaselineStore.FileName, SearchOption.AllDirectories).ToList())
                File.Delete(file);
        }

        var status = await StatusAsync(harness, runId);

        Assert.Contains("the proof is blocked awaiting evidence or an external condition; nothing is working on it.", status);
        Assert.DoesNotContain("runtime failure", status);
        Assert.DoesNotContain("would be refused", status);
        Assert.Contains($"aw continue {runId}   (once the needed evidence is available", status);

        using (var json = System.Text.Json.JsonDocument.Parse(await StatusAsync(harness, runId, "--json")))
        {
            Assert.Equal(["continue", "abort"], json.RootElement.GetProperty("recovery").GetProperty("actions").EnumerateArray().Select(a => a.GetString()!).ToArray());
            Assert.Equal("blocked", json.RootElement.GetProperty("state").GetString());
        }

        harness.Factory.Signals!.ProofByCall[2] = Pass();
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));
    }

    [Fact]
    public async Task Status_of_a_blocked_proof_over_a_changed_workspace_says_continue_would_be_refused_and_does_not_offer_it()
    {
        var (harness, runId) = await BlockedInconclusiveAsync();
        using var _ = harness;

        foreach (var file in Directory.EnumerateFiles(harness.Home, ContinuationBaselineStore.FileName, SearchOption.AllDirectories).ToList())
            File.Delete(file);

        File.AppendAllText(Path.Combine(harness.Workspace, "src", "Feature.txt"), "changed while blocked\n");

        var status = await StatusAsync(harness, runId);

        Assert.Contains("'aw continue' would be refused until the verified files are restored", status);
        Assert.DoesNotContain($"aw continue {runId}   (", status);
        Assert.Contains($"aw abort {runId}", status);
        harness.ResetOutput();
        Assert.NotEqual(0, await harness.RunAsync("continue", runId.ToString()));
    }

    [Fact]
    public async Task Status_of_a_confirmed_FAIL_that_can_only_be_aborted_promises_no_repair_and_no_further_prover()
    {
        var harness = NewHarness(maxTurns: 5);
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Fail();
        harness.Factory.Signals.ProofByCall[2] = Fail();
        await harness.RunAsync("run", "task", "--require", "prove");
        var runId = harness.PrintedRunId();
        var report = harness.Out.ToString();

        var status = await StatusAsync(harness, runId);

        foreach (var text in new[] { report, status })
        {
            Assert.Contains("Proof: FAIL (the findings stand)", text);
            Assert.DoesNotContain("repairs the failed claims", text);
            Assert.DoesNotContain("has not answered", text);
            Assert.DoesNotContain("due now", text);
        }

        Assert.Contains($"'aw abort {runId}' is what it can still be told", status);
        Assert.DoesNotContain($"aw continue {runId}", status);
    }

    [Fact]
    public async Task A_fail_disputed_on_an_unchanged_candidate_and_then_passed_completes_the_run()
    {
        var harness = NewHarness(maxTurns: 5);
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Fail();
        harness.Factory.Signals.ProofByCall[2] = Pass();

        Assert.Equal(0, await harness.RunAsync("run", "task", "--require", "prove"));

        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Equal([ProofVerdict.Fail, ProofVerdict.Pass], task.Proofs.Select(p => p.Verdict).ToArray());
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
    }

    // ---- an agent-requested proof ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_agent_contract_with_no_selected_prover_exits_27_and_says_how_to_bind_a_prover()
    {
        var harness = NewHarness(prover: null);
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();

        var exit = await harness.RunAsync("run", "task");

        var output = harness.Out.ToString();
        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Equal(27, exit);
        Assert.Contains("BLOCKED - PROVER NOT BOUND", output);
        Assert.Contains("--role prover", output, StringComparison.Ordinal);
        Assert.Single(harness.Factory.Runtime.StartRequests);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", task.Id.ToString()));
        Assert.Contains("PROVE: REQUIRED (requested by the agent", harness.Out.ToString());
        Assert.Contains("Prover: NOT BOUND", harness.Out.ToString());   // no prover was started, least of all with the working agent's profile
    }

    [Fact]
    public async Task An_agent_contract_with_a_selected_prover_is_additive_and_proved_before_completion()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Signals.ProofByCall[1] = Pass();

        var exit = await harness.RunAsync("run", "task");

        Assert.Equal(0, exit);
        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.False(task.ProveRequired);
        Assert.True(task.ProveEscalated);
        Assert.Single(task.Proofs);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", task.Id.ToString()));
        Assert.Contains("requested by the agent", harness.Out.ToString());
    }

    // ---- aw show ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Show_prints_the_explicit_prover_binding_and_says_when_there_is_none()
    {
        var bound = NewHarness();
        using var _ = bound;
        var none = NewHarness(prover: null);
        using var __ = none;

        Assert.Equal(0, await bound.RunAsync("show"));
        Assert.Equal(0, await none.RunAsync("show"));

        Assert.Contains("  Prover: claude-default", bound.Out.ToString());
        Assert.Contains("a selection starts no session", bound.Out.ToString());
        Assert.Contains("  Prover: none", none.Out.ToString());
        Assert.Contains("--require prove needs --prover-profile", none.Out.ToString());
    }

    // ---- no PROVE: nothing changes --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_run_without_the_requirement_is_unchanged_one_session_no_prover_no_proof_section()
    {
        var harness = NewHarness();   // a prover is selected, but nothing required a proof
        using var _ = harness;

        var exit = await harness.RunAsync("run", "task");

        var output = harness.Out.ToString();
        Assert.Equal(0, exit);
        Assert.Contains("COMPLETED", output);
        Assert.DoesNotContain("Proof:", output);
        Assert.DoesNotContain("Prover:", output);
        Assert.DoesNotContain("PROVE", output);
        Assert.Single(harness.Factory.Runtime.StartRequests);
        Assert.Empty(harness.Factory.Runtime.ProverPrompts);
        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Empty(task.Proofs);
        Assert.False(task.IsProveRequired);
    }

    // ---- recovery -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_prover_that_failed_before_submitting_is_recovered_by_continue_with_a_fresh_prover_and_without_repeating_the_work()
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Runtime.ProverTurn = (_, _, _) => throw new InvalidOperationException("the prover pane crashed");

        var exit = await harness.RunAsync("run", "task", "--require", "prove");

        Assert.NotEqual(0, exit);
        var runId = harness.PrintedRunId();
        var stranded = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Blocked, stranded.WorkflowState);
        Assert.Empty(stranded.Proofs);
        Assert.Single(stranded.ProofContracts);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains("aw continue", harness.Out.ToString());

        harness.Factory.Runtime.ProverTurn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);
        harness.Factory.Signals.ProofByCall[1] = Pass();
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));

        var recovered = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Completed, recovered.WorkflowState);
        Assert.Single(recovered.Proofs);
        Assert.Single(recovered.ProofContracts);                                                           // the contract is not asked for again
        Assert.Equal(stranded.ImplementationRevisions.Length, recovered.ImplementationRevisions.Length);   // nothing re-implemented or duplicated
        Assert.Equal(stranded.Verifications.Length, recovered.Verifications.Length);                       // and nothing re-verified
        Assert.Equal(2, harness.Factory.Runtime.Prompts.Count);                                            // the working agent was not involved again
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task continue_never_takes_a_changed_workspace_as_the_candidate_of_a_due_proof(bool baselineLost)
    {
        var harness = NewHarness();
        using var _ = harness;
        harness.Factory.Signals!.ProveRequestByTurn[1] = Contract();
        harness.Factory.Runtime.ProverTurn = (_, _, _) => throw new InvalidOperationException("the prover pane crashed");
        await harness.RunAsync("run", "task", "--require", "prove");
        var runId = harness.PrintedRunId();
        var stranded = await LoadAsync(harness, runId);
        var feature = Path.Combine(harness.Workspace, "src", "Feature.txt");
        var verified = File.ReadAllText(feature);
        File.WriteAllText(feature, verified + "changed after it was verified\n");

        if (baselineLost)
            File.Delete(Assert.Single(Directory.EnumerateFiles(harness.Home, ContinuationBaselineStore.FileName, SearchOption.AllDirectories)));

        harness.Factory.Runtime.ProverTurn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);
        harness.Factory.Signals.ProofByCall[1] = Pass();
        harness.ResetOutput();

        var exit = await harness.RunAsync("continue", runId.ToString());

        Assert.NotEqual(0, exit);
        Assert.Contains(baselineLost ? "the workspace is not the verified candidate" : "candidate_changed", harness.Out.ToString() + harness.Error.ToString());
        var refused = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Blocked, refused.WorkflowState);
        Assert.Empty(refused.Proofs);
        Assert.Single(harness.Factory.Runtime.ProverPrompts);

        File.WriteAllText(feature, verified);
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));

        var recovered = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Completed, recovered.WorkflowState);
        Assert.Single(recovered.Proofs);
        Assert.Equal(stranded.Verifications.Length, recovered.Verifications.Length);
    }
}
