using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Evidence;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Events;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Reviews;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// M8 at the controller: once the work verified (and, when required, was reviewed and passed), a fresh non-implementing prover conversation judges the working agent's Proof Contract
/// claim by claim and submits one structured proof. A current PASS lets the task complete (or open ACCEPT); FAIL or INCONCLUSIVE resume the ORIGINAL working agent with the
/// delta only, then verification, REVIEW first when required, and a NEW fresh prover. The prover may run commands, may not change the candidate, is never the working agent or the reviewer, never receives a
/// transcript, and a stale proof never completes anything.
/// </summary>
public sealed class ProofRunnerTests
{
    private const string ProverProfileName = "claude-prover";
    private const string ReviewerProfileName = "claude-reviewer";

    private static AgentProveRequestSignal Contract(string rationale = "The rename must keep every caller compiling.", params AgentProofClaim[] claims)
        => new(rationale, claims.Length == 0 ? [Claim()] : claims);

    private static AgentProofClaim Claim(string id = "c1", string requires = "tests")
        => new(id, "No caller of GetMeal() is left behind.", [new AgentProofEvidenceRequirement("verification", requires)], "Every reference compiles and the suite passes.");

    private static AgentProofClaimResult Result(string id = "c1", string verdict = "pass", string summary = "Established.", params string[] evidence)
        => new(id, verdict, evidence.Length == 0 ? ["verification:tests"] : evidence, summary);

    private static AgentProofSubmission Pass(string summary = "Every claim holds.", params AgentProofClaimResult[] results)
        => new(summary, results.Length == 0 ? [Result()] : results);

    private static AgentProofSubmission Fail(string summary = "A caller still uses the old name.")
        => new(summary, [Result("c1", "fail", "src/Other.cs still calls GetMeal().", "verification:tests")]);

    private sealed class Rig
    {
        public required DirectHarness H { get; init; }

        public required FakeConversationRuntime Conversations { get; init; }

        public required InMemoryConversationStore Store { get; init; }

        public FakeSignals Signals { get; } = new();

        public FakeBaselineSink Baselines { get; } = new();

        /// <summary>What the runtime observes of the agents' commands; null when it observes none.</summary>
        public IExecutionEvidenceSource? Evidence { get; set; }

        public DirectPathRunner Runner()
            => new(H.Service, H.Runtime, H.Workspace, H.Verifier, options: null, Evidence, new AgentConversationSupport(Conversations, Store), new AgentClarificationSupport(Signals, Baselines, H.Snapshots, H.UnjudgedTurns), guard: H.Runtime, taskContext: H.TaskContext);

        public Task<DirectRunResult> RunAsync(int maxTurns = 5, Profile? prover = null)
            => Runner().RunAsync(Fixture.TaskOne, Definition(maxTurns, prover));

        public DirectTaskDefinition Definition(int maxTurns = 5, Profile? prover = null)
            => H.Definition(maxTurns) with { Prover = Fixture.Configured(prover) };

        public async Task<WorkflowTask> LoadAsync() => (await H.Service.LoadAsync(Fixture.TaskOne)).Task;

        public int Events<T>() where T : DomainEvent => H.Store.History(Fixture.TaskOne).Count(e => e.Payload is T);

        public IEnumerable<AgentSessionRequest> ProverStarts => H.Runtime.Starts.Where(s => s.Purpose == AgentSessionPurpose.Prove);

        public IEnumerable<AgentSessionRequest> ReviewerStarts => H.Runtime.Starts.Where(s => s.Purpose == AgentSessionPurpose.Review);

        public IEnumerable<AgentSessionRequest> WorkingAgentStarts => H.Runtime.Starts.Where(s => s.Purpose is not (AgentSessionPurpose.Review or AgentSessionPurpose.Prove));

        public IEnumerable<string> PromptsOf(AgentSessionId session) => H.Runtime.Sends.Where(s => s.Session == session).Select(s => s.Prompt);

        public string ProverPrompt(int round) => H.Runtime.Sends.Where(s => s.Prompt.StartsWith("You are the independent PROVER", StringComparison.Ordinal)).ElementAt(round - 1).Prompt;
    }

    private static async Task<Rig> NewRigAsync(
        bool prove = true,
        string? proverProfile = ProverProfileName,
        AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired,
        bool review = false,
        string? reviewerProfile = null,
        bool howRequired = false)
    {
        var h = await DirectHarness.CreateAsync(
            acceptance: acceptance, howRequired: howRequired, reviewRequired: review, reviewerProfile: reviewerProfile, proveRequired: prove, proverProfile: proverProfile);
        var rig = new Rig { H = h, Conversations = new FakeConversationRuntime(h.Runtime), Store = new InMemoryConversationStore() };
        rig.Baselines.Observe(h);
        return rig;
    }

