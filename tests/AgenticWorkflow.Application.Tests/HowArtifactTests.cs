using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// The HOW as project files beside a WHAT: which files make it up, that it belongs to exactly that approved WHAT, what a gate and an approval bind, that nothing
/// is approved, relied on or accepted once the files say something else, and that agents are pointed at the design and never sent it.
/// </summary>
public sealed class HowArtifactTests
{
    private const string WorkerProfile = "local-worker";
    private const string Workspace = @"C:\fixture";
    private const string OtherSpec = "openspec/specs/farewell/spec.md";
    private const string OtherDesign = "openspec/specs/farewell/design.md";
    private const string UnrelatedDesign = "openspec/specs/unrelated/design.md";
    private const string Source = "src/Greeting.cs";
    private const string Body = "keep a forwarding alias for one release";

    private static readonly string Design = HowFixtures.Design;
    private static readonly string Tasks = $"{WhatFixtures.Change}/tasks.md";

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

        public async Task ApproveWhatAsync() => await H.Whats.ApproveAsync(Fixture.TaskOne, (await PendingAsync()).Id, Workspace);

        public async Task ApproveHowAsync() => await H.Hows.ApproveAsync(Fixture.TaskOne, (await PendingAsync()).Id, Workspace);

        /// <summary>The approval is refused, and the history and the open gate are exactly as before.</summary>
        public async Task<GateRefusal> ApprovalRefusedAsync()
        {
            var gate = await PendingAsync();
            var recorded = H.Store.History(Fixture.TaskOne).Count;

            var refused = await Assert.ThrowsAsync<GateRefusedException>(() => H.Hows.ApproveAsync(Fixture.TaskOne, gate.Id, Workspace));

            Assert.Equal(recorded, H.Store.History(Fixture.TaskOne).Count);
            Assert.Equal(gate, await PendingAsync());
            Assert.Null((await LoadAsync()).ApprovedHow);
            return refused.Reason;
        }

        public void Write(string path, string content = "written\n") => H.Workspace.Files[path] = content;

