using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Proofs;
using AgenticWorkflow.Core.Reviews;
using AgenticWorkflow.Core.Revisions;
using Xunit.Abstractions;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// The durable work context: what a person and each agent session read of the work, projected from the task's state alone. Everything a message says about the work
/// can be read again from it, whatever the conversation still holds.
/// </summary>
public sealed class TaskWorkContextTests(ITestOutputHelper output)
{
    private const string Brief = "Rename GetMeal() to GetFood() in every source and test file.";
    private const string ClaimStatement = "No caller of GetMeal() is left behind.";
    private const string ReviewEvidence = "Callers of GetMeal() no longer compile.";
    private const string ProofFailure = "A caller of GetMeal() remains in the tests.";

    private static AgentProveRequestSignal Contract(params AgentProofClaim[] claims)
        => new(
            "Callers must keep compiling.",
            claims.Length > 0 ? claims : [new AgentProofClaim("c1", ClaimStatement, [new AgentProofEvidenceRequirement("verification", DirectHarness.TestsCheck.Value)], "The suite passes.")]);

    private static AgentReviewSubmission Changes(params AgentReviewFinding[] findings)
        => new(
            "CHANGES_REQUIRED",
            "One real defect.",
            findings.Length > 0 ? findings : [new AgentReviewFinding("Alias missing", ReviewEvidence, "Downstream builds break.", "Keep a forwarding GetMeal().", null)],
            null);

    private static AgentReviewSubmission Passes() => new("PASS", "Complete and correct.", [], null);

    private static AgentProofSubmission Proves(string verdict, string summary)
        => new("Judged claim by claim.", [new AgentProofClaimResult("c1", verdict, ["verification:tests"], summary)]);

