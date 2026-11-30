using System.Text;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// The durable task context: a deterministic view of the task's own history, exact and complete, that calls nothing authority which is not in force, and its pages,
/// which together hold all of it.
/// </summary>
public sealed class TaskContextTests
{
    private const string Question = "Which dessert should the menu offer?";
    private const string Why = "The name is not in the repository.";
    private const string Answer = "Tiramisu.\n\n- not the \"classic\" one;   see <notes>.";
    private const string Evidence = "The checker rejects any call that is not routed through the audit log.";
    private const string EvidenceReason = "A person has to decide how it is routed.";
    private const string DesignFeedback = "Route it through the audit log only once.";
    private const string First = "Keep the alias for one release.";
    private const string Second = "Mention the rename in the changelog.";

    /// <summary>
    /// A question answered, evidence that adds a HOW, that HOW sent back and approved, changes requested twice and, before the second is worked on, the approved
    /// design changed under it.
    /// </summary>
    private static async Task<ContextRig> MixedAsync()
    {
        var rig = await ContextRig.CreateAsync();
        rig.Signals.OnTurn(1, new AgentClarificationSignal(Question, Why));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        await rig.RunAsync();
        await rig.AnswerAsync(Answer);

        rig.Signals.OnTurn(2, new AgentReclassificationSignal(Evidence, ReclassificationStage.How, EvidenceReason));
        rig.Signals.OnTurn(3, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing());
        Assert.Equal(DirectRunStatus.AwaitingHow, (await rig.ContinueAsync()).Status);
        await rig.H.Service.RequestChangesAsync(await rig.H.Service.LoadAsync(Fixture.TaskOne), await rig.PendingAsync(), DesignFeedback);

        rig.Signals.OnTurn(4, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        Assert.Equal(DirectRunStatus.AwaitingHow, (await rig.ContinueAsync()).Status);
        await rig.H.Hows.ApproveAsync(Fixture.TaskOne, await rig.PendingAsync(), DirectHarness.WorkspacePath);

        rig.H.Runtime.Enqueue(rig.H.Renames());
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.ContinueAsync()).Status);
        await rig.RequestChangesAsync(First);

        rig.H.Runtime.Enqueue(rig.H.Reworks());
        Assert.Equal(DirectRunStatus.AwaitingAcceptance, (await rig.ContinueAsync()).Status);
        await rig.RequestChangesAsync(Second);