        public string Prompt(int turn) => H.Runtime.Sends[turn - 1].Prompt;
    }

    private static async Task<Rig> NewRigAsync(
        bool review = false,
        bool prove = false,
        bool currentDesign = true,
        AcceptanceRequirement acceptance = AcceptanceRequirement.NotRequired,
        ExecutionStrategy strategy = ExecutionStrategy.Adaptive)
    {
        var h = await DirectHarness.CreateAsync(
            acceptance: acceptance, whatRequired: true, howRequired: true, reviewRequired: review, reviewerProfile: review ? "claude-reviewer" : null,
            proveRequired: prove, proverProfile: prove ? "claude-prover" : null, strategy: strategy);
        h.Snapshot = (await h.Service.BindRoleAsync(
            h.Snapshot, DirectPathRoles.Worker, Fixture.Profile(WorkerProfile, "code_edit", "repository_tools", "fresh_context"), Fixture.Launch)).Snapshot;
        var rig = new Rig { H = h, Signals = new TurnSignals(h.Runtime), Conversations = new FakeConversationRuntime(h.Runtime) };
        rig.Baselines.Observe(h);

        WhatFixtures.Seed(h.Workspace);
        HowFixtures.Write(h.Workspace);
        rig.Write(WhatFixtures.CurrentSpec, "### Requirement: Greeting\n\nThe method SHALL be GetMeal().\n");
        rig.Write(OtherSpec, "### Requirement: Farewell\n");
        rig.Write(OtherDesign, "## Approach\n\nFarewells are static.\n");
        rig.Write(UnrelatedDesign, "## Approach\n\nUnrelated.\n");

        if (currentDesign)
            rig.Write(HowFixtures.CurrentDesign, "## Approach\n\nGreetings are static.\n");

        return rig;
    }

    /// <summary>The WHAT, relative to the current greeting specification, proposed and approved; then the HOW proposed, and its gate open.</summary>
    private static async Task<Rig> ProposedAsync(Rig? rig = null, params string[] baseDesigns)
    {
        rig ??= await NewRigAsync();
        rig.Signals.OnTurn(1, WhatFixtures.Signal(baseSpecs: WhatFixtures.CurrentSpec));
        rig.Signals.OnTurn(2, HowFixtures.Signal(baseDesigns: baseDesigns));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        await rig.RunAsync();
        await rig.ApproveWhatAsync();

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        return rig;
    }

    private static async Task<Rig> ApprovedAsync(Rig? rig = null)
    {
        rig = await ProposedAsync(rig);
        await rig.ApproveHowAsync();

        return rig;
    }

    private static AgentReviewSubmission ReviewPass() => new("PASS", "Complete.", [], null);

    private static AgentProveRequestSignal Contract()
        => new("Every caller must keep compiling.", [new AgentProofClaim("c1", "The method is named GetFood().", [new AgentProofEvidenceRequirement("verification", "tests")], "The tests pass.")]);

    private static AgentProofSubmission ProofPass()
        => new("The claim holds.", [new AgentProofClaimResult("c1", "pass", ["verification:tests"], "Established.")]);

    private static AgentNoChangeSignal NoChange() => new(NoChangeCategory.AlreadySatisfied, "The method already has the name.", Source);

    private static void Change(Rig rig, string what)
    {
        var files = rig.H.Workspace.Files;

        switch (what)
        {
            case "the design edited": files[Design] += "More.\n"; break;
            case "the design removed": files.Remove(Design); break;
            case "the current design edited": files[HowFixtures.CurrentDesign] += "More.\n"; break;
            case "the current design removed": files.Remove(HowFixtures.CurrentDesign); break;
            case "a current design added beside the base": rig.Write(HowFixtures.CurrentDesign); break;
            case "the declared design edited": files[OtherDesign] += "More.\n"; break;
            case "the requirement edited": files[WhatFixtures.Delta] += "More.\n"; break;
            case "an unrelated current design edited": files[UnrelatedDesign] += "More.\n"; break;
            case "a current design added elsewhere": rig.Write("openspec/specs/new/design.md"); break;
            case "the work list edited": rig.Write(Tasks); break;
            case "the line endings converted": files[Design] = files[Design].Replace("\n", "\r\n"); break;
            case "the requirement's line endings converted": files[WhatFixtures.Delta] = files[WhatFixtures.Delta].Replace("\n", "\r\n"); break;
            default: throw new ArgumentOutOfRangeException(nameof(what), what, "Unknown change.");
        }
    }

    // ---- which files make up a HOW ----------------------------------------------------------------------------------------------

    private static List<SpecificationDocument> Documents(params string[] paths)
        => [.. paths.Select(path =>
        {
            var bytes = Encoding.UTF8.GetBytes($"{path}\n");

            return new SpecificationDocument(path, WhatFixtures.Layout.Classify(path)!.Value, bytes, SpecificationContent.Of(bytes));
        })];

    private static List<SpecificationDocument> Tree()
        => Documents(
            WhatFixtures.CurrentSpec, HowFixtures.CurrentDesign, OtherSpec, OtherDesign, UnrelatedDesign,
            WhatFixtures.Proposal, WhatFixtures.Delta, $"{WhatFixtures.Change}/.openspec.yaml", Design, Tasks);

    private static HowBasis Basis(WhatArtifactSet what)
        => new(new SemanticRevisionId(Guid.NewGuid()), new WhatBasis(new GateId(Guid.NewGuid()), new SemanticRevisionId(Guid.NewGuid()), what.Identity));

    private static HowArtifactSet Compose(IReadOnlyList<SpecificationDocument> documents, string[] whatBases, params string[] baseDesigns)
    {
        var what = WhatSets.Compose(WhatFixtures.Layout, documents, whatBases).Set;

        return HowSets.Compose(WhatFixtures.Layout, Basis(what), documents, baseDesigns).Set;
    }

    [Fact]
    public void The_set_is_the_capability_design_and_the_current_design_of_that_capability_it_was_made_against()
    {
        var set = Compose(Tree(), [WhatFixtures.CurrentSpec]);

        Assert.Equal(new[] { HowFixtures.CurrentDesign, Design }.Order(StringComparer.Ordinal), set.Artifacts.Select(a => a.Path).Order(StringComparer.Ordinal));
        Assert.Equal(Design, set.Designs.Single().Path);
        Assert.Equal([HowFixtures.CurrentDesign], set.Base.Select(a => a.Path));
        Assert.Equal("greeting", Assert.Single(set.Targets).Capability);
        Assert.Empty(set.Dependencies);
    }

    [Fact]
    public void A_declared_current_design_takes_part_once_however_it_is_named_and_nothing_else_does()
    {
        var set = Compose(Tree(), [WhatFixtures.CurrentSpec], $"./{OtherDesign}", OtherDesign.Replace('/', '\\'), HowFixtures.CurrentDesign);

        Assert.Equal(
            new[] { Design, HowFixtures.CurrentDesign, OtherDesign }.Order(StringComparer.Ordinal),
            set.Artifacts.Select(a => a.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_design_that_builds_on_no_current_design_is_the_change_design_alone()
    {
        Assert.Equal([Design], Compose([.. Tree().Where(d => d.Path != HowFixtures.CurrentDesign)], []).Artifacts.Select(a => a.Path));                          // a new design
        Assert.Equal([Design], Compose([.. Tree().Where(d => d.Path != HowFixtures.CurrentDesign)], [WhatFixtures.CurrentSpec]).Artifacts.Select(a => a.Path));   // no current design to bind
    }

    [Theory]
    [InlineData("openspec/specs/greeting/spec.md")]
    [InlineData("openspec/specs/absent/design.md")]
    [InlineData("openspec/changes/other/design.md")]
    [InlineData("src/Greeting.cs")]
    [InlineData("../outside/design.md")]
    public void Only_an_existing_current_design_may_be_declared(string path)
    {
        var error = Assert.Throws<ArgumentException>(() => Compose(Tree(), [WhatFixtures.CurrentSpec], path));

        Assert.Contains("current design", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_without_a_design_or_with_an_empty_one_makes_no_HOW()
    {
        var missing = Assert.Throws<ArgumentException>(() => Compose([.. Tree().Where(d => d.Path != Design)], []));
        Assert.Contains("design.md", missing.Message, StringComparison.Ordinal);

        var bytes = " \r\n\t\n"u8.ToArray();
        var blank = new SpecificationDocument(Design, SpecificationArtifactRole.ChangeHow, bytes, SpecificationContent.Of(bytes));
        var empty = Assert.Throws<ArgumentException>(() => Compose([.. Tree().Where(d => d.Path != Design), blank], []));
        Assert.Contains(Design, empty.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_identity_belongs_to_the_approved_WHAT_it_was_designed_against()
    {
        var documents = Tree();
        var what = WhatSets.Compose(WhatFixtures.Layout, documents, []).Set;
        var basis = Basis(what);
        var approved = basis.What!;

        HowArtifactSet Against(HowBasis against) => HowSets.Compose(WhatFixtures.Layout, against, documents, []).Set;

        Assert.Equal(Against(basis).Identity, Against(basis).Identity);
        Assert.NotEqual(Against(basis).Identity, Against(new HowBasis(new SemanticRevisionId(Guid.NewGuid()), approved)).Identity);
        Assert.NotEqual(Against(basis).Identity, Against(new HowBasis(basis.Intent, new WhatBasis(new GateId(Guid.NewGuid()), approved.Revision, approved.Set))).Identity);
        Assert.NotEqual(Against(basis).Identity, Against(new HowBasis(basis.Intent, new WhatBasis(approved.Gate, new SemanticRevisionId(Guid.NewGuid()), approved.Set))).Identity);
        Assert.NotEqual(Against(basis).Identity, Against(new HowBasis(basis.Intent)).Identity);
    }

    // ---- what a gate binds ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_gate_binds_the_approved_WHAT_and_the_exact_files()
    {
        var rig = await ProposedAsync(null, OtherDesign);
        var task = await rig.LoadAsync();
        var offered = task.PendingGate!.How!;

        Assert.Equal(task.CurrentHowBasis, offered.Artifacts.Basis);
        Assert.Equal(task.ApprovedWhatBasis, offered.Artifacts.Basis.What);
        Assert.Equal(
            new[] { Design, HowFixtures.CurrentDesign, OtherDesign }.Order(StringComparer.Ordinal),
            offered.Artifacts.Artifacts.Select(a => a.Path).Order(StringComparer.Ordinal));

        foreach (var artifact in offered.Artifacts.Artifacts)
        {
            Assert.Equal(Digest(rig.H.Workspace.Files[artifact.Path]), artifact.BytesDigest);
            Assert.Equal(Encoding.UTF8.GetBytes(rig.H.Workspace.Files[artifact.Path]), await rig.H.Snapshots.ReadAsync(Fixture.TaskOne, artifact.BytesDigest));
        }
    }

    [Theory]
    [InlineData("the design edited")]
    [InlineData("the design removed")]
    [InlineData("the current design edited")]
    [InlineData("the current design removed")]
    [InlineData("the declared design edited")]
    public async Task Approval_is_refused_and_records_nothing_once_the_design_files_say_something_else(string change)
    {
        var rig = await ProposedAsync(null, OtherDesign);
        Change(rig, change);

        Assert.Equal(GateRefusal.HowChanged, await rig.ApprovalRefusedAsync());
    }

    [Fact]
    public async Task A_current_design_that_appears_beside_the_base_after_the_gate_opened_refuses_the_approval()
    {
        var rig = await ProposedAsync(await NewRigAsync(currentDesign: false));
        Change(rig, "a current design added beside the base");

        Assert.Equal(GateRefusal.HowChanged, await rig.ApprovalRefusedAsync());
    }

    [Theory]
    [InlineData("an unrelated current design edited")]
    [InlineData("a current design added elsewhere")]
    [InlineData("the work list edited")]
    [InlineData("the line endings converted")]
    [InlineData("the requirement's line endings converted")]
    public async Task What_the_set_does_not_hold_and_the_form_of_a_line_ending_leave_the_design_approvable(string change)
    {
        var rig = await ProposedAsync();
        var offered = (await rig.PendingAsync()).How!;
        Change(rig, change);

        await rig.ApproveHowAsync();

        Assert.Equal(offered, (await rig.LoadAsync()).ApprovedHow);
    }

    [Fact]
    public async Task Design_files_that_cannot_be_read_are_not_approved()
    {
        var rig = await ProposedAsync();
        rig.H.Workspace.FailDocuments = new IOException("locked");

        Assert.Equal(GateRefusal.WorkspaceUnavailable, await rig.ApprovalRefusedAsync());
    }

    [Theory]
    [InlineData("the design edited")]
    [InlineData("the requirement edited")]
    public async Task Files_that_change_while_the_gate_is_being_opened_never_reach_a_gate_unproposed(string change)
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, WhatFixtures.Signal(baseSpecs: WhatFixtures.CurrentSpec));
        rig.Signals.OnTurn(2, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        await rig.RunAsync();
        await rig.ApproveWhatAsync();
        rig.H.Snapshots.OnPreserve = () => Change(rig, change);

        var result = await rig.ContinueAsync(maxTurns: 1);

        Assert.NotEqual(DirectRunStatus.AwaitingHow, result.Status);
        var task = await rig.LoadAsync();
        Assert.DoesNotContain(task.Gates, g => g.Type == GateType.How);
        Assert.Null(task.ApprovedHow);
        Assert.False(task.MayImplement);
    }

    [Fact]
    public async Task A_design_that_changed_while_it_was_being_read_is_proposed_again_and_the_gate_binds_only_the_new_one()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, WhatFixtures.Signal(baseSpecs: WhatFixtures.CurrentSpec));
        rig.Signals.OnTurn(2, HowFixtures.Signal());
        rig.Signals.OnTurn(3, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        await rig.RunAsync();
        await rig.ApproveWhatAsync();
        rig.H.Snapshots.OnPreserve = () => Change(rig, "the design edited");

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        Assert.Contains("changed while the proposal was being read", rig.Prompt(3), StringComparison.Ordinal);
        var gate = await rig.PendingAsync();
        Assert.Equal(Digest(rig.H.Workspace.Files[Design]), gate.How!.Artifacts.Designs.Single().BytesDigest);
        Assert.Equal(2, gate.How.Turn);   // the second turn of the resumed session, not the first proposal
    }

    [Fact]
    public async Task A_design_whose_files_cannot_be_preserved_is_not_recorded()
    {
        var rig = await NewRigAsync();
        rig.Signals.OnTurn(1, WhatFixtures.Signal());
        rig.Signals.OnTurn(2, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        await rig.RunAsync();
        await rig.ApproveWhatAsync();
        rig.H.Snapshots.FailPreserve = new IOException("disk full");

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("how_snapshot_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain((await rig.LoadAsync()).Gates, g => g.Type == GateType.How);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Approval_is_refused_when_the_preserved_design_is_missing_or_altered(bool altered)
    {
        var rig = await ProposedAsync();
        var digest = (await rig.PendingAsync()).How!.Artifacts.Designs.Single().BytesDigest;

        if (altered)
            rig.H.Snapshots.Kept[digest] = "other"u8.ToArray();
        else
            rig.H.Snapshots.Kept.Remove(digest);

        Assert.Equal(GateRefusal.SnapshotUnavailable, await rig.ApprovalRefusedAsync());
    }

    [Fact]
    public async Task The_exact_design_an_approval_applied_to_can_be_read_after_the_files_changed()
    {
        var rig = await NewRigAsync();
        rig.Write(Design, "## Approach\r\n\r\nKept byte for byte.\r\n");
        var offered = rig.H.Workspace.Files.ToDictionary();
        await ApprovedAsync(rig);
        var approved = (await rig.LoadAsync()).ApprovedHow!;
        Change(rig, "the design removed");
        Change(rig, "the current design edited");

        foreach (var artifact in approved.Artifacts.Artifacts)
            Assert.Equal(Encoding.UTF8.GetBytes(offered[artifact.Path]), await rig.H.Snapshots.ReadAsync(Fixture.TaskOne, artifact.BytesDigest));
    }

    private static string Digest(string content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    // ---- the approved HOW is frozen ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Writing_the_design_permits_the_design_and_neither_the_implementation_the_WHAT_nor_a_current_design()
    {
        var rig = await ProposedAsync();
        var authoring = rig.H.Runtime.SendAuthorities[^1];

        Assert.True(authoring.Permits(Design));
        Assert.False(authoring.Permits(Source));
        Assert.False(authoring.Permits(WhatFixtures.Delta));
        Assert.False(authoring.Permits(HowFixtures.CurrentDesign));
    }

    [Theory]
    [InlineData("the design")]
    [InlineData("a current design of the set")]
    [InlineData("another current design")]
    public async Task Implementation_may_not_change_the_approved_design_or_current_truth(string target)
    {
        var path = target switch
        {
            "the design" => Design,
            "a current design of the set" => HowFixtures.CurrentDesign,
            _ => UnrelatedDesign,
        };

        foreach (var ignored in new[] { false, true })
        {
            var rig = await NewRigAsync();

            if (ignored)
                rig.H.Workspace.Ignored.Add(path);

            await ApprovedAsync(rig);
            rig.H.Runtime.Enqueue(new TurnScript(() =>
            {
                rig.H.Workspace.RenameToGetFood();
                rig.Write(path, "rewritten while implementing\n");
            }));

            var result = await rig.ContinueAsync();

            Assert.Equal(DirectRunStatus.SpecificationViolation, result.Status);
            Assert.Contains(path, result.Reason, StringComparison.Ordinal);
            Assert.False(rig.H.Runtime.SendAuthorities[^1].Permits(path));
            var task = await rig.LoadAsync();
            Assert.Empty(task.ImplementationRevisions);
            Assert.Empty(rig.H.Verifier.Ran);
        }
    }

    [Fact]
    public async Task Implementation_keeps_its_work_list_and_completes_under_the_approved_HOW()
    {
        var rig = await ApprovedAsync();
        var approved = (await rig.LoadAsync()).ApprovedHow;
        rig.H.Runtime.Enqueue(new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();
            rig.Write(Tasks, "- [x] rename, ignoring the design\n");
        }));

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(approved, (await rig.LoadAsync()).ApprovedHow);
    }

    [Fact]
    public async Task A_Worker_may_not_change_the_design_it_was_given()
    {
        var rig = await ApprovedAsync(await NewRigAsync(strategy: ExecutionStrategy.DelegateExecution));
        rig.Signals.OnTurn(3, new AgentDelegationSignal("Rename GetMeal() to GetFood()."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), new TurnScript(() =>
        {
            rig.H.Workspace.RenameToGetFood();
            rig.Write(Design, "the Worker's own design\n");
        }));

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.SpecificationViolation, result.Status);
        Assert.False(rig.H.Runtime.SendAuthorities[^1].Permits(Design));
        Assert.True(rig.H.Runtime.SendAuthorities[^1].Permits(Source));
    }

    // ---- who is told what -------------------------------------------------------------------------------------------------------

    private static void AssertAnchored(string prompt, WorkflowTask task)
    {
        var how = task.ApprovedHow!.Artifacts;

        Assert.Contains($"WHAT set: {task.ApprovedWhat!.Artifacts.Identity}", prompt, StringComparison.Ordinal);
        Assert.Contains($"Change: {how.Change.Directory}", prompt, StringComparison.Ordinal);
        Assert.Contains($"HOW set: {how.Identity}", prompt, StringComparison.Ordinal);
        var what = how.Basis.What!;
        Assert.Contains($"Designed against the approved WHAT {what.Set} (gate {what.Gate}, semantic revision {what.Revision})", prompt, StringComparison.Ordinal);

        foreach (var artifact in how.Artifacts)
        {
            Assert.Contains($"- {artifact.Path} (", prompt, StringComparison.Ordinal);
            Assert.Contains(artifact.TextDigest, prompt, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Body, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("approved-artifacts", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Primary_the_Worker_the_Reviewer_and_the_Prover_are_pointed_at_the_approved_design_and_never_sent_it()
    {
        var rig = await ApprovedAsync(await NewRigAsync(review: true, prove: true, strategy: ExecutionStrategy.DelegateExecution));
        rig.Signals.OnTurn(3, Contract(), new AgentDelegationSignal("Rename GetMeal() to GetFood()."));
        rig.Signals.OnTurn(5, ReviewPass());
        rig.Signals.OnTurn(6, ProofPass());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(
            [AgentSessionPurpose.Primary, AgentSessionPurpose.Worker, AgentSessionPurpose.Review, AgentSessionPurpose.Prove],
            rig.H.Runtime.Starts.Select(s => s.Purpose).ToArray());
        var task = await rig.LoadAsync();

        foreach (var turn in new[] { 3, 4, 5, 6 })
            AssertAnchored(rig.Prompt(turn), task);
    }

    [Fact]
    public async Task A_design_far_larger_than_a_message_could_carry_is_offered_approved_and_worked_on_by_reference()
    {
        var rig = await NewRigAsync();
        var large = string.Concat(Enumerable.Range(0, 20_000).Select(n => $"### Component {n}\n\nComponent {n} answers case {n} on its own.\n\n"));
        rig.Write(Design, large);
        Assert.True(large.Length > 1_000_000);

        await ApprovedAsync(rig);
        rig.H.Runtime.Enqueue(rig.H.Renames());
        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.All(rig.H.Runtime.Sends, send =>
        {
            Assert.DoesNotContain("answers case", send.Prompt, StringComparison.Ordinal);
            Assert.True(send.Prompt.Length < 20_000, $"A prompt of {send.Prompt.Length} characters.");
        });
    }

    // ---- drift after approval ---------------------------------------------------------------------------------------------------

    private static async Task AssertReopenedByControllerAsync(Rig rig, ReclassificationStage stage, string path)
    {
        var task = await rig.LoadAsync();
        var reclassification = Assert.Single(task.Reclassifications);

        Assert.Equal(ReclassificationOrigin.Controller, reclassification.Origin);
        Assert.Equal(stage, reclassification.Stage);
        Assert.Contains(path, reclassification.Evidence, StringComparison.Ordinal);
        Assert.Null(task.ApprovedHow);
        Assert.False(task.MayImplement);
    }

    [Theory]
    [InlineData("the design edited")]
    [InlineData("the current design edited")]
    public async Task An_approved_HOW_that_drifted_is_reopened_before_anyone_works_on_it_and_the_WHAT_stands(string change)
    {
        var rig = await ApprovedAsync();
        var what = (await rig.LoadAsync()).ApprovedWhat;
        Change(rig, change);
        rig.Signals.OnTurn(3, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        await AssertReopenedByControllerAsync(rig, ReclassificationStage.How, change == "the design edited" ? Design : HowFixtures.CurrentDesign);
        Assert.Equal(what, (await rig.LoadAsync()).ApprovedWhat);
        Assert.False(rig.H.Runtime.SendAuthorities[^1].Permits(Source));
        Assert.True(rig.H.Runtime.SendAuthorities[^1].Permits(Design));
        Assert.Empty(rig.H.Verifier.Ran);
    }

    [Theory]
    [InlineData("an unrelated current design edited")]
    [InlineData("the work list edited")]
    [InlineData("the line endings converted")]
    [InlineData("the requirement's line endings converted")]
    public async Task What_does_not_change_the_approved_HOW_does_not_reopen_it(string change)
    {
        var rig = await ApprovedAsync();
        var approved = (await rig.LoadAsync()).ApprovedHow;
        Change(rig, change);
        rig.H.Runtime.Enqueue(rig.H.Renames());

        await rig.ContinueAsync();

        var task = await rig.LoadAsync();
        Assert.Empty(task.Reclassifications);
        Assert.Equal(approved, task.ApprovedHow);
        Assert.Single(task.ImplementationRevisions);
    }

    [Fact]
    public async Task An_approved_HOW_does_not_outlive_its_WHAT_and_a_new_approval_of_the_WHAT_does_not_bring_it_back()
    {
        var rig = await ApprovedAsync();
        Change(rig, "the requirement edited");
        rig.Signals.OnTurn(3, WhatFixtures.Signal(baseSpecs: WhatFixtures.CurrentSpec));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        Assert.Equal(DirectRunStatus.AwaitingWhat, (await rig.ContinueAsync()).Status);
        await AssertReopenedByControllerAsync(rig, ReclassificationStage.What, WhatFixtures.Delta);
        await rig.ApproveWhatAsync();

        var task = await rig.LoadAsync();
        Assert.NotNull(task.ApprovedWhat);
        Assert.Null(task.ApprovedHow);
        Assert.False(task.MayImplement);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_result_is_not_accepted_once_the_approved_HOW_drifted(bool ignored)
    {
        var rig = await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired);

        if (ignored)
            rig.H.Workspace.Ignored.Add(Design);

        await ApprovedAsync(rig);
        rig.H.Runtime.Enqueue(rig.H.Renames());
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.ContinueAsync()).Status);
        Change(rig, "the design edited");
        var gate = await rig.PendingAsync();

        var refused = await Assert.ThrowsAsync<GateRefusedException>(
            () => new AcceptGateService(rig.H.Service, rig.H.Workspace).AcceptAsync(Fixture.TaskOne, gate.Id, Workspace));

        Assert.Equal(GateRefusal.HowChanged, refused.Reason);
        var task = await rig.LoadAsync();
        Assert.Equal(gate, task.PendingGate);
        Assert.NotEqual(WorkflowState.Completed, task.WorkflowState);
    }

    [Theory]
    [InlineData("the design edited", ReclassificationStage.How, "HOW")]
    [InlineData("the requirement edited", ReclassificationStage.What, "WHAT")]
    public async Task A_refused_acceptance_names_the_stage_that_requesting_changes_then_asks_to_be_approved_again(
        string change, ReclassificationStage reopened, string named)
    {
        var rig = await ApprovedAsync(await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired));
        rig.H.Runtime.Enqueue(rig.H.Renames());
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.ContinueAsync()).Status);
        Change(rig, change);
        var gate = await rig.PendingAsync();
        var acceptance = new AcceptGateService(rig.H.Service, rig.H.Workspace);

        var refused = await Assert.ThrowsAsync<GateRefusedException>(() => acceptance.AcceptAsync(Fixture.TaskOne, gate.Id, Workspace));

        Assert.EndsWith($"request changes to continue, which asks for the {named} to be approved again.", refused.Message, StringComparison.Ordinal);

        await acceptance.RequestChangesAsync(Fixture.TaskOne, gate.Id, "The files moved.");
        rig.Signals.OnTurn(4, reopened == ReclassificationStage.What ? WhatFixtures.Signal(baseSpecs: WhatFixtures.CurrentSpec) : HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var result = await rig.ContinueAsync();

        Assert.Equal(reopened == ReclassificationStage.What ? DirectRunStatus.AwaitingWhat : DirectRunStatus.AwaitingHow, result.Status);
        await AssertReopenedByControllerAsync(rig, reopened, reopened == ReclassificationStage.What ? WhatFixtures.Delta : Design);
        Assert.Equal(reopened == ReclassificationStage.How, (await rig.LoadAsync()).ApprovedWhat is not null);
    }

    [Fact]
    public async Task Nothing_judged_under_an_earlier_HOW_stands_for_the_work_under_the_new_one()
    {
        var rig = await NewRigAsync(acceptance: AcceptanceRequirement.HumanRequired);
        rig.H.Workspace.Ignored.UnionWith([Design, HowFixtures.CurrentDesign, WhatFixtures.Proposal, WhatFixtures.Delta, WhatFixtures.CurrentSpec]);
        await ApprovedAsync(rig);
        rig.H.Runtime.Enqueue(rig.H.Renames());
        await rig.ContinueAsync();
        var first = (await rig.LoadAsync()).CurrentImplementationRevision!;
        Change(rig, "the design edited");
        await new AcceptGateService(rig.H.Service, rig.H.Workspace).RequestChangesAsync(Fixture.TaskOne, (await rig.PendingAsync()).Id, "The design moved.");
        rig.Signals.OnTurn(4, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());

        var reproposed = await rig.ContinueAsync();

        Assert.True(reproposed.Status == DirectRunStatus.AwaitingHow, reproposed.Reason);
        await rig.ApproveHowAsync();
        rig.Signals.OnTurn(5, NoChange());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var ran = rig.H.Verifier.Ran.Count;

        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(ran + 1, rig.H.Verifier.Ran.Count);   // the same implementation is checked again under the new design
        var task = await rig.LoadAsync();
        Assert.Equal(first.Fingerprint, task.CurrentImplementationRevision!.Fingerprint);
        Assert.NotEqual(first.SemanticRevisionId, task.CurrentImplementationRevision.SemanticRevisionId);
    }

    [Fact]
    public async Task A_pending_review_is_not_started_on_an_approved_HOW_that_drifted()
    {
        var rig = await ApprovedAsync(await NewRigAsync(review: true));
        rig.H.Runtime.Enqueue(rig.H.Renames(), DirectHarness.DoesNothing());
        Assert.NotEqual(DirectRunStatus.Completed, (await rig.ContinueAsync()).Status);   // the reviewer reported nothing
        var reviewers = rig.H.Runtime.Starts.Count(s => s.Purpose == AgentSessionPurpose.Review);
        Assert.True(reviewers > 0);
        Change(rig, "the design edited");
        var sent = rig.H.Runtime.Sends.Count;
        rig.Signals.OnTurn(sent + 1, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        var result = await RecoverAsync(rig);

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        Assert.Equal(reviewers, rig.H.Runtime.Starts.Count(s => s.Purpose == AgentSessionPurpose.Review));
        await AssertReopenedByControllerAsync(rig, ReclassificationStage.How, Design);
    }

    [Fact]
    public async Task An_approved_HOW_that_cannot_be_read_stops_the_run_without_reopening_or_working()
    {
        var rig = await ApprovedAsync();
        rig.H.Workspace.FailDocuments = new IOException("locked");
        var sent = rig.H.Runtime.Sends.Count;

        var result = await rig.ContinueAsync();

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.Contains("_unavailable", result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.H.Runtime.Sends.Count);
        Assert.Empty((await rig.LoadAsync()).Reclassifications);
    }

    // ---- what a person may still do over a drifted design -----------------------------------------------------------------------

    [Fact]
    public async Task A_question_is_not_answered_over_an_approved_HOW_that_drifted_and_nothing_is_recorded()
    {
        var rig = await ApprovedAsync();
        rig.Signals.OnTurn(3, new AgentClarificationSignal("Which release drops the alias?", "The design does not say."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        Assert.Equal(DirectRunStatus.AwaitingClarification, (await rig.ContinueAsync()).Status);
        Change(rig, "the design edited");
        var question = await rig.PendingAsync();
        var recorded = rig.H.Store.History(Fixture.TaskOne).Count;

        var refused = await Assert.ThrowsAsync<GateRefusedException>(
            () => new ClarificationService(rig.H.Service, rig.H.Workspace).AnswerAsync(Fixture.TaskOne, question.Id, "The next one.", Workspace));

        Assert.Equal(GateRefusal.HowChanged, refused.Reason);
        Assert.Equal(recorded, rig.H.Store.History(Fixture.TaskOne).Count);
        Assert.Equal(question, await rig.PendingAsync());
    }

    [Fact]
    public async Task Changes_can_be_requested_to_a_design_that_drifted_and_the_next_proposal_binds_the_files_as_they_are()
    {
        var rig = await ProposedAsync();
        var offered = (await rig.PendingAsync()).How!;
        Change(rig, "the design edited");

        await new AcceptGateService(rig.H.Service, rig.H.Workspace).RequestChangesAsync(Fixture.TaskOne, (await rig.PendingAsync()).Id, "Offer what is there now.");
        rig.Signals.OnTurn(3, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var result = await rig.ContinueAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingHow, result.Reason);
        var next = (await rig.PendingAsync()).How!;
        Assert.NotEqual(offered.Artifacts.Identity, next.Artifacts.Identity);
        Assert.Equal(Digest(rig.H.Workspace.Files[Design]), next.Artifacts.Designs.Single().BytesDigest);
        await rig.ApproveHowAsync();
    }

    // ---- turns that were never judged -------------------------------------------------------------------------------------------

    private static Task<DirectRunResult> RecoverAsync(Rig rig)
        => rig.Runner().RecoverHumanInputAsync(Fixture.TaskOne, rig.Definition(), rig.Baselines.Saved[^1].Baseline);

    /// <summary>The HOW approved; the implementing turn then changes <paramref name="path"/> and never ends.</summary>
    private static async Task<Rig> InterruptedImplementationAsync(string path)
    {
        var rig = await ApprovedAsync();
        rig.H.Runtime.OnWait = _ =>
        {
            rig.Write(path, "rewritten\n");

            throw new AgentRuntimeException("the agent process disappeared");
        };
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await rig.ContinueAsync();
        rig.H.Runtime.OnWait = null;
        Assert.Equal(WorkflowState.Blocked, (await rig.LoadAsync()).WorkflowState);
        await new ContinuationRecoveryService(rig.H.Service).ResumeAsync(Fixture.TaskOne);

        return rig;
    }

    [Theory]
    [InlineData("the design")]
    [InlineData("a current design")]
    public async Task A_design_changed_by_a_turn_that_never_ended_is_not_absorbed_by_the_retry(string target)
    {
        var path = target == "the design" ? Design : UnrelatedDesign;
        var rig = await InterruptedImplementationAsync(path);
        var sent = rig.H.Runtime.Sends.Count;

        var result = await RecoverAsync(rig);

        Assert.True(result.Status == DirectRunStatus.SpecificationViolation, result.Reason);
        Assert.Contains(path, result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.H.Runtime.Sends.Count);
    }

    [Fact]
    public async Task A_kept_turn_that_leaves_the_approved_design_unprotected_is_not_trusted()
    {
        var rig = await InterruptedImplementationAsync(Design);
        rig.H.UnjudgedTurns.Kept = new UnjudgedTurn(rig.H.UnjudgedTurns.Kept!.Before, ApprovedSpecification.What);
        var sent = rig.H.Runtime.Sends.Count;

        var result = await RecoverAsync(rig);

        Assert.Equal(DirectRunStatus.ExecutionFailure, result.Status);
        Assert.StartsWith("turn_record_untrusted", result.Reason, StringComparison.Ordinal);
        Assert.Equal(sent, rig.H.Runtime.Sends.Count);
    }

    [Fact]
    public async Task A_turn_under_the_approved_HOW_that_did_nothing_protected_is_judged_and_the_work_goes_on()
    {
        var rig = await InterruptedImplementationAsync("src/Notes.cs");
        rig.H.Runtime.Enqueue(rig.H.Renames());

        var result = await RecoverAsync(rig);

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Null(rig.H.UnjudgedTurns.Kept);
        AssertAnchored(rig.H.Runtime.Sends[^1].Prompt, await rig.LoadAsync());
    }
}
