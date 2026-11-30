using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Events;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// The WHAT as project files: which files make it up, what a gate and an approval bind, that nothing is approved, relied on or accepted once the files say
/// something else, that agents are pointed at the files and never sent them, and that a task without a WHAT stage pays nothing for any of it.
/// </summary>
public sealed class WhatArtifactTests
{
    private const string WorkerProfile = "local-worker";
    private const string Workspace = @"C:\fixture";
    private const string OtherSpec = "openspec/specs/farewell/spec.md";
    private const string Source = "src/Greeting.cs";
    private const string Body = "The method SHALL be GetFood().";

    private static readonly string Metadata = $"{WhatFixtures.Change}/.openspec.yaml";
    private static readonly string Design = $"{WhatFixtures.Change}/design.md";
    private static readonly string Tasks = $"{WhatFixtures.Change}/tasks.md";
    private static readonly string AddedDelta = $"{WhatFixtures.Change}/specs/farewell/spec.md";

    private sealed class Rig
    {
        public required DirectHarness H { get; init; }

        public required TurnSignals Signals { get; init; }

        public required FakeConversationRuntime Conversations { get; init; }

        public InMemoryConversationStore Store { get; } = new();

        public FakeBaselineSink Baselines { get; } = new();

        public DirectPathRunner Runner()
            => new(H.Service, H.Runtime, H.Workspace, H.Verifier, options: null, evidence: null, new AgentConversationSupport(Conversations, Store), new AgentClarificationSupport(Signals, Baselines, H.Snapshots, H.UnjudgedTurns), guard: H.Runtime, taskContext: H.TaskContext);

        public DirectTaskDefinition Definition(int maxTurns = 5)
            => H.Definition(maxTurns) with
            {
                Reviewer = Fixture.Configured(Fixture.Profile("claude-reviewer", "repository_tools")),
                Prover = Fixture.Configured(Fixture.Profile("claude-prover", "repository_tools")),
                WorkerProfile = new ProfileId(WorkerProfile),
            };

        public Task<DirectRunResult> RunAsync(int maxTurns = 5) => Runner().RunAsync(Fixture.TaskOne, Definition(maxTurns));

        /// <summary>The next stretch, judged against the baseline kept with the latest gate.</summary>
        public Task<DirectRunResult> ContinueAsync(int maxTurns = 5)
            => Runner().ContinueAfterHumanInputAsync(Fixture.TaskOne, Definition(maxTurns), Baselines.Saved[^1].Baseline);

        public async Task<WorkflowTask> LoadAsync() => (await H.Service.LoadAsync(Fixture.TaskOne)).Task;

        public async Task<Gate> PendingAsync() => (await LoadAsync()).PendingGate!;

        public async Task ApproveAsync() => await H.Whats.ApproveAsync(Fixture.TaskOne, (await PendingAsync()).Id, Workspace);

        public async Task<GateRefusedException> ApprovalRefusedAsync()
        {
            var gate = await PendingAsync();

            return await Assert.ThrowsAsync<GateRefusedException>(() => H.Whats.ApproveAsync(Fixture.TaskOne, gate.Id, Workspace));
        }

        public void Write(string path, string content = "written\n") => H.Workspace.Files[path] = content;

        public string Prompt(int turn) => H.Runtime.Sends[turn - 1].Prompt;
    }

    private static async Task<Rig> NewRigAsync(
        bool what = true,
        bool how = false,
        bool review = false,
        bool prove = false,
        AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired,
        ExecutionStrategy strategy = ExecutionStrategy.Adaptive)
    {
        var h = await DirectHarness.CreateAsync(
            acceptance: acceptance, whatRequired: what, howRequired: how, reviewRequired: review, reviewerProfile: review ? "claude-reviewer" : null,
            proveRequired: prove, proverProfile: prove ? "claude-prover" : null, strategy: strategy);
        h.Snapshot = (await h.Service.BindRoleAsync(
            h.Snapshot, DirectPathRoles.Worker, Fixture.Profile(WorkerProfile, "code_edit", "repository_tools", "fresh_context"), Fixture.Launch)).Snapshot;
        var rig = new Rig { H = h, Signals = new TurnSignals(h.Runtime), Conversations = new FakeConversationRuntime(h.Runtime) };
        rig.Baselines.Observe(h);

        if (how)
            HowFixtures.Write(h.Workspace);

        if (what)
        {
            WhatFixtures.Seed(h.Workspace);
            rig.Write(Metadata, "schema: spec-driven\n");
            rig.Write(WhatFixtures.CurrentSpec, "### Requirement: Greeting\n\nThe method SHALL be GetMeal().\n");
            rig.Write(OtherSpec, "### Requirement: Farewell\n");
        }

        return rig;
    }