    // ---- sequencing and completion -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_passing_proof_of_the_verified_implementation_completes_the_task_without_rerunning_the_checks()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        var proof = Assert.Single(task.Proofs);
        Assert.Equal(ProofVerdict.Pass, proof.Verdict);
        Assert.Equal(ProofStatus.PassedCurrent, task.ProofStatus);
        Assert.Equal(task.CurrentVerification!.Id, proof.VerificationRunId);
        Assert.Equal(task.CurrentImplementationRevisionId, proof.ImplementationRevisionId);
        Assert.Equal(task.CurrentProofContract!.ContentHash, proof.ContractHash);
        Assert.Equal(1, rig.Events<ProofContractRecorded>());
        Assert.Equal(1, rig.Events<ProofRecorded>());
        Assert.Single(rig.H.Verifier.Ran);          // the controller verified once; the prover cost no second full run
        Assert.False(proof.ConfiguredCheckRerun);
    }

    [Fact]
    public async Task With_human_acceptance_a_passing_proof_opens_the_ACCEPT_gate_and_is_not_the_acceptance()
    {
        var rig = await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.AwaitingHuman, task.WorkflowState);
        Assert.Equal(GateType.Accept, task.PendingGate!.Type);
        Assert.True(task.HasCurrentProofPass);
    }

    [Fact]
    public async Task A_task_that_does_not_require_PROVE_runs_exactly_as_before_with_one_session_and_no_prover()
    {
        var rig = await NewRigAsync(prove: false, proverProfile: null);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Single(rig.H.Runtime.Starts);
        Assert.Empty(rig.ProverStarts);
        var task = await rig.LoadAsync();
        Assert.Empty(task.Proofs);
        Assert.Empty(task.ProofContracts);
        Assert.Equal(0, rig.Events<ProofRecorded>());
        Assert.Empty(rig.Signals.ProofCalls);
    }

    [Fact]
    public async Task Required_PROVE_implies_neither_review_nor_a_human_gate_and_runs_after_verification()
    {
        var rig = await NewRigAsync();
        // the contract turn; then verification fails once, is repaired, and the result is proved
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.LeavesUnfinished(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.False(task.IsReviewRequired);
        Assert.Empty(task.Reviews);
        Assert.Empty(rig.ReviewerStarts);
        Assert.Equal(2, rig.H.Verifier.Ran.Count);
        Assert.Single(rig.ProverStarts);
        var order = rig.H.Runtime.Sends.Select(s => s.Session).ToList();
        Assert.Equal(new AgentSessionId("session-2"), order[^1]);   // the prover is last: it only ever saw the passing verification
    }

    // ---- prover binding ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_a_prover_binding_the_run_stops_unproved_and_neither_the_working_profile_nor_the_reviewers_is_ever_used()
    {
        var rig = await NewRigAsync(proverProfile: null, review: true, reviewerProfile: ReviewerProfileName);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseReview(1, new AgentReviewSubmission("PASS", "Fine.", [], null));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ProverUnbound, result.Status);
        Assert.Contains("prover_unbound", result.Reason);
        Assert.Contains("'aw bind'", result.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.ProverStarts);                          // the reviewer's profile was not borrowed
        var task = await rig.LoadAsync();
        Assert.False(task.RoleBindings.ContainsKey(WellKnownRoles.Prover));
        Assert.Empty(task.Proofs);
        Assert.NotEqual(WorkflowState.Completed, task.WorkflowState);
        Assert.True(task.IsProveRequired);
    }

    [Fact]
    public async Task The_projects_configured_prover_profile_is_bound_when_the_proof_is_first_needed()
    {
        var rig = await NewRigAsync(proverProfile: null);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync(prover: Fixture.Profile(ProverProfileName, "repository_tools"));

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var binding = (await rig.LoadAsync()).RoleBindings[WellKnownRoles.Prover];
        Assert.Equal(new ProfileId(ProverProfileName), binding.Profile.Id);
        Assert.Equal(new ProfileId(ProverProfileName), Assert.Single(rig.ProverStarts).Profile);
    }

    [Fact]
    public async Task The_prover_is_a_new_conversation_started_for_PROVE_and_the_working_agents_is_never_resumed_for_it()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass());

        await rig.RunAsync();

        Assert.Equal(2, rig.H.Runtime.Starts.Count);
        Assert.Equal(AgentSessionPurpose.Prove, rig.H.Runtime.Starts[1].Purpose);
        Assert.Empty(rig.Conversations.Resumes);
        var proof = Assert.Single((await rig.LoadAsync()).Proofs);
        Assert.NotEqual(proof.WorkingAgentSession, proof.ProverSession);
        Assert.Contains(new AgentSessionId("session-2"), rig.H.Runtime.Stops);
    }

    // ---- the contract --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_missing_contract_gets_exactly_one_reminder_in_the_working_agents_session_and_then_blocks_with_nothing_implemented()
    {
        var rig = await NewRigAsync();

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ProofContractMissing, result.Status);
        Assert.Contains("proof_contract_missing", result.Reason);
        var task = await rig.LoadAsync();
        Assert.True(ProofUnresolvedBlock.IsBlockedBy(task));
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Empty(task.ProofContracts);
        Assert.Empty(rig.ProverStarts);
        var prompts = rig.PromptsOf(new AgentSessionId("session-1")).ToList();
        Assert.Equal(2, prompts.Count);                                              // the task, and one reminder
        Assert.Contains("Proof Contract", prompts[1]);
        Assert.Equal([true, true], rig.H.Runtime.LockedSends);                       // neither turn could have changed anything
        Assert.Empty(task.ImplementationRevisions);
        Assert.Empty(rig.H.Verifier.Ran);
    }

    [Fact]
    public async Task A_locked_turn_that_changed_the_project_anyway_stops_the_run_and_nothing_is_recorded_or_reverted()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames());          // an enforcement that failed: the edit happened although the session was locked
        rig.Signals.RaiseProveRequest(1, Contract());    // submitting the contract in the same turn does not legitimize it

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ProofContractMissing, result.Status);
        Assert.StartsWith("work_before_proof_contract", result.Reason, StringComparison.Ordinal);
        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.Empty(task.ImplementationRevisions);
        Assert.Empty(rig.H.Verifier.Ran);
        Assert.Empty(rig.ProverStarts);
        Assert.Contains("GetFood", rig.H.Workspace.Files["src/Greeting.cs"]);
    }

    [Fact]
    public async Task The_working_agent_is_locked_until_the_contract_is_bound_and_then_told_to_go_on()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync(maxTurns: 1);    // the contract turn does not use up the work's only turn

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Equal([true, false, false], rig.H.Runtime.LockedSends);
        var prompts = rig.PromptsOf(new AgentSessionId("session-1")).ToList();
        Assert.Equal(2, prompts.Count);
        Assert.Contains("Proof Contract is recorded", prompts[1]);
        var events = rig.H.Store.History(Fixture.TaskOne).Select(e => e.Payload).ToList();
        Assert.True(events.FindIndex(e => e is ProofContractRecorded) < events.FindIndex(e => e is ImplementationRevisionRecorded));
    }

    [Fact]
    public async Task A_runtime_that_cannot_lock_a_session_is_refused_before_anything_starts()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Guards = false;

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Rejected, result.Status);
        Assert.StartsWith("proof_contract_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.H.Runtime.Starts);
    }

    [Fact]
    public async Task A_contract_written_in_answer_to_the_reminder_is_recorded_and_the_task_goes_on_to_be_proved()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(2, Contract());     // turn 1 wrote none; the reminder turn writes it
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.Single(task.ProofContracts);
        Assert.Equal(2, task.CurrentProofContract!.Turn);   // written in the reminder turn
        Assert.Single(task.Proofs);
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
    }

    [Fact]
    public async Task A_malformed_contract_is_recorded_as_nothing_and_its_problem_is_what_the_reminder_reports()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract(claims: new AgentProofClaim("c1", "A claim.", [new AgentProofEvidenceRequirement("transcript", "everything")], "It holds.")));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ProofContractMissing, result.Status);
        Assert.Empty((await rig.LoadAsync()).ProofContracts);
        Assert.Contains(result.Notes, n => n.Contains("malformed Proof Contract"));
        Assert.Equal(0, rig.Events<ProofContractRecorded>());
    }

    [Fact]
    public async Task Two_contracts_in_one_turn_are_ambiguous_and_neither_is_recorded()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract(), Contract("A different rationale."));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ProofContractMissing, result.Status);
        Assert.Empty((await rig.LoadAsync()).ProofContracts);
        Assert.Contains(result.Notes, n => n.Contains("2 Proof Contracts in one turn"));
    }

    [Fact]
    public async Task A_second_contract_for_the_same_semantic_revision_is_never_recorded()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProveRequest(2, Contract("A rewritten contract."));
        rig.Signals.RaiseProof(1, Fail());
        rig.Signals.RaiseProof(2, Pass());

        await rig.RunAsync();

        var task = await rig.LoadAsync();
        Assert.Single(task.ProofContracts);
        Assert.Equal("The rename must keep every caller compiling.", task.CurrentProofContract!.Rationale);
        Assert.Equal(1, rig.Events<ProofContractRecorded>());
    }

    [Fact]
    public async Task A_contract_that_requires_a_review_when_none_is_required_is_refused_and_the_reminder_says_why()
    {
        var rig = await NewRigAsync();   // PROVE required, REVIEW not
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract(claims: new AgentProofClaim("c1", "A claim.", [new AgentProofEvidenceRequirement("review", "current-pass")], "It holds.")));
        rig.Signals.RaiseProveRequest(2, Contract());   // the reminder turn writes a satisfiable one
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var reminder = rig.PromptsOf(new AgentSessionId("session-1")).ElementAt(1);
        Assert.Contains("no independent review is required", reminder);
        Assert.Equal(1, rig.Events<ProofContractRecorded>());
    }

    [Fact]
    public async Task A_contract_that_requires_a_verification_the_project_did_not_configure_is_refused_naming_the_configured_checks()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract(claims: new AgentProofClaim("c1", "A claim.", [new AgentProofEvidenceRequirement("verification", "lint")], "It holds.")));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ProofContractMissing, result.Status);
        Assert.Empty((await rig.LoadAsync()).ProofContracts);
        Assert.Contains("verification:lint", rig.PromptsOf(new AgentSessionId("session-1")).ElementAt(1));
        Assert.Contains("configured: tests", rig.PromptsOf(new AgentSessionId("session-1")).ElementAt(1));
    }

    [Fact]
    public async Task A_contract_may_require_the_review_when_a_review_is_required()
    {
        var rig = await NewRigAsync(review: true, reviewerProfile: ReviewerProfileName);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract(claims: new AgentProofClaim("c1", "A claim.", [new AgentProofEvidenceRequirement("review", "current-pass")], "It holds.")));
        rig.Signals.RaiseReview(1, new AgentReviewSubmission("PASS", "Reviewed.", [], null));
        rig.Signals.RaiseProof(1, Pass(results: Result("c1", "pass", "Established by the review.", "review:current-pass")));

        var result = await rig.RunAsync();

        Assert.Single((await rig.LoadAsync()).ProofContracts);   // recorded: the review is required, so the requirement is satisfiable
        Assert.NotEqual(DirectRunStatus.ProofContractMissing, result.Status);
    }

    [Fact]
    public async Task The_working_agent_is_told_which_checks_exist_and_whether_a_review_can_be_cited()
    {
        var plain = await NewRigAsync();
        plain.H.Runtime.Enqueue(plain.H.Renames());
        plain.Signals.RaiseProveRequest(1, Contract());
        plain.Signals.RaiseProof(1, Pass());
        await plain.RunAsync();

        var withReview = await NewRigAsync(review: true, reviewerProfile: ReviewerProfileName);
        withReview.H.Runtime.Enqueue(withReview.H.Renames());
        withReview.Signals.RaiseProveRequest(1, Contract());
        await withReview.RunAsync();

        var first = plain.PromptsOf(new AgentSessionId("session-1")).First();
        Assert.Contains("the configured checks are `tests`", first);
        Assert.Contains("Do NOT use `review:current-pass`", first);

        var reviewed = withReview.PromptsOf(new AgentSessionId("session-1")).First();
        Assert.Contains("the configured checks are `tests`", reviewed);
        Assert.DoesNotContain("Do NOT use `review:current-pass`", reviewed);
        Assert.Contains("this task requires an independent review", reviewed);
    }

    // ---- dynamic request -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_agent_contract_on_a_task_that_did_not_require_PROVE_adds_the_requirement_and_the_proof_runs()
    {
        var rig = await NewRigAsync(prove: false);
        rig.H.Runtime.Enqueue(rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.True(task.ProveEscalated);
        Assert.False(task.ProveRequired);
        Assert.True(task.IsProveRequired);
        Assert.Single(task.Proofs);
        Assert.Single(task.SemanticRevisions);   // additive: no semantic revision
    }

    [Fact]
    public async Task A_dynamic_contract_with_no_prover_binding_stops_safely_and_preserves_the_work()
    {
        var rig = await NewRigAsync(prove: false, proverProfile: null);
        rig.H.Runtime.Enqueue(rig.H.Renames());
        rig.Signals.RaiseProveRequest(1, Contract());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ProverUnbound, result.Status);
        var task = await rig.LoadAsync();
        Assert.True(task.IsProveRequired);
        Assert.NotEqual(WorkflowState.Completed, task.WorkflowState);
        Assert.Single(rig.H.Runtime.Starts);
        Assert.Contains("GetFood", rig.H.Workspace.Files["src/Greeting.cs"]);
        Assert.Contains("'aw bind'", result.Reason, StringComparison.Ordinal);
    }

    // ---- what the prover is given --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_prover_context_is_the_deterministic_packet_and_never_the_working_agents_transcript()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass());

        await rig.RunAsync();

        var packet = rig.ProverPrompt(1);
        var workingAgentPrompt = rig.PromptsOf(new AgentSessionId("session-1")).First();

        Assert.Contains(DirectHarness.Intent, packet);
        Assert.Contains("Semantic revision 1", packet);
        Assert.Contains("Claim c1:", packet);
        Assert.Contains("requires: verification:tests", packet);
        Assert.Contains("Implementation revision:", packet);
        Assert.Contains("tests:", packet);                                  // the verification the controller already holds
        Assert.Contains("Do NOT run the configured checks again", packet);
        Assert.Contains("src/Greeting.cs", packet);                         // the files changed
        Assert.Contains(AgentProofSubmission.ToolName, packet);
        Assert.Contains("you must not change it", packet);
        Assert.DoesNotContain("Your assignment now: implement", packet);     // the working agent's own working prompt
        Assert.DoesNotContain(workingAgentPrompt, packet);
        Assert.DoesNotContain("Done.", packet);
    }

    // ---- proofs --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_structured_FAIL_is_recorded_with_its_claims_provenance_and_a_derived_verdict()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Fail());
        rig.Signals.RaiseProof(2, Pass());

        await rig.RunAsync();

        var first = (await rig.LoadAsync()).Proofs[0];
        Assert.Equal(ProofVerdict.Fail, first.Verdict);                      // derived from the claim verdicts, never submitted
        var claim = Assert.Single(first.Report.Claims);
        Assert.Equal(ProofVerdict.Fail, claim.Verdict);
        Assert.Equal("src/Other.cs still calls GetMeal().", claim.Summary);
        Assert.Equal(new ProfileId(ProverProfileName), first.ProverProfile);
        Assert.Equal(1, first.Round);
        Assert.Equal(first.Report.ContentHash, first.ReportHash);
    }

    [Theory]
    [InlineData("maybe", "verification:tests")]        // unknown verdict
    [InlineData("pass", "command:zero")]               // a malformed evidence reference
    [InlineData("pass", "file:/etc/passwd")]           // outside the closed vocabulary
    public async Task A_malformed_proof_is_rejected_and_nothing_is_recorded(string verdict, string evidence)
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, new AgentProofSubmission("Judged.", [new AgentProofClaimResult("c1", verdict, [evidence], "x")]));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("proof_report_invalid", result.Reason, StringComparison.Ordinal);
        Assert.Empty((await rig.LoadAsync()).Proofs);
        Assert.Equal(0, rig.Events<ProofRecorded>());
    }

    [Fact]
    public async Task A_proof_that_does_not_judge_every_claim_or_judges_an_unknown_one_is_refused_after_one_correction()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract(claims: [Claim("c1"), Claim("c2")]));
        rig.Signals.RaiseProof(1, Pass(results: Result("c1")));            // c2 missing
        rig.Signals.RaiseProof(2, Pass(results: [Result("c1"), Result("c9")]));   // an unknown claim

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("proof_report_invalid", result.Reason, StringComparison.Ordinal);
        Assert.Empty((await rig.LoadAsync()).Proofs);
        Assert.Equal(2, rig.PromptsOf(new AgentSessionId("session-2")).Count());   // the packet and one correction, nothing else
    }

    [Fact]
    public async Task A_PASS_that_cites_no_evidence_for_a_required_verification_is_refused()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        var uncited = new AgentProofSubmission("Judged.", [new AgentProofClaimResult("c1", "pass", [], "Looks right.")]);
        rig.Signals.RaiseProof(1, uncited);
        rig.Signals.RaiseProof(2, uncited);

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.Empty((await rig.LoadAsync()).Proofs);
        Assert.NotEqual(WorkflowState.Completed, (await rig.LoadAsync()).WorkflowState);
    }

    [Fact]
    public async Task A_refused_proof_corrected_in_the_same_prover_session_is_recorded_exactly_once()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, new AgentProofSubmission("Judged.", [new AgentProofClaimResult("c1", "pass", [], "Looks right.")]));   // refused: cites nothing
        rig.Signals.RaiseProof(2, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var proof = Assert.Single((await rig.LoadAsync()).Proofs);
        Assert.Equal(ProofVerdict.Pass, proof.Verdict);
        Assert.Equal(1, rig.Events<ProofRecorded>());
        Assert.Single(rig.ProverStarts);
        Assert.Equal(2, rig.PromptsOf(new AgentSessionId("session-2")).Count());   // the packet and the one correction, in the same conversation
    }

    [Fact]
    public async Task A_refused_proof_followed_by_no_correction_is_reported_as_a_refused_proof_not_as_no_proof()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, new AgentProofSubmission("Judged.", [new AgentProofClaimResult("c1", "pass", [], "Looks right.")]));   // refused; the correction turn submits nothing

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("proof_correction_not_submitted", result.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("without submitting a proof", result.Reason, StringComparison.Ordinal);
        Assert.Empty((await rig.LoadAsync()).Proofs);
        Assert.Equal(0, rig.Events<ProofRecorded>());
        Assert.Equal(2, rig.PromptsOf(new AgentSessionId("session-2")).Count());   // bounded: one correction, never a third turn
    }

    [Fact]
    public async Task Two_proofs_in_one_turn_are_a_conflict_and_neither_is_recorded()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass(), Fail());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("proof_conflict", result.Reason, StringComparison.Ordinal);
        Assert.Empty((await rig.LoadAsync()).Proofs);
    }

    [Fact]
    public async Task A_prover_that_never_submits_gets_one_reminder_in_its_own_session_and_then_fails_with_nothing_recorded()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("proof_not_submitted", result.Reason, StringComparison.Ordinal);
        Assert.Equal(2, rig.PromptsOf(new AgentSessionId("session-2")).Count());
        Assert.Empty((await rig.LoadAsync()).Proofs);
    }

    // ---- the candidate ---------------------------------------------------------------------------------------------------------------

    /// <summary>Observes the same commands of every session it is asked about, and nothing of what they changed.</summary>
    private const string GreetingCommand = "node verify.js";

    private static readonly string GreetingEvidence = $"command:{ObservedCommands.IdOf(0)}";

    private static AgentProveRequestSignal GreetingContract()
        => Contract(claims: new AgentProofClaim("c1", "The program greets.", [new AgentProofEvidenceRequirement("observation", "the program's greeting")], "Running it prints the greeting."));

    private static AgentProofSubmission Cites(string verdict, string evidence) => new("Judged.", [new AgentProofClaimResult("c1", verdict, [evidence], "It printed the greeting.")]);

    /// <summary>A run whose prover's commands are observed and stamped with the candidate its own session was given.</summary>
    private async Task<Rig> ObservingRigAsync(params string[] commands)
    {
        var rig = await NewRigAsync();
        rig.Evidence = new ObservedCommands(commands) { Candidate = () => rig.ProverStarts.Last().EvidenceCandidate };
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, GreetingContract());

        return rig;
    }

    [Fact]
    public async Task A_prover_that_ran_a_command_and_left_the_candidate_alone_has_its_observation_recorded_with_that_command()
    {
        var rig = await ObservingRigAsync(GreetingCommand, "git status");
        rig.Signals.RaiseProof(1, Cites("pass", GreetingEvidence));

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.Completed, result.Reason);
        var task = await rig.LoadAsync();
        var proof = Assert.Single(task.Proofs);
        Assert.Equal(ProofVerdict.Pass, proof.Verdict);
        Assert.Equal([GreetingCommand, "git status"], proof.ProverCommands.ToArray());
        var cited = Assert.Single(proof.Observations);                     // only what a claim cites is kept
        Assert.Equal(GreetingEvidence, cited.Reference.ToString());
        Assert.Equal(GreetingCommand, cited.Subject);
        Assert.Equal("hello", cited.Content);
        Assert.Equal(proof.ImplementationRevisionId, cited.ImplementationRevisionId);
        Assert.Equal(proof.ImplementationRevisionId.ToString(), Assert.Single(rig.ProverStarts).EvidenceCandidate);
    }

    [Theory]
    [InlineData("command:1")]                        // a count is not a reference
    [InlineData("command:ev-0000000000ff")]          // never recorded
    [InlineData("file:ev-000000000001")]             // recorded, but it is not a file
    public async Task A_proof_cannot_cite_anything_but_an_observation_its_session_recorded(string evidence)
    {
        var rig = await ObservingRigAsync(GreetingCommand);
        rig.Signals.RaiseProof(1, Cites("pass", evidence));
        rig.Signals.RaiseProof(2, Cites("pass", evidence));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.Empty((await rig.LoadAsync()).Proofs);
    }

    [Fact]
    public async Task A_refused_citation_is_answered_with_the_references_the_session_recorded_and_can_be_corrected()
    {
        var rig = await ObservingRigAsync(GreetingCommand);
        rig.Signals.RaiseProof(1, Cites("pass", "command:ev-0000000000ff"));
        rig.Signals.RaiseProof(2, Cites("pass", GreetingEvidence));

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.Completed, result.Reason);
        var correction = rig.PromptsOf(new AgentSessionId("session-2")).Last();
        Assert.Contains($"{GreetingEvidence}: {GreetingCommand}", correction, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("another candidate")]
    [InlineData("no candidate")]
    [InlineData("untrustworthy record")]
    public async Task An_observation_that_is_not_trusted_evidence_of_this_candidate_cannot_be_cited(string why)
    {
        var rig = await ObservingRigAsync(GreetingCommand);
        var other = Guid.NewGuid().ToString();
        rig.Evidence = new ObservedCommands(GreetingCommand)
        {
            Candidate = why switch { "another candidate" => () => other, "no candidate" => () => null, _ => () => rig.ProverStarts.Last().EvidenceCandidate },
            Problem = why == "untrustworthy record" ? "a hook record is missing" : null,
        };
        rig.Signals.RaiseProof(1, Cites("pass", GreetingEvidence));
        rig.Signals.RaiseProof(2, Cites("pass", GreetingEvidence));

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.Empty((await rig.LoadAsync()).Proofs);
    }

    [Fact]
    public async Task Nothing_a_later_session_is_given_carries_a_provers_observations_or_their_references()
    {
        var rig = await ObservingRigAsync(GreetingCommand);
        rig.Signals.RaiseProof(1, Cites("pass", GreetingEvidence));
        await rig.RunAsync();

        var task = await rig.LoadAsync();
        var full = TaskReadModelProjector.ProofRound(task, task.Proofs[0]);
        var handedOn = WorkContextProjection.Work(task, rig.Definition()).Proof!;

        Assert.Equal(GreetingEvidence, $"command:{Assert.Single(full.Observations).Id}");
        Assert.Empty(handedOn.Observations);
        Assert.Empty(handedOn.ProverCommands);
        Assert.DoesNotContain(handedOn.Claims.SelectMany(c => c.Evidence), e => e.Kind == ProofEvidenceRefKind.Command);
    }

    [Fact]
    public async Task A_proof_cannot_pass_by_citing_a_command_that_was_never_observed()
    {
        var rig = await ObservingRigAsync();
        rig.Signals.RaiseProof(1, Cites("pass", GreetingEvidence));

        var result = await rig.RunAsync();

        Assert.NotEqual(DirectRunStatus.Completed, result.Status);
        Assert.Empty((await rig.LoadAsync()).Proofs);
    }

    [Theory]
    [InlineData("no proof")]
    [InlineData("invalid report")]
    [InlineData("failed turn")]
    [InlineData("runtime failure")]
    [InlineData("unanswerable wait")]
    [InlineData("written while stopping")]
    public async Task A_candidate_the_prover_changed_blocks_the_run_however_its_turn_ended_and_is_never_taken_over_by_a_retry(string ending)
    {
        var rig = await NewRigAsync();
        void Mutate() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// the prover fixed it";
        var prover = ending switch
        {
            "failed turn" => new TurnScript(Mutate, new AgentTurnOutcome(AgentTurnStatus.Error, "the agent failed")),
            "runtime failure" => new TurnScript(Mutate, WhileWorking: () => throw new AgentRuntimeException("the prover pane crashed")),
            "unanswerable wait" => new TurnScript(Observed: [AgentTurnOutcome.AwaitingHuman(new AgentInteraction(AgentInteractionKind.Permission, "approve a command", new NativeAttachTarget("host-session", "terminal-1")))]),
            "written while stopping" => new TurnScript(),
            _ => new TurnScript(Mutate),
        };
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), prover);
        rig.Signals.RaiseProveRequest(1, Contract());
        var proverSession = new AgentSessionId("session-2");

        if (ending == "unanswerable wait")
        {
            rig.H.Runtime.OnWait = _ =>
            {
                if (rig.H.Runtime.Starts[^1].Purpose == AgentSessionPurpose.Prove)
                    Mutate();

                return Task.CompletedTask;
            };
        }

        if (ending == "invalid report")
        {
            var uncited = new AgentProofSubmission("Judged.", [new AgentProofClaimResult("c1", "pass", [], "Looks right.")]);
            rig.Signals.RaiseProof(1, uncited);
            rig.Signals.RaiseProof(2, uncited);
        }

        if (ending == "written while stopping")
        {
            rig.Signals.RaiseProof(1, Pass());
            rig.H.Runtime.OnStop = () =>
            {
                if (rig.H.Runtime.Stops[^1] == proverSession)
                    Mutate();

                return Task.CompletedTask;
            };
        }

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.ProverModifiedWorkspace, result.Reason);
        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.True(ProverWorkspaceBlock.IsBlockedBy(task));
        Assert.Null(RecoverableContinuation.Find(task));
        Assert.Empty(task.Proofs);
        Assert.Single(task.ImplementationRevisions);
        Assert.Single(rig.H.Verifier.Ran);
        Assert.Contains(proverSession, rig.H.Runtime.Stops);
        Assert.Contains("the prover fixed it", rig.H.Workspace.Files["src/Greeting.cs"]);
    }

    [Fact]
    public async Task A_candidate_changed_while_a_proof_is_due_is_neither_judged_nor_adopted_and_is_judged_once_restored()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        var failures = 0;
        rig.H.Runtime.OnWait = _ =>
        {
            if (rig.H.Runtime.Starts.Count == 2 && failures++ == 0)
                throw new InvalidOperationException("the prover pane crashed");

            return Task.CompletedTask;
        };
        await rig.RunAsync();
        var stranded = await rig.LoadAsync();
        var pending = RecoverableContinuation.Find(stranded)!;
        var candidate = rig.Baselines.Saved.Last(s => s.Gate == pending.BaselineKey).Baseline;
        var verified = rig.H.Workspace.Files["src/Greeting.cs"];
        rig.H.Workspace.Files["src/Greeting.cs"] = verified + "\n// changed after it was verified";
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        var refused = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), candidate);

        Assert.True(refused.Status == DirectRunStatus.ExecutionFailure, refused.Reason);
        Assert.StartsWith("candidate_changed", refused.Reason, StringComparison.Ordinal);
        Assert.Single(rig.ProverStarts);
        var waiting = await rig.LoadAsync();
        Assert.Equal(HumanInputKind.ProvePending, RecoverableContinuation.Find(waiting)!.Kind);
        Assert.Equal(stranded.ImplementationRevisions.Length, waiting.ImplementationRevisions.Length);
        Assert.Equal(stranded.Verifications.Length, waiting.Verifications.Length);
        Assert.Empty(waiting.Proofs);

        rig.H.Workspace.Files["src/Greeting.cs"] = verified;
        rig.Signals.RaiseProof(1, Pass());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        var recovered = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), candidate);

        Assert.True(recovered.Status == DirectRunStatus.Completed, recovered.Reason);
        Assert.Single(rig.H.Verifier.Ran);
        Assert.Equal(2, rig.ProverStarts.Count());
    }

    [Fact]
    public async Task A_prover_that_changes_the_workspace_blocks_the_run_and_nothing_is_absorbed_recorded_or_reverted()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// the prover fixed it"));
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ProverModifiedWorkspace, result.Status);
        Assert.StartsWith("prover_modified_workspace", result.Reason, StringComparison.Ordinal);
        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.True(ProverWorkspaceBlock.IsBlockedBy(task));
        Assert.Empty(task.Proofs);
        Assert.Single(task.ImplementationRevisions);                                 // the prover's change is not an implementation revision
        Assert.Contains("the prover fixed it", rig.H.Workspace.Files["src/Greeting.cs"]);
        Assert.Null(RecoverableContinuation.Find(task));                             // 'aw continue' is not a generic retry
    }

    // ---- the repair loop -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("fail")]
    [InlineData("inconclusive")]
    public async Task A_proof_that_did_not_pass_resumes_the_original_working_agent_with_only_the_delta_then_a_NEW_fresh_prover_judges_the_repair(string verdict)
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(
            DirectHarness.DoesNothing(),
            rig.H.Renames(),                                                                                            // working agent turn 1
            DirectHarness.DoesNothing(),                                                                                // prover 1
            new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// the last caller is migrated"),       // working agent repairs
            DirectHarness.DoesNothing());                                                                               // prover 2
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, new AgentProofSubmission("Not established.", [Result("c1", verdict, "A caller was not checked.", "verification:tests")]));
        rig.Signals.RaiseProof(2, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();

        var workingAgent = new AgentSessionId("session-1");
        var prompts = rig.PromptsOf(workingAgent).ToList();
        Assert.Equal(3, prompts.Count);                                  // the task, the go-ahead once the contract was bound, the repair
        Assert.StartsWith("Formal PROVE did not establish every claim", prompts[2], StringComparison.Ordinal);
        Assert.Contains("A caller was not checked.", prompts[2]);
        Assert.DoesNotContain("Rename the public method", prompts[2]);   // only the delta: the task is not restated

        Assert.Equal(2, rig.ProverStarts.Count());
        Assert.Single(rig.WorkingAgentStarts);
        Assert.Equal(2, task.Proofs.Length);
        Assert.NotEqual(task.Proofs[0].ProverSession, task.Proofs[1].ProverSession);
        Assert.Equal(task.Proofs[0].WorkingAgentSession, task.Proofs[1].WorkingAgentSession);   // the original working agent throughout
        Assert.Equal(2, task.Proofs[1].Round);
        Assert.Single(task.ProofContracts);                                                   // the contract is immutable across implementation repairs
        Assert.Equal(task.Proofs[0].ContractHash, task.Proofs[1].ContractHash);
        Assert.Equal(ProofStatus.PassedCurrent, task.ProofStatus);
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
    }

    [Fact]
    public async Task A_repair_that_changes_files_is_verified_again_before_the_next_proof_and_the_first_proof_becomes_history()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(
            DirectHarness.DoesNothing(),
            rig.H.Renames(),
            DirectHarness.DoesNothing(),
            new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// the last caller is migrated"),
            DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Fail());
        rig.Signals.RaiseProof(2, Pass());

        await rig.RunAsync();

        var task = await rig.LoadAsync();
        Assert.Equal(2, task.ImplementationRevisions.Length);
        Assert.Equal(2, rig.H.Verifier.Ran.Count);
        Assert.NotEqual(task.Proofs[0].ImplementationRevisionId, task.Proofs[1].ImplementationRevisionId);
        Assert.NotEqual(task.Proofs[0].VerificationRunId, task.Proofs[1].VerificationRunId);
        Assert.False(task.IsProofCurrent(task.Proofs[0]));
        Assert.True(task.IsProofCurrent(task.Proofs[1]));
    }

    [Fact]
    public async Task The_second_prover_receives_the_previous_per_claim_results_but_never_a_transcript()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(
            DirectHarness.DoesNothing(),
            rig.H.Renames(),
            DirectHarness.DoesNothing(),
            new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// the last caller is migrated"),
            DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Fail());
        rig.Signals.RaiseProof(2, Pass());

        await rig.RunAsync();

        var first = rig.ProverPrompt(1);
        var second = rig.ProverPrompt(2);

        Assert.Contains("proof round 2", second);
        Assert.Contains("The previous proof (round 1, FAIL)", second);
        Assert.Contains("src/Other.cs still calls GetMeal().", second);
        Assert.DoesNotContain("Formal PROVE did not establish", second);   // the working agent's repair prompt
        Assert.DoesNotContain("The previous proof", first);
        Assert.NotEqual(rig.H.Runtime.Sends.First(s => s.Prompt == first).Session, rig.H.Runtime.Sends.First(s => s.Prompt == second).Session);
        Assert.Equal(1, rig.H.Runtime.Sends.Count(s => s.Prompt == first));
    }

    [Fact]
    public async Task A_proof_that_still_fails_when_the_working_agent_has_no_turn_left_is_unresolved_and_not_complete()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Fail());

        var result = await rig.RunAsync(maxTurns: 1);

        Assert.Equal(DirectRunStatus.ProofUnresolved, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(ProofStatus.Failed, task.ProofStatus);
        Assert.NotEqual(WorkflowState.Completed, task.WorkflowState);
        Assert.True(ProofUnresolvedBlock.IsBlockedBy(task));
    }

    // ---- a proof that does not pass, over a candidate nobody changes -----------------------------------------------------------------

    private static AgentProofSubmission Inconclusive(string reason = "The required observation is not possible in this environment.")
        => new("Cannot establish it.", [Result("c1", "inconclusive", reason, "verification:tests")]);

    private static readonly AgentSessionId WorkingAgentSession = new("session-1");

    /// <summary>A task whose first proof is <paramref name="first"/> (and second, <paramref name="second"/>), with the working agent's later turns given by <paramref name="afterFirstProver"/>.</summary>
    private static async Task<Rig> NewDisputeRigAsync(AgentProofSubmission first, AgentProofSubmission? second, Func<Rig, TurnScript[]> afterFirstProver)
    {
        var rig = await NewRigAsync();
        var scripts = new List<TurnScript> { DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing() };
        scripts.AddRange(afterFirstProver(rig));
        rig.H.Runtime.Enqueue([.. scripts]);
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, first);

        if (second is not null)
            rig.Signals.RaiseProof(2, second);

        return rig;
    }

    private static TurnScript Changes(Rig rig) => new(() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// a real change");

    [Fact]
    public async Task An_inconclusive_proof_gives_the_working_agent_one_opportunity_and_an_unchanged_candidate_blocks_for_evidence_without_another_prover()
    {
        var rig = await NewDisputeRigAsync(Inconclusive(), null, _ => [DirectHarness.DoesNothing()]);

        var result = await rig.RunAsync(maxTurns: 5);

        Assert.Equal(DirectRunStatus.ProofInconclusive, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.True(ProofInconclusiveBlock.IsBlockedBy(task));
        Assert.False(ProofUnresolvedBlock.IsBlockedBy(task));
        Assert.Contains("evidence", task.StateReason, StringComparison.OrdinalIgnoreCase);
        Assert.Single(task.Proofs);
        Assert.Equal(ProofVerdict.Inconclusive, task.LatestProof!.Verdict);
        Assert.Single(rig.ProverStarts);                                                              // no second prover on the same candidate
        Assert.Equal(3, rig.PromptsOf(WorkingAgentSession).Count());                                  // the task, the go-ahead, the ONE repair opportunity
        Assert.Single(task.ImplementationRevisions);                                                  // nothing was invented
        Assert.Contains("The required observation is not possible", Assert.Single(task.Proofs[0].Report.Claims).Summary);   // the reasons stay durable
        Assert.NotNull(RecoverableContinuation.Find(task));
    }

    [Fact]
    public async Task The_inconclusive_repair_prompt_allows_a_legitimate_change_and_forbids_inventing_one()
    {
        var rig = await NewDisputeRigAsync(Inconclusive(), null, _ => [DirectHarness.DoesNothing()]);

        await rig.RunAsync(maxTurns: 5);

        var repair = rig.PromptsOf(WorkingAgentSession).Last();
        Assert.Contains("INCONCLUSIVE", repair);
        Assert.Contains("one opportunity", repair);
        Assert.Contains("test, or observability", repair);
        Assert.Contains("do not invent one", repair);
        Assert.DoesNotContain("a fresh independent prover will decide", repair);
    }

    [Fact]
    public async Task An_inconclusive_proof_answered_by_a_real_change_is_verified_and_proved_by_a_fresh_prover()
    {
        var rig = await NewDisputeRigAsync(Inconclusive(), Pass(), r => [Changes(r), DirectHarness.DoesNothing()]);

        var result = await rig.RunAsync(maxTurns: 5);

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal([ProofVerdict.Inconclusive, ProofVerdict.Pass], task.Proofs.Select(p => p.Verdict).ToArray());
        Assert.Equal(2, task.ImplementationRevisions.Length);
        Assert.Equal(2, rig.ProverStarts.Count());
    }

    [Fact]
    public async Task Continue_after_an_inconclusive_block_runs_a_fresh_prover_over_the_same_candidate_without_a_repair_turn()
    {
        var rig = await NewDisputeRigAsync(Inconclusive(), Pass(), _ => [DirectHarness.DoesNothing()]);
        await rig.RunAsync(maxTurns: 5);
        var blocked = await rig.LoadAsync();
        Assert.Equal(HumanInputKind.ProvePending, RecoverableContinuation.Find(blocked)!.Kind);       // a prover is due, not a repair
        var prompts = rig.PromptsOf(WorkingAgentSession).Count();

        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        var recovered = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), await rig.H.CaptureAsync(), reproveInconclusive: true);   // what 'aw continue' of this block passes

        Assert.Equal(DirectRunStatus.Completed, recovered.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(2, task.Proofs.Length);
        Assert.Equal(task.Proofs[0].ContractHash, task.Proofs[1].ContractHash);
        Assert.Equal(task.Proofs[0].ImplementationRevisionId, task.Proofs[1].ImplementationRevisionId);   // the same candidate
        Assert.Equal(blocked.ImplementationRevisions.Length, task.ImplementationRevisions.Length);
        Assert.Equal(prompts, rig.PromptsOf(WorkingAgentSession).Count());                            // the working agent was not asked again
        Assert.Equal(2, rig.ProverStarts.Count());
        Assert.NotEqual(task.Proofs[0].ProverSession, task.Proofs[1].ProverSession);
    }

    // ---- the two INCONCLUSIVE recovery situations: the opportunity still pending, and the opportunity spent ---------------------------

    /// <summary>The prover is INCONCLUSIVE on the last permitted turn: the working agent never had its one opportunity.</summary>
    private static async Task<Rig> NewTurnLimitedRigAsync()
    {
        var rig = await NewDisputeRigAsync(Inconclusive(), Pass(), _ => [DirectHarness.DoesNothing()]);
        var result = await rig.RunAsync(maxTurns: 1);

        Assert.Equal(DirectRunStatus.ProofInconclusiveRepairPending, result.Status);

        return rig;
    }

    [Fact]
    public async Task The_turn_limit_before_the_inconclusive_opportunity_blocks_as_a_pending_repair_and_never_claims_evidence_is_required()
    {
        var rig = await NewTurnLimitedRigAsync();

        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.True(ProofInconclusiveBlock.IsBlockedBy(task));
        Assert.False(ProofInconclusiveBlock.AwaitsEvidence(task));
        Assert.DoesNotContain("Evidence or an external condition is required", task.StateReason);
        Assert.Contains("not yet had its one opportunity", task.StateReason);
        Assert.Equal(HumanInputKind.ProofFindings, RecoverableContinuation.Find(task)!.Kind);       // the working agent is what is pending, not a prover
        Assert.Single(task.Proofs);
        Assert.Single(rig.ProverStarts);
        Assert.Equal(2, rig.PromptsOf(WorkingAgentSession).Count());                                  // no repair turn happened
    }

    [Fact]
    public async Task Continue_from_a_pending_inconclusive_opportunity_resumes_the_working_agent_and_an_unchanged_answer_becomes_the_evidence_required_block()
    {
        var rig = await NewTurnLimitedRigAsync();
        var sent = rig.H.Runtime.Sends.Count;

        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        var resumedTask = await rig.LoadAsync();
        Assert.DoesNotContain("evidence or condition the inconclusive proof needed", resumedTask.StateReason);   // continue does not say the condition holds
        var recovered = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), await rig.H.CaptureAsync());

        Assert.Equal(DirectRunStatus.ProofInconclusive, recovered.Status);                            // only now: the opportunity was given and left unchanged
        Assert.Equal(sent + 1, rig.H.Runtime.Sends.Count);                                            // exactly one prompt, and it went to the Primary
        Assert.Contains("one opportunity", rig.H.Runtime.Sends[^1].Prompt);
        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.True(ProofInconclusiveBlock.AwaitsEvidence(task));
        Assert.Contains("Evidence or an external condition is required", task.StateReason);
        Assert.Single(task.Proofs);
        Assert.Single(rig.ProverStarts);                                                              // still no second prover
        Assert.Equal(HumanInputKind.ProvePending, RecoverableContinuation.Find(task)!.Kind);

        // and from the evidence-required block, an explicit continue starts a Prover directly, without asking the Primary again
        var afterBlock = rig.H.Runtime.Sends.Count;
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        var reproved = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), await rig.H.CaptureAsync(), reproveInconclusive: true);

        Assert.Equal(DirectRunStatus.Completed, reproved.Status);
        Assert.Equal(2, rig.ProverStarts.Count());
        Assert.DoesNotContain(rig.H.Runtime.Sends.Skip(afterBlock), x => x.Prompt.Contains("one opportunity"));   // the Primary was not asked again
    }

    [Fact]
    public async Task A_crash_after_the_unchanged_repair_is_verified_does_not_start_another_prover_and_recovery_records_the_evidence_required_block_from_history()
    {
        var rig = await NewDisputeRigAsync(Inconclusive(), Pass(), _ => [DirectHarness.DoesNothing()]);
        await rig.RunAsync(maxTurns: 5);

        // The state of the crash window: the unchanged repair is verified and a prover is due, but the block was never recorded (the run is still RUNNING).
        var snapshot = await rig.H.Service.LoadAsync(Fixture.TaskOne);
        Assert.True(ProofInconclusiveBlock.AwaitsEvidence(snapshot.Task));
        await rig.H.Service.ChangeWorkflowStateAsync(snapshot, WorkflowState.Running, "the process died before the block was recorded");
        var stranded = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Running, stranded.WorkflowState);
        Assert.Equal(HumanInputKind.ProvePending, PendingHumanInput.Find(stranded)!.Kind);
        Assert.Single(rig.ProverStarts);

        var recovered = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), await rig.H.CaptureAsync());      // ordinary recovery: not an evidence continue

        Assert.Equal(DirectRunStatus.ProofInconclusive, recovered.Status);
        Assert.Single(rig.ProverStarts);                                                              // no extra prover
        var task = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.True(ProofInconclusiveBlock.AwaitsEvidence(task));                                    // the block was reconstructed from the history alone
        Assert.Single(task.Proofs);
    }

    [Fact]
    public async Task A_fail_disputed_on_an_unchanged_candidate_gets_exactly_one_fresh_prover_and_a_pass_lets_the_run_proceed()
    {
        var rig = await NewDisputeRigAsync(Fail(), Pass(), _ => [DirectHarness.DoesNothing(), DirectHarness.DoesNothing()]);

        var result = await rig.RunAsync(maxTurns: 5);

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal([ProofVerdict.Fail, ProofVerdict.Pass], task.Proofs.Select(p => p.Verdict).ToArray());
        Assert.Single(task.ImplementationRevisions);
        Assert.Equal(2, rig.ProverStarts.Count());
    }

    [Fact]
    public async Task A_fail_that_the_one_dispute_re_check_confirms_blocks_with_the_findings_and_never_repeats()
    {
        var rig = await NewDisputeRigAsync(Fail(), Fail("Still failing."), _ => [DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing()]);

        var result = await rig.RunAsync(maxTurns: 5);

        Assert.Equal(DirectRunStatus.ProofUnresolved, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(2, task.Proofs.Length);
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
        Assert.True(ProofUnresolvedBlock.IsBlockedBy(task));
        Assert.False(ProofInconclusiveBlock.IsBlockedBy(task));
        Assert.Equal(2, rig.ProverStarts.Count());                                                    // not one more
        Assert.Equal(3, rig.PromptsOf(WorkingAgentSession).Count());                                  // and no second repair turn
        Assert.True(ProofAdjudication.FailureStands(task));
        Assert.Contains("src/Other.cs", task.Proofs[0].Report.Claims[0].Summary);                     // the findings stay readable
    }

    [Fact]
    public async Task A_fail_repaired_for_real_is_verified_and_proved_again_and_the_dispute_state_starts_over_for_the_new_candidate()
    {
        var rig = await NewDisputeRigAsync(Fail(), Fail("Another caller."), r => [Changes(r), DirectHarness.DoesNothing(), DirectHarness.DoesNothing()]);
        rig.Signals.RaiseProof(3, Pass());

        var result = await rig.RunAsync(maxTurns: 6);

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        Assert.Equal([ProofVerdict.Fail, ProofVerdict.Fail, ProofVerdict.Pass], task.Proofs.Select(p => p.Verdict).ToArray());
        Assert.Equal(2, task.ImplementationRevisions.Length);
        Assert.NotEqual(task.Proofs[0].ImplementationRevisionId, task.Proofs[1].ImplementationRevisionId);    // the repair is a new candidate...
        Assert.Equal(task.Proofs[1].ImplementationRevisionId, task.Proofs[2].ImplementationRevisionId);       // ...whose own FAIL then got its own one dispute
        Assert.Equal(task.Proofs[0].WorkingAgentSession, task.Proofs[1].WorkingAgentSession);
    }

    [Fact]
    public async Task The_one_dispute_survives_a_restart_in_the_middle_of_it()
    {
        var rig = await NewDisputeRigAsync(Fail(), Fail("Still failing."), _ => [DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing()]);
        var crashed = 0;
        rig.H.Runtime.OnWait = _ =>
        {
            if (rig.H.Runtime.Starts.Count == 3 && crashed++ == 0)
                throw new InvalidOperationException("the prover pane crashed");

            return Task.CompletedTask;
        };

        var first = await rig.RunAsync(maxTurns: 5);

        Assert.NotEqual(DirectRunStatus.Completed, first.Status);
        var stranded = await rig.LoadAsync();
        Assert.Single(stranded.Proofs);
        Assert.Equal(HumanInputKind.ProvePending, RecoverableContinuation.Find(stranded)!.Kind);
        Assert.Equal(ProofGate.Prove, ProofAdjudication.GateBeforeProving(stranded));                // the dispute is still ahead

        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        var recovered = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), await rig.H.CaptureAsync());   // a new runner: nothing in memory

        var task = await rig.LoadAsync();
        Assert.Equal(DirectRunStatus.ProofUnresolved, recovered.Status);                             // the dispute was that prover; its FAIL stands
        Assert.Equal(2, task.Proofs.Length);
        Assert.True(ProofAdjudication.FailureStands(task));
        Assert.Equal(ProofGate.FailedAfterDispute, ProofAdjudication.GateBeforeProving(task));
        Assert.Equal(3, rig.PromptsOf(WorkingAgentSession).Count());                                 // no second repair turn
    }

    // ---- review + prove ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task With_both_required_the_order_is_verification_then_a_current_review_pass_then_the_proof_then_completion()
    {
        var rig = await NewRigAsync(review: true, reviewerProfile: ReviewerProfileName);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseReview(1, new AgentReviewSubmission("PASS", "Reviewed.", [], null));
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var task = await rig.LoadAsync();
        var review = Assert.Single(task.Reviews);
        var proof = Assert.Single(task.Proofs);
        Assert.Equal(review.Id, proof.ReviewId);                                    // the proof is bound to the review it followed
        Assert.Equal(proof.VerificationRunId, review.VerificationRunId);
        var starts = rig.H.Runtime.Starts.Select(s => s.Purpose).ToList();
        Assert.Equal([AgentSessionPurpose.Primary, AgentSessionPurpose.Review, AgentSessionPurpose.Prove], starts);
        Assert.Contains("Reviewed.", rig.ProverPrompt(1));                           // the prover is given the review's structured result
        Assert.Contains($"review:{review.Id}", rig.ProverPrompt(1));
    }

    [Fact]
    public async Task A_review_that_requires_changes_is_repaired_and_re_reviewed_before_any_prover_starts()
    {
        var rig = await NewRigAsync(review: true, reviewerProfile: ReviewerProfileName);
        rig.H.Runtime.Enqueue(
            DirectHarness.DoesNothing(),
            rig.H.Renames(),
            DirectHarness.DoesNothing(),
            new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// obsolete forwarder for old callers"),
            DirectHarness.DoesNothing(),
            DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseReview(1, new AgentReviewSubmission("CHANGES_REQUIRED", "One defect.", [new AgentReviewFinding("Alias missing", "Callers break.", "Builds fail.", "Keep a forwarder.", null)], null));
        rig.Signals.RaiseReview(2, new AgentReviewSubmission("PASS", "Now fine.", [], null));
        rig.Signals.RaiseProof(1, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var purposes = rig.H.Runtime.Starts.Select(s => s.Purpose).ToList();
        Assert.Equal([AgentSessionPurpose.Primary, AgentSessionPurpose.Review, AgentSessionPurpose.Review, AgentSessionPurpose.Prove], purposes);
        var task = await rig.LoadAsync();
        Assert.Equal(2, task.Reviews.Length);
        Assert.Single(task.Proofs);
        Assert.Equal(task.Reviews[1].Id, task.Proofs[0].ReviewId);
    }

    [Fact]
    public async Task A_proof_repair_then_runs_review_again_before_the_new_prover()
    {
        var rig = await NewRigAsync(review: true, reviewerProfile: ReviewerProfileName);
        rig.H.Runtime.Enqueue(
            DirectHarness.DoesNothing(),
            rig.H.Renames(),
            DirectHarness.DoesNothing(),                                                                              // reviewer 1
            DirectHarness.DoesNothing(),                                                                              // prover 1
            new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// the last caller is migrated"),     // repair
            DirectHarness.DoesNothing(),                                                                              // reviewer 2
            DirectHarness.DoesNothing());                                                                             // prover 2
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseReview(1, new AgentReviewSubmission("PASS", "Reviewed.", [], null));
        rig.Signals.RaiseReview(2, new AgentReviewSubmission("PASS", "Reviewed the repair.", [], null));
        rig.Signals.RaiseProof(1, Fail());
        rig.Signals.RaiseProof(2, Pass());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        var purposes = rig.H.Runtime.Starts.Select(s => s.Purpose).ToList();
        Assert.Equal(
            [AgentSessionPurpose.Primary, AgentSessionPurpose.Review, AgentSessionPurpose.Prove, AgentSessionPurpose.Review, AgentSessionPurpose.Prove],
            purposes);
        var task = await rig.LoadAsync();
        Assert.Equal(task.Reviews[1].Id, task.Proofs[1].ReviewId);
        Assert.False(task.IsProofCurrent(task.Proofs[0]));
    }

    // ---- recovery ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_prover_that_died_before_a_durable_proof_is_retried_with_a_fresh_prover_and_nothing_is_duplicated()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        var failures = 0;
        rig.H.Runtime.OnWait = _ =>
        {
            if (rig.H.Runtime.Starts.Count == 2 && failures++ == 0)
                throw new InvalidOperationException("the prover pane crashed");

            return Task.CompletedTask;
        };

        var first = await rig.RunAsync();

        Assert.NotEqual(DirectRunStatus.Completed, first.Status);
        var stranded = await rig.LoadAsync();
        Assert.Equal(WorkflowState.Blocked, stranded.WorkflowState);
        Assert.Empty(stranded.Proofs);
        var pending = RecoverableContinuation.Find(stranded);
        Assert.NotNull(pending);
        Assert.Equal(HumanInputKind.ProvePending, pending!.Kind);
        var implementationRevisions = stranded.ImplementationRevisions.Length;
        var verifications = stranded.Verifications.Length;
        var contracts = stranded.ProofContracts.Length;

        rig.Signals.RaiseProof(1, Pass());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        var current = await rig.H.CaptureAsync();
        var recovered = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), current);

        Assert.Equal(DirectRunStatus.Completed, recovered.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(implementationRevisions, task.ImplementationRevisions.Length);   // not duplicated
        Assert.Equal(verifications, task.Verifications.Length);                       // not re-run
        Assert.Equal(contracts, task.ProofContracts.Length);                          // the contract is not asked for again
        Assert.Single(task.Proofs);
        Assert.Equal(1, rig.Events<ProofRecorded>());
        Assert.Equal(2, rig.ProverStarts.Count());                                    // a fresh prover over the same packet
        Assert.Single(rig.WorkingAgentStarts);
    }

    [Fact]
    public async Task A_failed_repair_after_the_proof_was_recorded_retries_the_continuation_in_the_original_conversation_and_not_the_proof()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing());
        rig.Signals.RaiseProveRequest(1, Contract());
        rig.Signals.RaiseProof(1, Fail());
        var waits = 0;
        rig.H.Runtime.OnWait = _ =>
        {
            // the working agent's two turns (contract, work) and prover 1 pass; the working agent's repair turn (the fourth wait) fails
            if (++waits == 4)
                throw new InvalidOperationException("the working agent pane crashed");

            return Task.CompletedTask;
        };

        var first = await rig.RunAsync();

        Assert.NotEqual(DirectRunStatus.Completed, first.Status);
        var stranded = await rig.LoadAsync();
        var pending = RecoverableContinuation.Find(stranded);
        Assert.NotNull(pending);
        Assert.Equal(HumanInputKind.ProofFindings, pending!.Kind);
        Assert.Equal(1, rig.Events<ProofRecorded>());

        rig.H.Runtime.OnWait = null;
        rig.H.Runtime.Enqueue(new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] += "\n// the last caller is migrated"), DirectHarness.DoesNothing());
        rig.Signals.RaiseProof(2, Pass());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        var baseline = rig.Baselines.Saved.Last(s => s.Gate == pending.BaselineKey).Baseline;
        var recovered = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), baseline);

        Assert.Equal(DirectRunStatus.Completed, recovered.Status);
        var task = await rig.LoadAsync();
        Assert.Equal(2, task.Proofs.Length);                                  // the first proof was kept once; the second is the new prover's
        Assert.Single(rig.Conversations.Resumes);                             // the ORIGINAL working agent conversation was resumed
        Assert.Single(rig.WorkingAgentStarts);
        var resumed = rig.H.Runtime.Sends.Select(s => s.Prompt).Where(p => p.Contains("Formal PROVE did not establish")).ToList();
        Assert.Equal(2, resumed.Count);                                       // once before the failure, once as the recovered delta
        Assert.Contains("interrupted by a runtime failure", resumed[1]);
    }

    // ---- M6 interaction ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_reclassification_stales_the_contract_and_the_proof_keeps_PROVE_required_and_a_new_contract_is_needed()
    {
        var rig = await NewRigAsync(howRequired: true);

        HowFixtures.Write(rig.H.Workspace);
        rig.Signals.RaiseHow(1, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var proposed = await rig.RunAsync();
        Assert.Equal(DirectRunStatus.AwaitingHow, proposed.Status);
        await rig.H.Hows.ApproveAsync(Fixture.TaskOne, proposed.Task!.Task.PendingGate!.Id, DirectHarness.WorkspacePath);

        // implemented and verified under HOW v1; the contract is written; the proof FAILS; the repair reports the approved HOW does not hold
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), new TurnScript(() => HowFixtures.Write(rig.H.Workspace, "Rename and keep a forwarding alias.")));
        rig.Signals.RaiseProveRequest(2, Contract());   // call 1 was the HOW proposal turn
        rig.Signals.RaiseProof(1, Fail("The approved strategy cannot keep old callers working."));
        rig.Signals.RaiseReclassification(4, new AgentReclassificationSignal("Old callers need a forwarding alias; renaming in place breaks them.", ReclassificationStage.How, "The approved strategy has no alias."));
        rig.Signals.RaiseHow(5, HowFixtures.Signal("Keep a forwarding alias for old callers?"));
        var baseline = rig.Baselines.Saved.Last().Baseline;

        var rerouted = await rig.Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, rig.Definition(), baseline);

        Assert.Equal(DirectRunStatus.AwaitingHow, rerouted.Status);
        var task = await rig.LoadAsync();
        var proof = Assert.Single(task.Proofs);
        Assert.False(task.IsProofCurrent(proof));                  // the proof describes semantics that are gone
        Assert.Null(task.CurrentProofContract);                    // and so does the contract: a new one is needed
        Assert.Single(task.ProofContracts);                        // history is kept
        Assert.True(task.IsProveRequired);                         // PROVE stays required
        Assert.False(task.IsProveSatisfied);
        Assert.True(task.IsProofContractMissing);
        Assert.Equal(ProofStatus.NotPassedStale, task.ProofStatus);
        Assert.Equal(1, rig.Events<ProofRecorded>());              // nothing was re-recorded or duplicated

        // the work done under the earlier semantics is preserved; more of it waits for a contract written for the new ones
        var preserved = task.ImplementationRevisions.Length;
        await rig.H.Hows.ApproveAsync(Fixture.TaskOne, task.PendingGate!.Id, DirectHarness.WorkspacePath);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        var sent = rig.H.Runtime.Sends.Count;

        var resumed = await rig.Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, rig.Definition(), rig.Baselines.Saved.Last().Baseline);

        Assert.Equal(DirectRunStatus.ProofContractMissing, resumed.Status);
        Assert.All(rig.H.Runtime.LockedSends.Skip(sent), Assert.True);
        Assert.Equal(preserved, (await rig.LoadAsync()).ImplementationRevisions.Length);
        var approvedHow = (await rig.LoadAsync()).ApprovedHow!;
        Assert.Contains(approvedHow.Artifacts.Identity.Value, rig.H.Runtime.Sends[sent].Prompt, StringComparison.Ordinal);
    }
}