        HowFixtures.Write(rig.H.Workspace, "Rewrite the greeting service.");
        rig.Signals.OnTurn(7, HowFixtures.Signal());
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing());
        Assert.Equal(DirectRunStatus.AwaitingHow, (await rig.ContinueAsync()).Status);

        return rig;
    }

    [Fact]
    public async Task The_history_holds_every_change_in_order_with_its_provenance_and_the_recorded_words()
    {
        var rig = await MixedAsync();
        var task = await rig.LoadAsync();

        var view = TaskContextProjector.Project(task);

        Assert.Equal(task.Id.Value, view.TaskId);
        Assert.Equal(DirectHarness.Intent, view.OriginalTask);
        Assert.Equal(task.CurrentSemanticRevision.Ordinal, view.SemanticRevision.Ordinal);
        Assert.Equal(
            [
                (TaskContextEntryKind.ClarificationAnswer, TaskContextSource.Person),
                (TaskContextEntryKind.NewEvidence, TaskContextSource.Agent),
                (TaskContextEntryKind.HowChangesRequested, TaskContextSource.Person),
                (TaskContextEntryKind.HowApproved, TaskContextSource.Person),
                (TaskContextEntryKind.RequestedChanges, TaskContextSource.Person),
                (TaskContextEntryKind.RequestedChanges, TaskContextSource.Person),
                (TaskContextEntryKind.NewEvidence, TaskContextSource.Controller),
            ],
            view.History.Select(e => (e.Kind, e.Source)));

        // One entry for every revision after the first, none rewritten.
        Assert.Equal(task.SemanticRevisions.Skip(1).Select(r => (r.Ordinal, r.Id.Value)), view.History.Select(e => (e.Ordinal, e.SemanticRevisionId)));

        var answer = view.History[0];
        Assert.Equal((Question, Why, Answer), (answer.Question, answer.QuestionReason, answer.Text));
        Assert.Equal(task.GateDecisions[0].GateId.Value, answer.GateId);

        var reported = view.History[1];
        Assert.Equal((Evidence, EvidenceReason, ReclassificationStage.How, false), (reported.Text, reported.Reason, reported.Stage!.Value, reported.InvalidatedApproval!.Value));

        Assert.Equal(DesignFeedback, view.History[2].Text);
        Assert.Equal(First, view.History[4].Text);
        Assert.Equal(Second, view.History[5].Text);
        Assert.True(view.History[6].InvalidatedApproval);
    }

    [Fact]
    public async Task An_approval_that_no_longer_holds_stays_in_the_history_and_is_not_presented_as_authority()
    {
        var rig = await MixedAsync();
        var task = await rig.LoadAsync();

        var view = TaskContextProjector.Project(task);

        Assert.Null(view.How);
        Assert.True(view.HowRequired);
        Assert.Equal(GateType.How, view.AwaitingDecision);
        var approved = view.History.Single(e => e.Kind == TaskContextEntryKind.HowApproved);
        Assert.False(approved.ApprovalInForce);

        var current = TaskContextText.Current(view);
        Assert.DoesNotContain(ContextRig.HowHeading, current, StringComparison.Ordinal);
        Assert.DoesNotContain(approved.ProposalIdentity!, current, StringComparison.Ordinal);
        Assert.Contains("A HOW is required for this task and none is approved.", current, StringComparison.Ordinal);

        var history = TaskContextText.History(view);
        Assert.Contains(approved.ProposalIdentity!, history, StringComparison.Ordinal);
        Assert.Contains("it is history, not authority", history, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_history_always_gives_the_same_view_and_it_survives_serialization_exactly()
    {
        var rig = await MixedAsync();

        var json = TaskReadModelJson.Serialize(TaskContextProjector.Project(await rig.LoadAsync()));
        var again = TaskReadModelJson.Serialize(TaskContextProjector.Project(await rig.LoadAsync()));
        var read = TaskReadModelJson.DeserializeContext(json);

        Assert.Equal(json, again);
        Assert.Equal(json, TaskReadModelJson.Serialize(read));
        Assert.Equal(Answer, read.History[0].Text);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task The_current_view_anchors_exactly_what_is_approved(bool what, bool how)
    {
        var rig = await ContextRig.CreateAsync(what: what, how: how);
        await rig.ApproveStagesAsync();
        var task = await rig.LoadAsync();

        var view = TaskContextProjector.Project(task);
        var text = TaskContextText.Current(view);

        Assert.Equal(task.ApprovedWhat?.Artifacts.Identity.Value, view.What?.Identity);
        Assert.Equal(task.ApprovedHow?.Artifacts.Identity.Value, view.How?.Identity);
        Assert.Equal((what, how), (view.What is not null, view.How is not null));
        Assert.Equal(what, text.Contains(ContextRig.WhatHeading, StringComparison.Ordinal));
        Assert.Equal(how, text.Contains(ContextRig.HowHeading, StringComparison.Ordinal));
        Assert.Equal(what || how, text.Contains("the files govern", StringComparison.Ordinal));
        Assert.Contains(DirectHarness.Intent, text, StringComparison.Ordinal);

        if (how)
            Assert.Equal(what, view.How!.WhatBasis is not null);

        if (how && !what)
            Assert.Contains("no artifact-backed WHAT is in force", text, StringComparison.Ordinal);

        foreach (var file in (view.What?.Files ?? []).Concat(view.How?.Files ?? []))
            Assert.Contains($"- {file.Path} ({file.Role}, {file.Digest})", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_task_nothing_changed_says_that_the_task_as_given_is_the_task()
    {
        var rig = await ContextRig.CreateAsync();

        var view = TaskContextProjector.Project(await rig.LoadAsync());

        Assert.Empty(view.History);
        Assert.Contains("the original task is the task", TaskContextText.Current(view), StringComparison.Ordinal);
        Assert.Null(TaskContextPages.Read(view, TaskContextPages.HistorySection).NextCursor);
    }

    // ---- pages -------------------------------------------------------------------------------------------------------------------

    /// <summary>A view with many long answers, projected from a task that really recorded them.</summary>
    private static async Task<TaskContextView> LongAsync(int answers)
    {
        var rig = await ContextRig.CreateAsync();
        var snapshot = await rig.H.Service.LoadAsync(Fixture.TaskOne);

        for (var n = 0; n < answers; n++)
        {
            snapshot = (await rig.H.Service.OpenClarifyGateAsync(snapshot, rig.H.Service.NewGateId(), new ClarificationRequest($"Question {n}?", "why", 1))).Snapshot;
            snapshot = (await rig.H.Service.AnswerClarificationAsync(snapshot, snapshot.Task.PendingGate!.Id, $"Answer {n:D3} {new string('a', 1_900)}")).Snapshot;
        }

        return TaskContextProjector.Project(snapshot.Task);
    }

    [Fact]
    public async Task The_pages_of_a_history_hold_every_entry_once_whole_and_in_order()
    {
        var view = await LongAsync(60);

        var pages = FakeTaskContext.ReadAll(view, TaskContextPages.HistorySection);

        Assert.True(pages.Count > 5, $"{pages.Count} pages");
        Assert.All(pages, page => Assert.True(page.Text.Length <= TaskContextPages.PageCharacters + 1_000, $"a page of {page.Text.Length} characters"));
        Assert.All(pages.SkipLast(1), page => Assert.Contains($"\"{page.NextCursor}\"", page.Text, StringComparison.Ordinal));

        var all = string.Join(Environment.NewLine, pages.Select(p => p.Text));
        var at = -1;

        foreach (var entry in view.History)
        {
            var rendered = TaskContextText.Entry(entry);
            var found = all.IndexOf(rendered, StringComparison.Ordinal);
            Assert.True(found > at, $"revision {entry.Ordinal} is missing or out of order");
            Assert.Equal(found, all.LastIndexOf(rendered, StringComparison.Ordinal));
            at = found;
        }
    }

    [Fact]
    public async Task A_history_can_be_read_on_from_any_revision()
    {
        var view = await LongAsync(8);
        var after = view.History[4].Ordinal;

        var pages = FakeTaskContext.ReadAll(view, TaskContextPages.HistorySection, $"history:{after}");
        var all = string.Join(Environment.NewLine, pages.Select(p => p.Text));

        Assert.All(view.History, entry => Assert.Equal(entry.Ordinal > after, all.Contains(TaskContextText.Entry(entry), StringComparison.Ordinal)));
        Assert.Contains("Nothing changed the meaning", TaskContextPages.Read(view, cursor: $"history:{view.History[^1].Ordinal}").Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_entry_longer_than_a_page_is_served_whole()
    {
        var view = await LongAsync(2);
        var huge = view.History[0] with { Text = new string('z', TaskContextPages.PageCharacters * 3) };
        var withHuge = view with { History = [huge, view.History[1]] };

        var pages = FakeTaskContext.ReadAll(withHuge, TaskContextPages.HistorySection);

        Assert.Equal(2, pages.Count);
        Assert.Contains(huge.Text!, pages[0].Text, StringComparison.Ordinal);
        Assert.Contains(view.History[1].Text!, pages[1].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("line of the task\n", 3_000)]
    [InlineData("\U0001F370", 20_000)]
    public async Task A_task_longer_than_a_page_is_read_whole_in_parts(string unit, int repeats)
    {
        var original = "x" + string.Concat(Enumerable.Repeat(unit, repeats));
        var view = (await LongAsync(1)) with { OriginalTask = original };

        var pages = FakeTaskContext.ReadAll(view);

        Assert.True(pages.Count > 1);
        var read = new StringBuilder();

        foreach (var page in pages)
        {
            var open = $"<<<{Environment.NewLine}";
            var start = page.Text.IndexOf(open, StringComparison.Ordinal) + open.Length;
            var part = page.Text[start..page.Text.LastIndexOf($"{Environment.NewLine}>>>", StringComparison.Ordinal)];

            Assert.False(char.IsLowSurrogate(part[0]));
            Assert.False(char.IsHighSurrogate(part[^1]));
            read.Append(part);
        }

        Assert.Equal(original, read.ToString());
        Assert.Contains(view.TaskId.ToString(), pages[0].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("transcript", null)]
    [InlineData(null, "task:0")]
    [InlineData(null, "task:999999")]
    [InlineData(null, "history:-1")]
    [InlineData(null, "history:two")]
    [InlineData(null, "../other-task")]
    [InlineData("current", "history:1")]
    [InlineData("history", "task:3")]
    public async Task Only_the_views_and_cursors_the_reader_gives_are_accepted(string? section, string? cursor)
    {
        var view = await LongAsync(1);

        Assert.Throws<ArgumentException>(() => TaskContextPages.Read(view, section, cursor));
    }
}
