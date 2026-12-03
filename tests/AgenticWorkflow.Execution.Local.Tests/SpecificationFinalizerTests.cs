using System.Text;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Execution.Local.Tests;

/// <summary>
/// The crash model of finalization over a real directory: preparing changes nothing, and once promotion starts it only moves forward. A promotion that a crash
/// interrupted anywhere is completed by repeating it, to exactly the accepted bytes, and nothing is ever overwritten that is neither the before-state nor the accepted state.
/// </summary>
public sealed class SpecificationFinalizerTests : IDisposable
{
    private const string ChangeName = "aw-0001";
    private const string Spec = "openspec/specs/feature/spec.md";
    private const string Design = "openspec/specs/feature/design.md";
    private const string Created = "openspec/specs/billing/spec.md";
    private const string Active = "openspec/changes/" + ChangeName;
    private const string Archive = "openspec/changes/archive/" + ChangeName;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "aw-finalizer-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly string _journal;
    private readonly List<string> _checkpoints = [];
    private readonly LocalSpecificationFinalizer _finalizer;
    private readonly SpecificationChange _change = new("openspec", ChangeName);

    private sealed class SimulatedCrash : Exception;

    private string? _crashAt;

    public SpecificationFinalizerTests()
    {
        _finalizer = new LocalSpecificationFinalizer(checkpoint =>
        {
            _checkpoints.Add(checkpoint);

            if (checkpoint == _crashAt)
                throw new SimulatedCrash();
        });

        _journal = Path.Combine(_root, "..", Path.GetFileName(_root) + "-journal");
        _journal = Path.GetFullPath(_journal);

        Write(Spec, "old spec\n");
        Write(Design, "old design\n");
        Write($"{Active}/proposal.md", "why\n");
        Write($"{Active}/specs/feature/spec.md", "delta\n");
        Write($"{Active}/tasks.md", "- [ ] work\n");
    }