    /// <summary>
    /// A delegated task with REVIEW and PROVE: contract (1), delegation (2), the Worker's work (3), a review requiring changes (4), the repair (5), a passing review
    /// (6), a failing proof (7), the repair (8), a passing review (9) and a passing proof (10).
    /// </summary>
    private static async Task<ContextRig> JudgedTwiceAsync()
    {
        var rig = await ContextRig.CreateAsync(review: true, prove: true, strategy: ExecutionStrategy.DelegateExecution);

        rig.Signals.OnTurn(1, Contract());
        rig.Signals.OnTurn(2, new AgentDelegationSignal(Brief));
        rig.Signals.OnTurn(4, Changes());
        rig.Signals.OnTurn(6, Passes());
        rig.Signals.OnTurn(7, Proves("fail", ProofFailure));
        rig.Signals.OnTurn(9, Passes());
        rig.Signals.OnTurn(10, Proves("pass", "Established."));
        rig.H.Runtime.Enqueue(
            DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), rig.H.Reworks(),
            DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Reworks(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        Assert.Equal(10, rig.Turns);
        return rig;
    }

    private static string WorkText(TaskContextView view)
        => string.Join(Environment.NewLine, FakeTaskContext.ReadAll(view, TaskContextPages.WorkSection).Select(p => p.Text));

    private static string Line(string prompt, string start)
        => prompt.Split(Environment.NewLine).Last(l => l.StartsWith(start, StringComparison.Ordinal))[start.Length..];

    // ---- the work as the history holds it -------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_work_of_a_completed_task_is_projected_from_its_history_and_the_run_settings_alone()
    {
        var rig = await JudgedTwiceAsync();
        var task = await rig.LoadAsync();

        var view = TaskContextProjector.Project(task, rig.Definition());
        var work = view.Work!;

        Assert.Null(view.Session);
        Assert.Equal(task.CurrentImplementationRevision!.Id.Value, work.Implementation!.Id);
        Assert.True(work.Implementation.TargetsCurrentSemantics);
        Assert.Equal(task.CurrentVerification!.Id.Value, work.Verification!.Id);
        Assert.Equal(ClaimStatement, Assert.Single(work.ProofContract!.Claims).Statement);
        Assert.Equal((ReviewVerdict.Pass, true, false), (work.Review!.Verdict, work.Review.IsCurrent, work.ReviewFindingsOpen));
        Assert.Equal((ProofVerdict.Pass, true, false), (work.Proof!.Verdict, work.Proof.IsCurrent, work.ProofFindingsOpen));
        Assert.Empty(work.Review.ReviewerCommands);
        Assert.Equal(Brief, work.Delegation!.Brief);
        Assert.Equal(rig.Definition().WorkspacePath, work.Rules.Workspace);
        Assert.Contains(work.Rules.Checks, c => c.Id == DirectHarness.TestsCheck.Value);
        Assert.Equal(AgentSessionPurpose.Worker, work.Holder!.Role);

        var text = WorkText(view);
        Assert.All(
            new[] { Brief, ClaimStatement, work.Implementation.Fingerprint, work.Verification.Id.ToString(), work.Review.Id.ToString() },
            fact => Assert.Contains(fact, text, StringComparison.Ordinal));
        Assert.Contains("The work is with the Worker", text, StringComparison.Ordinal);
        Assert.DoesNotContain(ReviewEvidence, text, StringComparison.Ordinal);
        Assert.DoesNotContain(ProofFailure, text, StringComparison.Ordinal);

        var json = TaskReadModelJson.Serialize(view);
        Assert.Equal(json, TaskReadModelJson.Serialize(TaskReadModelJson.DeserializeContext(json)));
        Assert.Equal(json, TaskReadModelJson.Serialize(TaskContextProjector.Project(await rig.LoadAsync(), rig.Definition())));
    }

    [Fact]
    public async Task A_task_with_no_work_yet_says_so_and_names_who_holds_it()
    {
        var h = await DirectHarness.CreateAsync();

        var view = TaskContextProjector.Project(await h.ReloadAsync(), h.Definition());
        var work = view.Work!;

        Assert.Null(work.Implementation);
        Assert.Null(work.Verification);
        Assert.Null(work.ProofContract);
        Assert.Null(work.Review);
        Assert.Null(work.Proof);
        Assert.Null(work.Delegation);
        Assert.Equal((AgentSessionPurpose.Primary, WriteAuthorityKind.Implementation), (work.Holder!.Role, work.Holder.Authority.Kind));
        Assert.Contains("No implementation revision is recorded.", WorkText(view), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Evidence_of_an_earlier_meaning_is_never_presented_as_current()
    {
        var rig = await JudgedTwiceAsync();
        await rig.RequestChangesAsync("Keep the alias.");

        var view = TaskContextProjector.Project(await rig.LoadAsync(), rig.Definition());
        var work = view.Work!;

        Assert.False(work.Implementation!.TargetsCurrentSemantics);
        Assert.Null(work.Verification);
        Assert.Null(work.ProofContract);
        Assert.True(work.ProofContractMissing);
        Assert.False(work.Review!.IsCurrent);
        Assert.False(work.Proof!.IsCurrent);
        Assert.False(work.ReviewFindingsOpen || work.ProofFindingsOpen);
        Assert.Null(work.Delegation);
        Assert.Null(work.HandedBack);

        var text = WorkText(view);
        Assert.Contains("so this implementation is not current", text, StringComparison.Ordinal);
        Assert.Contains("No verification describes the current implementation.", text, StringComparison.Ordinal);
        Assert.Contains("It describes an earlier state", text, StringComparison.Ordinal);
        Assert.DoesNotContain(ClaimStatement, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_findings_and_a_handback_are_part_of_the_work_while_they_stand()
    {
        var rig = await JudgedTwiceAsync();

        // The turn that repairs the review, and the one that repairs the proof.
        var review = rig.ReadableAt(5).Work!;
        var proof = rig.ReadableAt(8).Work!;

        Assert.True(review.ReviewFindingsOpen);
        Assert.Contains(ReviewEvidence, WorkText(rig.ReadableAt(5)), StringComparison.Ordinal);
        Assert.True(proof.ProofFindingsOpen);
        Assert.False(proof.ReviewFindingsOpen);
        Assert.Contains(ProofFailure, WorkText(rig.ReadableAt(8)), StringComparison.Ordinal);

        var handed = await ContextRig.CreateAsync(strategy: ExecutionStrategy.DelegateExecution);
        handed.Signals.OnTurn(1, new AgentDelegationSignal(Brief));
        handed.Signals.OnTurn(2, new AgentHandbackSignal("The brief is too narrow."));
        handed.Signals.OnTurn(3, new AgentDelegationSignal("Rename it, tests included."));
        handed.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), handed.H.Renames());
        var result = await handed.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        var primary = handed.ReadableAt(3);
        Assert.Equal("The brief is too narrow.", primary.Work!.HandedBack!.HandbackReason);
        Assert.Null(primary.Work.Delegation);
        Assert.Contains(Brief, WorkText(primary), StringComparison.Ordinal);

        var worker = handed.ReadableAt(4);
        Assert.Equal("Rename it, tests included.", worker.Work!.Delegation!.Brief);
        Assert.Contains("The brief is too narrow.", WorkText(worker), StringComparison.Ordinal);
        Assert.DoesNotContain(Brief, WorkText(worker), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_no_change_conclusion_is_shown_only_while_it_describes_the_task()
    {
        var rig = await ContextRig.CreateAsync();
        rig.H.Workspace.RenameToGetFood();
        rig.Signals.OnTurn(1, new AgentNoChangeSignal(NoChangeCategory.AlreadySatisfied, "The method already has the new name.", "git grep finds only GetFood()."));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        var result = await rig.RunAsync();
        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);

        var concluded = TaskContextProjector.Project(await rig.LoadAsync(), rig.Definition());
        Assert.Equal("git grep finds only GetFood().", concluded.Work!.Implementation!.NoChange!.Evidence);
        Assert.Contains("git grep finds only GetFood().", WorkText(concluded), StringComparison.Ordinal);

        await rig.RequestChangesAsync("Keep the alias.");

        var later = TaskContextProjector.Project(await rig.LoadAsync(), rig.Definition());
        Assert.Null(later.Work!.Implementation!.NoChange);
        Assert.DoesNotContain("git grep finds only GetFood().", WorkText(later), StringComparison.Ordinal);
    }

    // ---- what each session is ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Each_session_reads_its_own_role_assignment_and_write_authority_and_only_what_its_role_works_from()
    {
        var rig = await JudgedTwiceAsync();

        void Is(int turn, AgentSessionPurpose role, WriteAuthorityKind authority)
        {
            var view = rig.ReadableAt(turn);

            Assert.Equal(role, view.Session!.Role);
            Assert.Equal(authority, view.Session.Authority.Kind);
            Assert.Null(view.Work!.Holder);
            Assert.Contains(view.Session.Assignment, WorkText(view), StringComparison.Ordinal);
            Assert.Contains(view.Session.Authority.MayChange, WorkText(view), StringComparison.Ordinal);
        }

        // Writing the contract, the Primary changes nothing; as a delegating Primary it implements nothing either.
        Is(1, AgentSessionPurpose.Primary, WriteAuthorityKind.None);
        Is(2, AgentSessionPurpose.Primary, WriteAuthorityKind.None);
        Is(3, AgentSessionPurpose.Worker, WriteAuthorityKind.Implementation);
        Is(4, AgentSessionPurpose.Review, WriteAuthorityKind.None);
        Is(5, AgentSessionPurpose.Worker, WriteAuthorityKind.Implementation);
        Is(7, AgentSessionPurpose.Prove, WriteAuthorityKind.None);

        var worker = rig.ReadableAt(3);
        Assert.Equal(Brief, worker.Work!.Delegation!.Brief);
        Assert.Contains("You are the Worker", WorkText(worker), StringComparison.Ordinal);
        Assert.Null(worker.Session!.ChangedPaths);

        var reviewer = rig.ReadableAt(6);
        Assert.Null(reviewer.Work!.ProofContract);
        Assert.Null(reviewer.Work.Delegation);
        Assert.Null(reviewer.Work.HandedBack);
        Assert.NotEmpty(reviewer.Session!.ChangedPaths!);
        var reviewed = WorkText(reviewer);
        Assert.Contains("You are the independent REVIEWER", reviewed, StringComparison.Ordinal);
        Assert.Contains("you do not implement", reviewed, StringComparison.Ordinal);
        Assert.Contains(ReviewEvidence, reviewed, StringComparison.Ordinal);
        Assert.DoesNotContain(ClaimStatement, reviewed, StringComparison.Ordinal);
        Assert.DoesNotContain(Brief, reviewed, StringComparison.Ordinal);

        var prover = rig.ReadableAt(10);
        var proved = WorkText(prover);
        Assert.Equal(ClaimStatement, Assert.Single(prover.Work!.ProofContract!.Claims).Statement);
        Assert.Null(prover.Work.Delegation);
        Assert.Contains("You are the independent PROVER", proved, StringComparison.Ordinal);
        Assert.Contains($"citing `review:{prover.Work.Review!.Id}`", proved, StringComparison.Ordinal);
        Assert.Contains(ProofFailure, proved, StringComparison.Ordinal);
        Assert.DoesNotContain(Brief, proved, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_writing_a_specification_reads_that_it_may_change_those_files_only_and_where_they_are()
    {
        var rig = await ContextRig.CreateAsync(what: true);
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await rig.RunAsync();

        var view = rig.ReadableAt(1);
        var work = WorkText(view);

        Assert.Equal(WriteAuthorityKind.Specification, view.Session!.Authority.Kind);
        Assert.False(view.Work!.ImplementationPermitted);
        Assert.Contains(view.Work.Rules.SpecificationChange!, view.Session.Guidance, StringComparison.Ordinal);
        Assert.Contains(Line(rig.Prompt(1), "What you may change: "), work, StringComparison.Ordinal);
    }

    // ---- losing the conversation --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Whatever_a_message_says_about_the_work_can_be_read_again_from_the_session_that_was_sent_it()
    {
        var rig = await JudgedTwiceAsync();

        for (var turn = 1; turn <= rig.Turns; turn++)
        {
            var prompt = rig.Prompt(turn);
            var view = rig.ReadableAt(turn);
            var work = WorkText(view);

            Assert.Contains(Line(prompt, "Your assignment now: "), work, StringComparison.Ordinal);
            Assert.Contains(Line(prompt, "What you may change: "), work, StringComparison.Ordinal);
            Assert.All(rig.Definition().Checks, check => Assert.Contains(check.Id.Value, work, StringComparison.Ordinal));

            foreach (var fact in new[] { Brief, ClaimStatement, ReviewEvidence, ProofFailure })
            {
                if (prompt.Contains(fact, StringComparison.Ordinal))
                    Assert.True(work.Contains(fact, StringComparison.Ordinal), $"turn {turn} was sent '{fact}' and cannot read it");
            }

            if (view.Work!.Implementation is { } implementation && prompt.Contains(implementation.Id.ToString(), StringComparison.Ordinal))
                Assert.Contains(implementation.Id.ToString(), work, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_Worker_that_lost_its_first_briefing_is_oriented_by_its_next_message_and_reads_the_rest()
    {
        var rig = await ContextRig.CreateAsync(strategy: ExecutionStrategy.DelegateExecution);
        rig.Signals.OnTurn(1, new AgentDelegationSignal(Brief));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.LeavesUnfinished(), rig.H.Renames());
        var result = await rig.RunAsync();
        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);

        var repair = rig.Prompt(3);
        Assert.Contains(AgentTaskContextReader.ToolName, repair, StringComparison.Ordinal);
        Assert.Contains($"\"{TaskContextPages.WorkSection}\"", repair, StringComparison.Ordinal);

        var view = rig.ReadableAt(3);
        Assert.Contains(Brief, WorkText(view), StringComparison.Ordinal);
        Assert.Contains("You are the Worker", WorkText(view), StringComparison.Ordinal);
        Assert.Contains(view.OriginalTask, string.Concat(FakeTaskContext.ReadAll(view).Select(p => p.Text)), StringComparison.Ordinal);
    }

    // ---- size ------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_large_contract_and_findings_are_read_in_pages_and_not_repeated_in_every_message()
    {
        var claims = Enumerable.Range(1, ProofContract.MaxClaims)
            .Select(n => new AgentProofClaim($"c{n}", $"Statement {n}: {new string('s', 600)} end {n}.", [new AgentProofEvidenceRequirement("verification", DirectHarness.TestsCheck.Value)], $"Criterion {n}: {new string('k', 600)}."))
            .ToArray();
        var findings = Enumerable.Range(1, ReviewReport.MaxFindings)
            .Select(n => new AgentReviewFinding($"Finding {n}", $"Evidence {n}: {new string('e', 800)} end {n}.", "It breaks.", "Repair it.", null))
            .ToArray();
        var rig = await ContextRig.CreateAsync(review: true, prove: true);
        rig.Signals.OnTurn(1, Contract(claims));
        rig.Signals.OnTurn(3, Changes(findings));
        rig.Signals.OnTurn(6, Passes());
        rig.Signals.OnTurn(7, new AgentProofSubmission("All hold.", [.. claims.Select(c => new AgentProofClaimResult(c.Id, "pass", ["verification:tests"], "Established."))]));
        var breaks = new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] += " // GetMeal");
        var repairs = new TurnScript(() => rig.H.Workspace.Files["src/Greeting.cs"] = rig.H.Workspace.Files["src/Greeting.cs"].Replace("GetMeal", "repaired"));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), breaks, repairs, DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var result = await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        var view = rig.ReadableAt(4);
        var pages = FakeTaskContext.ReadAll(view, TaskContextPages.WorkSection);
        var read = string.Concat(pages.Select(p => p.Text));
        output.WriteLine($"SIZE large work: {read.Length} characters in {pages.Count} pages, largest {pages.Max(p => p.Text.Length)}");

        Assert.True(pages.Count > 1, $"{pages.Count} page(s)");
        Assert.All(pages, p => Assert.True(p.Text.Length <= TaskContextPages.PageCharacters + 500, $"a page of {p.Text.Length} characters"));

        foreach (var fact in claims.Select(c => c.Statement).Concat(findings.Select(f => f.Evidence)))
        {
            var at = read.IndexOf(fact, StringComparison.Ordinal);
            Assert.True(at >= 0, $"cannot read {fact[..12]}");
            Assert.Equal(at, read.LastIndexOf(fact, StringComparison.Ordinal));
        }

        // The message that follows the findings says what is new and repeats neither them nor the contract.
        var followUp = rig.Prompt(5);
        output.WriteLine($"SIZE follow-up over a large contract: {followUp.Length} characters");
        Assert.All(claims, c => Assert.DoesNotContain(c.Statement, followUp, StringComparison.Ordinal));
        Assert.All(findings, f => Assert.DoesNotContain(f.Evidence, followUp, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cursor_of_the_work_is_refused_once_the_work_has_changed()
    {
        var rig = await JudgedTwiceAsync();
        var first = rig.ReadableAt(5);
        var long1 = first with { Work = first.Work! with { Rules = first.Work.Rules with { OperatingNotes = new string('n', TaskContextPages.PageCharacters) } } };
        var cursor = TaskContextPages.Read(long1, TaskContextPages.WorkSection).NextCursor!;

        Assert.NotNull(TaskContextPages.Read(long1, TaskContextPages.WorkSection, cursor));
        Assert.NotNull(TaskContextPages.Read(long1, cursor: cursor));

        var moved = long1 with { Work = long1.Work! with { ReviewFindingsOpen = false } };
        var refused = Assert.Throws<ArgumentException>(() => TaskContextPages.Read(moved, TaskContextPages.WorkSection, cursor));

        Assert.Contains("The work changed", refused.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => TaskContextPages.Read(long1, TaskContextPages.HistorySection, cursor));
        Assert.Throws<ArgumentException>(() => TaskContextPages.Read(long1, TaskContextPages.WorkSection, "work:1"));
        Assert.Throws<ArgumentException>(() => TaskContextPages.Read(long1 with { Work = null }, TaskContextPages.WorkSection));
    }
}