    /// <summary>The Primary proposes the WHAT, relative to the current greeting specification, and the gate is open.</summary>
    private static async Task<Rig> ProposedAsync(Rig? rig = null)
    {
        rig ??= await NewRigAsync();
        rig.Signals.OnTurn(1, WhatFixtures.Signal(baseSpecs: WhatFixtures.CurrentSpec));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingWhat, result.Reason);
        return rig;
    }

    private static AgentReviewSubmission ReviewPass() => new("PASS", "Complete.", [], null);

    private static AgentProveRequestSignal Contract()
        => new("Every caller must keep compiling.", [new AgentProofClaim("c1", "The method is named GetFood().", [new AgentProofEvidenceRequirement("verification", "tests")], "The tests pass.")]);

    private static AgentProofSubmission ProofPass()
        => new("The claim holds.", [new AgentProofClaimResult("c1", "pass", ["verification:tests"], "Established.")]);

    private static AgentNoChangeSignal NoChange() => new(NoChangeCategory.AlreadySatisfied, "The method already has the name.", Source);

    // ---- which files make up a WHAT ------------------------------------------------------------------------------------------

    private static List<SpecificationDocument> Documents(params string[] paths)
        => [.. paths.Select(path =>
        {
            var bytes = Encoding.UTF8.GetBytes($"{path}\n");

            return new SpecificationDocument(path, WhatFixtures.Layout.Classify(path)!.Value, bytes, SpecificationContent.Of(bytes));
        })];

    private static List<SpecificationDocument> Tree()
        => Documents(
            WhatFixtures.CurrentSpec, OtherSpec, "openspec/specs/greeting/design.md", "openspec/specs/unrelated/spec.md",
            WhatFixtures.Proposal, WhatFixtures.Delta, AddedDelta, Metadata, Design, Tasks);

    [Fact]
    public void The_set_is_everything_the_change_says_about_the_WHAT_and_exactly_the_current_specifications_declared()
    {
        var set = WhatSets.Compose(WhatFixtures.Layout, Tree(), [WhatFixtures.CurrentSpec, OtherSpec]).Set;

        Assert.Equal(
            new[] { Metadata, WhatFixtures.Proposal, AddedDelta, WhatFixtures.Delta, OtherSpec, WhatFixtures.CurrentSpec }.Order(StringComparer.Ordinal),
            set.Artifacts.Select(a => a.Path).Order(StringComparer.Ordinal));
        Assert.Equal([OtherSpec, WhatFixtures.CurrentSpec], set.Base.Select(a => a.Path));
    }

    [Fact]
    public void The_identity_does_not_depend_on_how_or_in_which_order_the_base_was_named()
    {
        var one = WhatSets.Compose(WhatFixtures.Layout, Tree(), [WhatFixtures.CurrentSpec, OtherSpec]).Set;
        var other = WhatSets.Compose(WhatFixtures.Layout, Tree(), [$"./{OtherSpec}", WhatFixtures.CurrentSpec.Replace('/', '\\'), OtherSpec]).Set;

        Assert.Equal(one.Identity, other.Identity);
        Assert.NotEqual(one.Identity, WhatSets.Compose(WhatFixtures.Layout, Tree(), [WhatFixtures.CurrentSpec]).Set.Identity);
    }

    [Fact]
    public void A_new_capability_names_no_current_specification()
        => Assert.Empty(WhatSets.Compose(WhatFixtures.Layout, Tree(), []).Set.Base);

    [Theory]
    [InlineData("openspec/specs/greeting/design.md")]
    [InlineData("openspec/specs/absent/spec.md")]
    [InlineData("openspec/changes/other/specs/greeting/spec.md")]
    [InlineData("src/Greeting.cs")]
    [InlineData("../outside/spec.md")]
    public void Only_an_existing_current_specification_may_be_declared_as_the_base(string path)
    {
        var error = Assert.Throws<ArgumentException>(() => WhatSets.Compose(WhatFixtures.Layout, Tree(), [path]));

        Assert.Contains("current specification", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_without_a_proposal_or_a_specification_or_with_an_empty_file_makes_no_WHAT()
    {
        Assert.Throws<ArgumentException>(() => WhatSets.Compose(WhatFixtures.Layout, Documents(WhatFixtures.Delta), []));
        Assert.Throws<ArgumentException>(() => WhatSets.Compose(WhatFixtures.Layout, Documents(WhatFixtures.Proposal, Design, Tasks), []));

        var bytes = " \r\n\t\n"u8.ToArray();
        var blank = new SpecificationDocument(WhatFixtures.Delta, SpecificationArtifactRole.ChangeWhat, bytes, SpecificationContent.Of(bytes));
        var error = Assert.Throws<ArgumentException>(() => WhatSets.Compose(WhatFixtures.Layout, [.. Documents(WhatFixtures.Proposal), blank], []));

        Assert.Contains(WhatFixtures.Delta, error.Message, StringComparison.Ordinal);
    }

    // ---- what an open gate binds ----------------------------------------------------------------------------------------------

    private static void Change(Rig rig, string what)
    {
        var files = rig.H.Workspace.Files;

        switch (what)
        {
            case "a delta edited": files[WhatFixtures.Delta] += "More.\n"; break;
            case "a delta removed": files.Remove(WhatFixtures.Delta); break;
            case "a delta added": rig.Write(AddedDelta); break;
            case "the proposal edited": files[WhatFixtures.Proposal] += "More.\n"; break;
            case "the base edited": files[WhatFixtures.CurrentSpec] += "More.\n"; break;
            case "the base removed": files.Remove(WhatFixtures.CurrentSpec); break;
            case "the metadata edited": files[Metadata] = "schema: another\n"; break;
            case "an unrelated current specification edited": files[OtherSpec] += "More.\n"; break;
            case "a current specification added": rig.Write("openspec/specs/new/spec.md"); break;
            case "another change added": rig.Write("openspec/changes/other/proposal.md"); break;
            case "the work list edited": rig.Write(Tasks); break;
            case "the design edited": rig.Write(Design); break;
            case "the line endings converted": files[WhatFixtures.Delta] = files[WhatFixtures.Delta].Replace("\n", "\r\n"); break;
            default: throw new ArgumentOutOfRangeException(nameof(what), what, "Unknown change.");
        }
    }

    [Theory]
    [InlineData("a delta edited")]
    [InlineData("a delta removed")]
    [InlineData("a delta added")]
    [InlineData("the proposal edited")]
    [InlineData("the base edited")]
    [InlineData("the base removed")]
    [InlineData("the metadata edited")]
    public async Task Approval_is_refused_and_records_nothing_once_the_files_say_something_else(string change)
    {
        var rig = await ProposedAsync();
        var offered = await rig.PendingAsync();
        Change(rig, change);

        var refused = await rig.ApprovalRefusedAsync();

        Assert.Equal(GateRefusal.WhatChanged, refused.Reason);
        var task = await rig.LoadAsync();
        Assert.Empty(task.GateDecisions);
        Assert.Single(task.SemanticRevisions);
        Assert.Null(task.ApprovedWhat);
        Assert.Equal(offered, task.PendingGate);   // the gate still names exactly what was offered
    }

    [Theory]
    [InlineData("an unrelated current specification edited")]
    [InlineData("a current specification added")]
    [InlineData("another change added")]
    [InlineData("the work list edited")]
    [InlineData("the design edited")]
    [InlineData("the line endings converted")]
    public async Task What_the_set_does_not_hold_and_the_form_of_a_line_ending_leave_the_proposal_approvable(string change)
    {
        var rig = await ProposedAsync();
        var offered = (await rig.PendingAsync()).What!;
        Change(rig, change);

        await rig.ApproveAsync();

        Assert.Equal(offered, (await rig.LoadAsync()).ApprovedWhat);
    }

    [Fact]
    public async Task Files_that_cannot_be_read_are_not_approved()
    {
        var rig = await ProposedAsync();
        rig.H.Workspace.FailDocuments = new IOException("locked");

        Assert.Equal(GateRefusal.WorkspaceUnavailable, (await rig.ApprovalRefusedAsync()).Reason);
        Assert.Empty((await rig.LoadAsync()).GateDecisions);
    }

    // ---- opening a gate, and the preserved copies ----------------------------------------------------------------------------

    [Fact]
    public async Task Files_that_change_while_the_gate_is_being_opened_are_proposed_again_and_the_gate_binds_only_the_new_ones()
    {
        var rig = await NewRigAsync();
        rig.H.Snapshots.OnPreserve = () => Change(rig, "a delta edited");
        rig.Signals.OnTurn(1, WhatFixtures.Signal());
        rig.Signals.OnTurn(2, WhatFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.AwaitingWhat, result.Status);
        Assert.Contains("changed while the proposal was being read", rig.Prompt(2), StringComparison.Ordinal);
        var gate = Assert.Single((await rig.LoadAsync()).Gates);
        Assert.Equal(Digest(rig.H.Workspace.Files[WhatFixtures.Delta]), gate.What!.Artifacts.Find(WhatFixtures.Delta)!.BytesDigest);
        Assert.Equal(2, gate.What.Turn);
    }

    [Fact]
    public async Task A_copy_left_over_from_a_proposal_that_was_never_recorded_gives_no_authority()
    {
        var rig = await NewRigAsync();
        rig.H.Snapshots.OnPreserve = () => Change(rig, "a delta edited");
        rig.Signals.OnTurn(1, WhatFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var result = await rig.RunAsync(maxTurns: 1);

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("what_invalid", result.Reason, StringComparison.Ordinal);
        Assert.NotEmpty(rig.H.Snapshots.Kept);
        var task = await rig.LoadAsync();
        Assert.Empty(task.Gates);
        Assert.Null(task.ApprovedWhat);
        Assert.False(task.MayImplement);
    }

    [Fact]
    public async Task A_proposal_whose_files_cannot_be_preserved_is_not_recorded()
    {
        var rig = await NewRigAsync();
        rig.H.Snapshots.FailPreserve = new IOException("disk full");
        rig.Signals.OnTurn(1, WhatFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("what_snapshot_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.Empty((await rig.LoadAsync()).Gates);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Approval_is_refused_when_the_preserved_copy_is_missing_or_altered(bool altered)
    {
        var rig = await ProposedAsync();
        var digest = (await rig.PendingAsync()).What!.Artifacts.Find(WhatFixtures.Delta)!.BytesDigest;

        if (altered)
            rig.H.Snapshots.Kept[digest] = "other"u8.ToArray();
        else
            rig.H.Snapshots.Kept.Remove(digest);

        Assert.Equal(GateRefusal.SnapshotUnavailable, (await rig.ApprovalRefusedAsync()).Reason);
        Assert.Empty((await rig.LoadAsync()).GateDecisions);
    }

    [Fact]
    public async Task The_exact_bytes_an_approval_applied_to_can_be_read_after_the_files_changed()
    {
        var rig = await NewRigAsync();
        rig.H.Workspace.Files[WhatFixtures.Delta] = "## ADDED Requirements\r\n\r\nKept byte for byte.\r\n";
        var offered = rig.H.Workspace.Files.ToDictionary();
        await ProposedAsync(rig);
        await rig.ApproveAsync();
        var approved = (await rig.LoadAsync()).ApprovedWhat!;
        Change(rig, "a delta removed");
        Change(rig, "the base edited");

        foreach (var artifact in approved.Artifacts.Artifacts)
            Assert.Equal(Encoding.UTF8.GetBytes(offered[artifact.Path]), await rig.H.Snapshots.ReadAsync(Fixture.TaskOne, artifact.BytesDigest));
    }

    private static string Digest(string content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    // ---- the approved WHAT is frozen -----------------------------------------------------------------------------------------

    public static TheoryData<string> Frozen => new(WhatFixtures.Proposal, WhatFixtures.Delta, AddedDelta, Metadata, WhatFixtures.CurrentSpec, OtherSpec, "openspec/specs/new/spec.md");

    [Theory]
    [MemberData(nameof(Frozen))]
    public async Task Implementation_may_not_change_the_approved_WHAT_or_current_truth(string path)
    {
        foreach (var ignored in new[] { false, true })
        {
            var rig = await NewRigAsync();

            if (ignored)
                rig.H.Workspace.Ignored.Add(path);

            await ProposedAsync(rig);
            await rig.ApproveAsync();
            rig.H.Runtime.Enqueue(new TurnScript(() =>
            {
                rig.H.Workspace.RenameToGetFood();
                rig.Write(path, "rewritten while implementing\n");
            }));

            var result = await rig.ContinueAsync();

            Assert.Equal(DirectRunStatus.SpecificationViolation, result.Status);
            Assert.Contains(path, result.Reason, StringComparison.Ordinal);
            var task = await rig.LoadAsync();
            Assert.Empty(task.ImplementationRevisions);
            Assert.Empty(rig.H.Verifier.Ran);
            Assert.True(SpecificationBlock.IsBlockedBy(task));
        }
    }

    [Fact]
    public async Task Implementation_keeps_its_work_list_and_design_and_completes_under_the_approved_WHAT()
    {
        var rig = await ProposedAsync();
        await rig.ApproveAsync();
        var approved = (await rig.LoadAsync()).ApprovedWhat;
        rig.H.Runtime.Enqueue(new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();
            rig.Write(Tasks, "- [x] rename\n");
            rig.Write(Design);
        }));

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Equal(approved, (await rig.LoadAsync()).ApprovedWhat);
    }

    // ---- who is told what -----------------------------------------------------------------------------------------------------

    private static void AssertAnchored(string prompt, WhatProposal approved)
    {
        Assert.Contains($"Change: {approved.Artifacts.Change.Directory}", prompt, StringComparison.Ordinal);
        Assert.Contains($"WHAT set: {approved.Artifacts.Identity}", prompt, StringComparison.Ordinal);

        foreach (var artifact in approved.Artifacts.Artifacts)
        {
            Assert.Contains($"- {artifact.Path} (", prompt, StringComparison.Ordinal);
            Assert.Contains(artifact.TextDigest, prompt, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Body, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("approved-artifacts", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Primary_the_Worker_the_Reviewer_and_the_Prover_are_pointed_at_the_approved_files_and_never_sent_them()
    {
        var rig = await ProposedAsync(await NewRigAsync(review: true, prove: true, strategy: ExecutionStrategy.DelegateExecution));
        await rig.ApproveAsync();
        var approved = (await rig.LoadAsync()).ApprovedWhat!;
        rig.Signals.OnTurn(2, Contract(), new AgentDelegationSignal("Rename GetMeal() to GetFood()."));
        rig.Signals.OnTurn(4, ReviewPass());
        rig.Signals.OnTurn(5, ProofPass());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.Completed, result.Reason);
        Assert.Equal(
            [AgentSessionPurpose.Primary, AgentSessionPurpose.Worker, AgentSessionPurpose.Review, AgentSessionPurpose.Prove],
            rig.H.Runtime.Starts.Select(s => s.Purpose).ToArray());

        foreach (var turn in new[] { 2, 3, 4, 5 })
            AssertAnchored(rig.Prompt(turn), approved);
    }

    [Fact]
    public async Task A_Primary_resumed_after_its_Worker_handed_the_work_back_is_pointed_at_the_approved_files_again()
    {
        var rig = await ProposedAsync(await NewRigAsync(strategy: ExecutionStrategy.DelegateExecution));
        await rig.ApproveAsync();
        rig.Signals.OnTurn(2, new AgentDelegationSignal("Rename GetMeal() to GetFood()."));
        rig.Signals.OnTurn(3, new AgentHandbackSignal("The brief is too narrow."));
        rig.Signals.OnTurn(4, new AgentDelegationSignal("Rename every use of GetMeal()."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Renames());

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.Completed, result.Reason);
        Assert.Contains("The brief is too narrow.", rig.Prompt(4), StringComparison.Ordinal);
        AssertAnchored(rig.Prompt(4), (await rig.LoadAsync()).ApprovedWhat!);
    }

    [Fact]
    public async Task A_Worker_may_not_author_the_WHAT_it_was_given()
    {
        var rig = await ProposedAsync(await NewRigAsync(strategy: ExecutionStrategy.DelegateExecution));
        await rig.ApproveAsync();
        rig.Signals.OnTurn(2, new AgentDelegationSignal("Rename GetMeal() to GetFood()."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();
            rig.Write(WhatFixtures.Delta, "the Worker's own requirement\n");
        }));

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.SpecificationViolation, result.Status);
        Assert.False(rig.H.Runtime.SendAuthorities[^1].Permits(WhatFixtures.Delta));
        Assert.False(rig.H.Runtime.SendAuthorities[^1].Permits(WhatFixtures.CurrentSpec));
        Assert.True(rig.H.Runtime.SendAuthorities[^1].Permits(Source));
    }

    [Fact]
    public async Task A_fresh_Primary_is_given_the_anchor_of_the_current_WHAT_and_no_earlier_proposal()
    {
        const string Superseded = "Rename it only in src/?";
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, WhatFixtures.Signal(Superseded));
        rig.Signals.OnTurn(2, WhatFixtures.Signal(baseSpecs: WhatFixtures.CurrentSpec));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Renames());
        await rig.RunAsync();
        await new AcceptGateService(rig.H.Service, rig.H.Workspace).RequestChangesAsync(Fixture.TaskOne, (await rig.PendingAsync()).Id, "Everywhere, please.");
        Assert.Equal(DirectRunStatus.AwaitingWhat, (await rig.ContinueAsync()).Status);
        await rig.ApproveAsync();
        rig.Conversations.Supported = false;

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.Completed, result.Reason);
        var prompt = rig.H.Runtime.Sends[^1].Prompt;
        AssertAnchored(prompt, (await rig.LoadAsync()).ApprovedWhat!);
        Assert.Contains("Everywhere, please.", TaskContextText.History(rig.H.TaskContext.Published[^1].Context), StringComparison.Ordinal);   // what the person said stays
        Assert.DoesNotContain(Superseded, prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_WHAT_far_larger_than_a_message_could_carry_is_offered_approved_and_worked_on_by_reference()
    {
        var rig = await NewRigAsync();
        var large = string.Concat(Enumerable.Range(0, 20_000).Select(n => $"### Requirement: Case {n}\n\nThe method SHALL answer case {n}.\n\n"));
        rig.H.Workspace.Files[WhatFixtures.Delta] = large;
        Assert.True(large.Length > 1_000_000);

        await ProposedAsync(rig);
        await rig.ApproveAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames());
        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.All(rig.H.Runtime.Sends, send =>
        {
            Assert.DoesNotContain("The method SHALL answer case", send.Prompt, StringComparison.Ordinal);
            Assert.True(send.Prompt.Length < 20_000, $"A prompt of {send.Prompt.Length} characters.");
        });
    }

    // ---- drift after approval -------------------------------------------------------------------------------------------------

    private static async Task<Reclassification> AssertReopenedByControllerAsync(Rig rig, string path)
    {
        var task = await rig.LoadAsync();
        var reclassification = Assert.Single(task.Reclassifications);

        Assert.Equal(ReclassificationOrigin.Controller, reclassification.Origin);
        Assert.Equal(ReclassificationStage.What, reclassification.Stage);
        Assert.Contains(path, reclassification.Evidence, StringComparison.Ordinal);
        Assert.Null(task.ApprovedWhat);
        Assert.False(task.MayImplement);

        return reclassification;
    }

    [Theory]
    [InlineData("a delta edited")]
    [InlineData("a delta added")]
    [InlineData("the base edited")]
    public async Task An_approved_WHAT_that_drifted_is_reopened_before_anyone_works_on_it(string change)
    {
        var rig = await ProposedAsync();
        await rig.ApproveAsync();
        Change(rig, change);
        rig.Signals.OnTurn(2, WhatFixtures.Signal(baseSpecs: WhatFixtures.CurrentSpec));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.AwaitingWhat, result.Status);
        await AssertReopenedByControllerAsync(rig, change switch
        {
            "a delta added" => AddedDelta,
            "the base edited" => WhatFixtures.CurrentSpec,
            _ => WhatFixtures.Delta,
        });
        Assert.False(rig.H.Runtime.SendAuthorities[^1].Permits(Source));
        Assert.Equal(2, (await rig.LoadAsync()).Gates.Length);
        Assert.Empty(rig.H.Verifier.Ran);
    }

    [Theory]
    [InlineData("the work list edited")]
    [InlineData("the line endings converted")]
    [InlineData("an unrelated current specification edited")]
    public async Task What_does_not_change_the_approved_WHAT_does_not_reopen_it(string change)
    {
        var rig = await ProposedAsync();
        await rig.ApproveAsync();
        var approved = (await rig.LoadAsync()).ApprovedWhat;
        Change(rig, change);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        await rig.ContinueAsync();

        // The work goes straight on: a file changed between stretches is judged by the scope like any other, never as a change of the requirement.
        var task = await rig.LoadAsync();
        Assert.Empty(task.Reclassifications);
        Assert.Equal(approved, task.ApprovedWhat);
        Assert.Single(task.ImplementationRevisions);
    }

    [Fact]
    public async Task An_approved_WHAT_that_cannot_be_read_stops_the_run_without_reopening_or_working()
    {
        var rig = await ProposedAsync();
        await rig.ApproveAsync();
        rig.H.Workspace.FailDocuments = new IOException("locked");
        var sent = rig.H.Runtime.Sends.Count;

        var result = await rig.ContinueAsync();

        Assert.StartsWith("approved_what_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.H.Runtime.Sends.Count);
        Assert.Empty((await rig.LoadAsync()).Reclassifications);
    }

    [Fact]
    public async Task A_WHAT_edited_after_the_HOW_approval_is_reopened_not_bound_again()
    {
        var rig = await NewRigAsync(how: true);
        var h = rig.H;
        rig.Signals.OnTurn(1, WhatFixtures.Signal());
        rig.Signals.OnTurn(2, HowFixtures.Signal());
        rig.Signals.OnTurn(3, WhatFixtures.Signal());
        h.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        await rig.RunAsync();
        await rig.ApproveAsync();
        Assert.Equal(DirectRunStatus.AwaitingHow, (await rig.ContinueAsync()).Status);
        await h.Hows.ApproveAsync(Fixture.TaskOne, (await rig.PendingAsync()).Id, DirectHarness.WorkspacePath);
        Change(rig, "a delta edited");

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.AwaitingWhat, result.Status);
        await AssertReopenedByControllerAsync(rig, WhatFixtures.Delta);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_HOW_is_not_approved_once_the_approved_WHAT_drifted_and_nothing_is_recorded(bool unreadable)
    {
        var rig = await NewRigAsync(how: true);
        var h = rig.H;
        rig.Signals.OnTurn(1, WhatFixtures.Signal());
        rig.Signals.OnTurn(2, HowFixtures.Signal());
        h.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        await rig.RunAsync();
        await rig.ApproveAsync();
        await rig.ContinueAsync();
        var gate = await rig.PendingAsync();
        var recorded = h.Store.History(Fixture.TaskOne).Count;

        if (unreadable)
            h.Workspace.FailDocuments = new IOException("locked");
        else
            Change(rig, "a delta edited");

        var refused = await Assert.ThrowsAsync<GateRefusedException>(() => h.Hows.ApproveAsync(Fixture.TaskOne, gate.Id, DirectHarness.WorkspacePath));

        Assert.Equal(unreadable ? GateRefusal.WorkspaceUnavailable : GateRefusal.WhatChanged, refused.Reason);
        Assert.Equal(recorded, h.Store.History(Fixture.TaskOne).Count);
        Assert.Equal(gate, (await rig.LoadAsync()).PendingGate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_result_is_not_accepted_once_the_approved_WHAT_drifted(bool ignored)
    {
        var rig = await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired);

        if (ignored)
            rig.H.Workspace.Ignored.Add(WhatFixtures.Delta);

        await ProposedAsync(rig);
        await rig.ApproveAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames());
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.ContinueAsync()).Status);
        Change(rig, "a delta edited");
        var gate = await rig.PendingAsync();

        var refused = await Assert.ThrowsAsync<GateRefusedException>(
            () => new AcceptGateService(rig.H.Service, rig.H.Workspace).AcceptAsync(Fixture.TaskOne, gate.Id, Workspace));

        Assert.Equal(GateRefusal.WhatChanged, refused.Reason);
        var task = await rig.LoadAsync();
        Assert.Equal(gate, task.PendingGate);
        Assert.NotEqual(WorkflowState.Completed, task.WorkflowState);
    }

    [Fact]
    public async Task Nothing_judged_under_an_earlier_WHAT_stands_for_the_work_under_the_new_one()
    {
        var rig = await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired);
        rig.H.Workspace.Ignored.UnionWith([WhatFixtures.Proposal, WhatFixtures.Delta, Metadata, WhatFixtures.CurrentSpec]);
        await ProposedAsync(rig);
        await rig.ApproveAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames());
        await rig.ContinueAsync();
        var first = (await rig.LoadAsync()).CurrentImplementationRevision!;
        Change(rig, "a delta edited");
        await new AcceptGateService(rig.H.Service, rig.H.Workspace).RequestChangesAsync(Fixture.TaskOne, (await rig.PendingAsync()).Id, "The requirement moved.");
        rig.Signals.OnTurn(3, WhatFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        Assert.Equal(DirectRunStatus.AwaitingWhat, (await rig.ContinueAsync()).Status);
        Assert.Contains("The requirement moved.", rig.Prompt(3), StringComparison.Ordinal);   // what the person said is still passed on
        await rig.ApproveAsync();
        rig.Signals.OnTurn(4, NoChange());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var ran = rig.H.Verifier.Ran.Count;

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(ran + 1, rig.H.Verifier.Ran.Count);   // the same implementation is checked again under the new requirement
        var task = await rig.LoadAsync();
        Assert.Equal(first.Fingerprint, task.CurrentImplementationRevision!.Fingerprint);
        Assert.NotEqual(first.SemanticRevisionId, task.CurrentImplementationRevision.SemanticRevisionId);
    }

    [Fact]
    public async Task A_pending_review_is_not_started_on_an_approved_WHAT_that_drifted()
    {
        var rig = await ProposedAsync(await NewRigAsync(review: true));
        await rig.ApproveAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames(), DirectHarness.DoesNothing());
        Assert.NotEqual(DirectRunStatus.Completed, (await rig.ContinueAsync()).Status);   // the reviewer reported nothing
        var reviewers = rig.H.Runtime.Starts.Count(s => s.Purpose == AgentSessionPurpose.Review);
        Assert.True(reviewers > 0);
        Change(rig, "a delta edited");
        var sent = rig.H.Runtime.Sends.Count;
        rig.Signals.OnTurn(sent + 1, WhatFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        var result = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), rig.Baselines.Saved[^1].Baseline);

        Assert.True(result.Status == DirectRunStatus.AwaitingWhat, result.Reason);
        Assert.Equal(reviewers, rig.H.Runtime.Starts.Count(s => s.Purpose == AgentSessionPurpose.Review));
        await AssertReopenedByControllerAsync(rig, WhatFixtures.Delta);
    }

    // ---- turns that were never judged -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_turn_whose_start_cannot_be_kept_is_not_sent()
    {
        var rig = await NewRigAsync();
        rig.H.UnjudgedTurns.FailSave = new IOException("disk full");

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("turn_record_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.H.Runtime.Sends);
    }

    [Fact]
    public async Task Nobody_is_asked_to_work_while_a_kept_turn_cannot_be_read()
    {
        var rig = await ProposedAsync();
        await rig.ApproveAsync();
        rig.H.UnjudgedTurns.FailFind = new InvalidDataException("unreadable");
        var sent = rig.H.Runtime.Sends.Count;

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("turn_record_unreadable", result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.H.Runtime.Sends.Count);
    }

    [Fact]
    public async Task Current_truth_changed_by_a_reviewer_that_died_is_not_absorbed_by_the_retry()
    {
        var rig = await ProposedAsync(await NewRigAsync(review: true));
        await rig.ApproveAsync();
        rig.H.Runtime.Enqueue(rig.H.Renames(), DirectHarness.DoesNothing());
        var reviewing = false;
        rig.H.Runtime.OnWait = _ =>
        {
            if (rig.H.Runtime.Starts[^1].Purpose != AgentSessionPurpose.Review || reviewing)
                return Task.CompletedTask;

            reviewing = true;
            rig.Write(OtherSpec, "rewritten\n");

            throw new AgentRuntimeException("the reviewer pane crashed");
        };
        await rig.ContinueAsync();
        Assert.Equal(WorkflowState.Blocked, (await rig.LoadAsync()).WorkflowState);
        var sent = rig.H.Runtime.Sends.Count;
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        var result = await rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), rig.Baselines.Saved[^1].Baseline);

        Assert.True(result.Status == DirectRunStatus.SpecificationViolation, result.Reason);
        Assert.Contains(OtherSpec, result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.H.Runtime.Sends.Count);
    }

    /// <summary>
    /// The WHAT approved; the implementing turn then changes <paramref name="path"/> and never ends. Also gives what that turn started from as it would have been
    /// listed under <paramref name="listedUnder"/>.
    /// </summary>
    private static async Task<(Rig Rig, ImplementationState Before)> InterruptedImplementationAsync(string path, SpecificationLayout listedUnder)
    {
        var rig = await ProposedAsync();
        await rig.ApproveAsync();
        ImplementationState? before = null;
        rig.H.Runtime.OnWait = async _ =>
        {
            before = await rig.H.Workspace.CaptureWithSpecificationAsync(Workspace, listedUnder);
            rig.Write(path, "rewritten\n");

            throw new AgentRuntimeException("the agent process disappeared");
        };
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await rig.ContinueAsync();
        rig.H.Runtime.OnWait = null;
        Assert.Equal(WorkflowState.Blocked, (await rig.LoadAsync()).WorkflowState);

        return (rig, before!);
    }

    private static Task<DirectRunResult> RecoverAsync(Rig rig, ImplementationState? baseline = null)
        => rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), baseline ?? rig.Baselines.Saved[^1].Baseline);

    /// <summary>The recovery is refused for the record: nobody is started or asked anything, nothing but the block is recorded, and the record stays.</summary>
    private static async Task AssertUntrustedAsync(Rig rig, ImplementationState? baseline = null)
    {
        var kept = rig.H.UnjudgedTurns.Kept;
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        var events = rig.H.Store.History(Fixture.TaskOne).Count;
        var sent = rig.H.Runtime.Sends.Count;
        var started = rig.H.Runtime.Starts.Count;

        var result = await RecoverAsync(rig, baseline);

        Assert.True(result.Status == DirectRunStatus.ExecutionFailure, $"{result.Status}: {result.Reason}");
        Assert.StartsWith("turn_record_untrusted", result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.H.Runtime.Sends.Count);
        Assert.Equal(started, rig.H.Runtime.Starts.Count);
        var added = rig.H.Store.History(Fixture.TaskOne).Skip(events).Select(e => e.Payload);
        Assert.Equal(WorkflowState.Blocked, Assert.IsType<WorkflowStateChanged>(Assert.Single(added)).To);
        Assert.Same(kept, rig.H.UnjudgedTurns.Kept);
    }

    [Theory]
    [InlineData("openspec", "another-change", false)]
    [InlineData("specifications", null, true)]
    public async Task A_kept_turn_listed_under_another_layout_than_the_tasks_is_not_trusted(string root, string? change, bool currentTruth)
    {
        var elsewhere = new SpecificationLayout(root, change ?? WhatFixtures.Layout.ActiveChange);
        var (rig, before) = await InterruptedImplementationAsync(currentTruth ? OtherSpec : WhatFixtures.Delta, elsewhere);
        rig.H.UnjudgedTurns.Kept = new UnjudgedTurn(before, ApprovedSpecification.What);

        await AssertUntrustedAsync(rig);
    }

    [Fact]
    public async Task A_kept_turn_that_leaves_the_approved_WHAT_unprotected_is_not_trusted()
    {
        var (rig, before) = await InterruptedImplementationAsync(WhatFixtures.Delta, WhatFixtures.Layout);
        rig.H.UnjudgedTurns.Kept = new UnjudgedTurn(before, ApprovedSpecification.Nothing);

        await AssertUntrustedAsync(rig);
    }

    [Fact]
    public async Task A_kept_turn_that_claims_an_approved_WHAT_the_task_does_not_have_is_not_trusted()
    {
        var rig = await NewRigAsync();
        rig.H.Runtime.OnWait = _ => throw new AgentRuntimeException("the agent process disappeared");
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await rig.RunAsync();
        rig.H.Runtime.OnWait = null;
        rig.H.UnjudgedTurns.Kept = new UnjudgedTurn(rig.H.UnjudgedTurns.Kept!.Before, ApprovedSpecification.What);

        await AssertUntrustedAsync(rig, rig.Baselines.Original[^1].Baseline);
    }

    [Fact]
    public async Task A_kept_turn_that_agrees_with_the_task_is_judged_and_the_work_goes_on()
    {
        var (rig, _) = await InterruptedImplementationAsync("src/Notes.cs", WhatFixtures.Layout);
        Assert.NotNull(rig.H.UnjudgedTurns.Kept);
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await RecoverAsync(rig);

        Assert.True(result.Status == DirectRunStatus.Completed, result.Reason);
        Assert.Null(rig.H.UnjudgedTurns.Kept);
    }

    // ---- a task without a WHAT stage ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_task_without_a_WHAT_stage_has_no_gate_no_specification_files_and_one_turn_of_work()
    {
        var rig = await NewRigAsync(what: false);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await rig.RunAsync();

        Assert.Equal(DirectRunStatus.Completed, result.Status);
        Assert.Single(rig.H.Runtime.Sends);
        Assert.Empty((await rig.LoadAsync()).Gates);
        Assert.Empty(rig.H.Snapshots.Kept);
        Assert.DoesNotContain(rig.H.Workspace.Files.Keys, path => path.StartsWith("openspec/", StringComparison.Ordinal));
        Assert.DoesNotContain("WHAT set:", rig.Prompt(1), StringComparison.Ordinal);
    }
}