    public void Dispose()
    {
        foreach (var directory in new[] { _root, _journal })
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), content);
    }

    private string Read(string relative) => File.ReadAllText(Full(relative));

    private bool Exists(string relative) => File.Exists(Full(relative)) || Directory.Exists(Full(relative));

    private static string Digest(string text) => SpecificationContent.Of(Encoding.UTF8.GetBytes(text)).BytesDigest;

    private FinalizationFile Replace(string path, string before, string after, FinalizationFileRole role = FinalizationFileRole.What)
        => new(path, "feature", role, FinalizationFileKind.Replace, Digest(before), Digest(after), Encoding.UTF8.GetBytes(after));

    private FinalizationFile Create(string path, string after)
        => new(path, "billing", FinalizationFileRole.What, FinalizationFileKind.Create, null, Digest(after), Encoding.UTF8.GetBytes(after));

    private FinalizationPlan Plan(params FinalizationFile[] files) => new(_change, "what-x", null, files, [], []);

    private FinalizationPlan DefaultPlan() => Plan(Replace(Spec, "old spec\n", "new spec\n"), Replace(Design, "old design\n", "new design\n", FinalizationFileRole.How), Create(Created, "billing\n"));

    private Task Prepare(FinalizationPlan plan) => _finalizer.PrepareAsync(_root, _journal, plan, "task", "gate");

    private async Task Finalize(FinalizationPlan plan)
    {
        await Prepare(plan);
        await _finalizer.PromoteAsync(_journal);
    }

    /// <summary>The process dies at <paramref name="checkpoint"/> while promoting; what is on disk then is what a recovery starts from.</summary>
    private async Task CrashAt(FinalizationPlan plan, string checkpoint)
    {
        await Prepare(plan);
        _crashAt = checkpoint;

        await Assert.ThrowsAsync<SimulatedCrash>(() => _finalizer.PromoteAsync(_journal));

        _crashAt = null;
    }

    private const string AcceptedSpec = "new spec\n";

    /// <summary>Everything under the workspace as path and text.</summary>
    private SortedDictionary<string, string> Tree()
        => new(
            Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(_root, f).Replace('\\', '/'), File.ReadAllText),
            StringComparer.Ordinal);

    [Fact]
    public async Task Preparing_changes_nothing_in_the_workspace()
    {
        var before = Tree();

        await Prepare(DefaultPlan());

        Assert.Equal(before, Tree());
        Assert.True(await _finalizer.HasJournalAsync(_journal));
        Assert.Empty(_checkpoints);
    }

    [Fact]
    public async Task Promoting_writes_every_file_then_archives_the_change_with_its_receipt()
    {
        await Finalize(DefaultPlan());

        Assert.Equal("new spec\n", Read(Spec));
        Assert.Equal("new design\n", Read(Design));
        Assert.Equal("billing\n", Read(Created));
        Assert.False(Exists(Active));
        Assert.Equal("why\n", Read($"{Archive}/proposal.md"));
        Assert.Equal("delta\n", Read($"{Archive}/specs/feature/spec.md"));
        Assert.Equal("- [ ] work\n", Read($"{Archive}/tasks.md"));
        Assert.Contains("finalization-sha256:", Read($"{Archive}/{LocalSpecificationFinalizer.ReceiptName}"));
        Assert.Equal(
            new[] { $"{LocalSpecificationFinalizer.PromotedCheckpoint}{Spec}", $"{LocalSpecificationFinalizer.PromotedCheckpoint}{Created}", $"{LocalSpecificationFinalizer.PromotedCheckpoint}{Design}" }.Order().ToArray(),
            _checkpoints.Where(c => c.StartsWith(LocalSpecificationFinalizer.PromotedCheckpoint, StringComparison.Ordinal)).Order().ToArray());
        Assert.Equal(new[] { LocalSpecificationFinalizer.ArchivedCheckpoint, LocalSpecificationFinalizer.VerifiedCheckpoint }, _checkpoints.TakeLast(2).ToArray());

        await _finalizer.DiscardAsync(_journal);

        Assert.False(Directory.Exists(_journal));
        Assert.Equal("new spec\n", Read(Spec));
    }

    [Fact]
    public async Task A_file_the_accepted_change_leaves_as_it_is_is_not_written()
    {
        var unchanged = new FinalizationFile(Design, "feature", FinalizationFileRole.How, FinalizationFileKind.Unchanged, Digest("old design\n"), Digest("old design\n"), Encoding.UTF8.GetBytes("old design\n"));
        var before = File.GetLastWriteTimeUtc(Full(Design));

        await Finalize(Plan(Replace(Spec, "old spec\n", "new spec\n"), unchanged));

        Assert.Equal(before, File.GetLastWriteTimeUtc(Full(Design)));
        Assert.Equal("new spec\n", Read(Spec));
    }

    [Fact]
    public async Task A_destination_that_changed_after_the_plan_is_a_conflict_and_nothing_is_prepared()
    {
        var plan = DefaultPlan();
        Write(Spec, "somebody else's spec\n");
        var before = Tree();

        var conflict = await Assert.ThrowsAsync<FinalizationConflictException>(() => Prepare(plan));

        Assert.Equal(Spec, conflict.Path);
        Assert.Equal(before, Tree());
        Assert.False(Directory.Exists(_journal));
    }

    [Fact]
    public async Task A_destination_that_appeared_after_the_plan_is_a_conflict()
    {
        var plan = DefaultPlan();
        Write(Created, "appeared meanwhile\n");

        await Assert.ThrowsAsync<FinalizationConflictException>(() => Prepare(plan));

        Assert.Equal("appeared meanwhile\n", Read(Created));
        Assert.True(Exists(Active));
    }

    [Fact]
    public async Task An_archive_location_that_is_taken_is_a_conflict_and_nothing_is_prepared()
    {
        Write($"{Archive}/old.md", "an earlier archive\n");
        var before = Tree();

        await Assert.ThrowsAsync<FinalizationConflictException>(() => Prepare(DefaultPlan()));

        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task A_blocked_plan_is_never_prepared()
    {
        var plan = new FinalizationPlan(_change, null, null, [Replace(Spec, "old spec\n", "new spec\n")], [], ["something is wrong"]);

        await Assert.ThrowsAsync<FinalizationConflictException>(() => Prepare(plan));

        Assert.Equal("old spec\n", Read(Spec));
        Assert.False(Directory.Exists(_journal));
    }

    [Fact]
    public async Task A_crash_after_one_of_several_promotions_is_completed_by_repeating_the_promotion_to_exactly_the_accepted_files()
    {
        var plan = DefaultPlan();
        await CrashAt(plan, LocalSpecificationFinalizer.PromotedCheckpoint + Created);

        // the temporary state: one file promoted (files are promoted in path order), the others still as they were, nothing archived
        Assert.Equal("billing\n", Read(Created));
        Assert.Equal("old design\n", Read(Design));
        Assert.Equal("old spec\n", Read(Spec));
        Assert.True(Exists(Active));

        await _finalizer.PromoteAsync(_journal);

        AssertAccepted();
    }

    [Fact]
    public async Task A_crash_after_all_promotions_but_before_the_archive_is_completed_by_archiving()
    {
        await CrashAt(DefaultPlan(), LocalSpecificationFinalizer.AllPromotedCheckpoint);

        Assert.Equal("new spec\n", Read(Spec));
        Assert.Equal("new design\n", Read(Design));
        Assert.Equal("billing\n", Read(Created));
        Assert.True(Exists(Active));
        Assert.False(Exists(Archive));

        await _finalizer.PromoteAsync(_journal);

        AssertAccepted();
    }

    [Fact]
    public async Task A_crash_after_the_archive_but_before_the_result_was_verified_is_completed_by_verifying_it()
    {
        await CrashAt(DefaultPlan(), LocalSpecificationFinalizer.ArchivedCheckpoint);

        Assert.True(Exists($"{Archive}/{LocalSpecificationFinalizer.ReceiptName}"));

        await _finalizer.PromoteAsync(_journal);

        AssertAccepted();
    }

    [Fact]
    public async Task A_crash_after_the_result_was_verified_leaves_a_journal_that_recognizes_it_all_as_done()
    {
        await CrashAt(DefaultPlan(), LocalSpecificationFinalizer.VerifiedCheckpoint);
        var done = Tree();

        await _finalizer.PromoteAsync(_journal);

        Assert.Equal(done, Tree());
        AssertAccepted();
    }

    [Fact]
    public async Task Promoting_again_and_again_is_idempotent()
    {
        await Finalize(DefaultPlan());
        var done = Tree();

        await _finalizer.PromoteAsync(_journal);
        await _finalizer.PromoteAsync(_journal);

        Assert.Equal(done, Tree());
    }

    [Fact]
    public async Task A_receipt_a_crash_left_missing_is_written_again()
    {
        await Finalize(DefaultPlan());
        File.Delete(Full($"{Archive}/{LocalSpecificationFinalizer.ReceiptName}"));

        await _finalizer.PromoteAsync(_journal);

        AssertAccepted();
    }

    [Fact]
    public async Task A_failure_while_promoting_is_never_rolled_back_and_the_repeated_promotion_finishes_it()
    {
        // a directory where the design's temporary copy goes makes writing it fail
        Directory.CreateDirectory(Full(Design + ".aw-finalizing"));
        await Prepare(DefaultPlan());

        await Assert.ThrowsAnyAsync<Exception>(() => _finalizer.PromoteAsync(_journal));

        Assert.False(Exists(Archive));
        Assert.True(Exists(Active));

        Directory.Delete(Full(Design + ".aw-finalizing"));
        await _finalizer.PromoteAsync(_journal);

        AssertAccepted();
    }

    [Fact]
    public async Task A_file_edited_by_someone_after_a_crash_is_never_overwritten_and_nothing_else_is_touched()
    {
        var plan = DefaultPlan();
        await CrashAt(plan, LocalSpecificationFinalizer.PromotedCheckpoint + Created);
        Write(Design, "a manual edit\n");
        var stopped = Tree();

        var conflict = await Assert.ThrowsAsync<FinalizationConflictException>(() => _finalizer.PromoteAsync(_journal));

        Assert.Equal(Design, conflict.Path);
        Assert.Contains(Design, conflict.Message);
        Assert.Contains("recovery stopped", conflict.Message);
        Assert.Equal(stopped, Tree());
        Assert.Equal("a manual edit\n", Read(Design));
        Assert.True(await _finalizer.HasJournalAsync(_journal));
    }

    [Fact]
    public async Task A_promoted_file_edited_afterwards_is_a_conflict_not_silently_accepted()
    {
        await Finalize(DefaultPlan());
        Write(Spec, "edited after promotion\n");

        var conflict = await Assert.ThrowsAsync<FinalizationConflictException>(() => _finalizer.PromoteAsync(_journal));

        Assert.Equal(Spec, conflict.Path);
        Assert.Equal("edited after promotion\n", Read(Spec));
    }

    [Fact]
    public async Task Both_the_change_and_its_archive_existing_is_a_conflict()
    {
        await CrashAt(DefaultPlan(), LocalSpecificationFinalizer.ArchivedCheckpoint);
        Write($"{Active}/stray.md", "stray\n");

        var conflict = await Assert.ThrowsAsync<FinalizationConflictException>(() => _finalizer.PromoteAsync(_journal));

        Assert.Equal(Archive, conflict.Path);
        Assert.True(Exists($"{Active}/stray.md"));
    }

    [Fact]
    public async Task A_missing_journal_is_a_conflict_not_a_guess()
    {
        await Assert.ThrowsAsync<FinalizationConflictException>(() => _finalizer.PromoteAsync(_journal));
    }

    [Fact]
    public async Task A_prepared_finalization_that_was_never_accepted_is_discarded_without_the_workspace_ever_changing()
    {
        var before = Tree();
        await Prepare(DefaultPlan());

        await _finalizer.DiscardAsync(_journal);

        Assert.Equal(before, Tree());
        Assert.False(Directory.Exists(_journal));
        Assert.Empty(_checkpoints);
    }

    [Fact]
    public async Task Preparing_again_replaces_an_earlier_unaccepted_preparation()
    {
        await Prepare(DefaultPlan());

        await Prepare(DefaultPlan());
        await _finalizer.PromoteAsync(_journal);

        AssertAccepted();
    }

    [Fact]
    public async Task The_receipt_names_the_task_the_gate_and_what_was_promoted()
    {
        await Finalize(DefaultPlan());

        var receipt = Read($"{Archive}/{LocalSpecificationFinalizer.ReceiptName}");

        Assert.Contains("\"task\": \"task\"", receipt);
        Assert.Contains("\"gate\": \"gate\"", receipt);
        Assert.Contains(Spec, receipt);
        Assert.Contains(Created, receipt);
    }

    private void AssertAccepted()
    {
        Assert.Equal("new spec\n", Read(Spec));
        Assert.Equal("new design\n", Read(Design));
        Assert.Equal("billing\n", Read(Created));
        Assert.False(Exists(Active));
        Assert.Equal("why\n", Read($"{Archive}/proposal.md"));
        Assert.True(Exists($"{Archive}/{LocalSpecificationFinalizer.ReceiptName}"));
        Assert.Equal(Digest("new spec\n"), SpecificationContent.Of(File.ReadAllBytes(Full(Spec))).BytesDigest);
    }
}
