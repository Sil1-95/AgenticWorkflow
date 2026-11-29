using System.Security.Cryptography;
using AgenticWorkflow.Application.Execution;

namespace AgenticWorkflow.Execution.Local.Tests;

public sealed class GitImplementationStateProviderTests : IDisposable
{
    private readonly TempRepo _repo = TempRepo.Create();
    private readonly GitImplementationStateProvider _provider = new();

    public void Dispose() => _repo.Dispose();

    private Task<ImplementationState> CaptureAsync() => _provider.CaptureAsync(_repo.Root);

    [Fact]
    public async Task A_clean_repository_has_a_stable_fingerprint_and_no_changed_paths()
    {
        var first = await CaptureAsync();
        var second = await CaptureAsync();

        Assert.Equal(first.Fingerprint, second.Fingerprint);
        Assert.Empty(first.PathDigests);
        Assert.Equal(_repo.Git("rev-parse", "HEAD").Trim(), first.BaseIdentity);
    }

    [Fact]
    public async Task Editing_a_tracked_file_changes_the_fingerprint_and_lists_the_path()
    {
        var before = await CaptureAsync();

        _repo.Write("src/Greeting.cs", "public string GetFood() => \"hello\";\n");
        var after = await CaptureAsync();

        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
        Assert.Equal(["src/Greeting.cs"], after.PathDigests.Keys.ToArray());
    }

    [Fact]
    public async Task One_byte_of_difference_changes_the_fingerprint()
    {
        _repo.Write("src/Greeting.cs", "a");
        var a = await CaptureAsync();
        _repo.Write("src/Greeting.cs", "b");
        var b = await CaptureAsync();

        Assert.NotEqual(a.Fingerprint, b.Fingerprint);
    }

    [Fact]
    public async Task Reverting_the_edit_returns_to_the_original_fingerprint()
    {
        var original = await CaptureAsync();
        var content = _repo.Read("src/Greeting.cs");

        _repo.Write("src/Greeting.cs", "changed");
        _repo.Write("src/Greeting.cs", content);

        Assert.Equal(original.Fingerprint, (await CaptureAsync()).Fingerprint);
    }

    [Fact]
    public async Task Rewriting_identical_content_does_not_change_the_fingerprint()
    {
        _repo.Write("src/Greeting.cs", "edited");
        var before = await CaptureAsync();

        _repo.Write("src/Greeting.cs", "edited");
        File.SetLastWriteTimeUtc(_repo.PathOf("src/Greeting.cs"), DateTime.UtcNow.AddHours(3));

        Assert.Equal(before.Fingerprint, (await CaptureAsync()).Fingerprint);
    }

    [Fact]
    public async Task A_new_untracked_file_is_part_of_the_implementation_and_its_content_matters()
    {
        var before = await CaptureAsync();

        _repo.Write("src/New.cs", "one");
        var one = await CaptureAsync();
        _repo.Write("src/New.cs", "two");
        var two = await CaptureAsync();

        Assert.Contains("src/New.cs", one.PathDigests.Keys);
        Assert.NotEqual(before.Fingerprint, one.Fingerprint);
        Assert.NotEqual(one.Fingerprint, two.Fingerprint);
    }

    [Fact]
    public async Task Ignored_files_are_excluded()
    {
        var before = await CaptureAsync();

        _repo.Write("bin/Debug/out.dll", "binary");
        _repo.Write("obj/project.assets.json", "{}");
        var after = await CaptureAsync();

        Assert.Equal(before.Fingerprint, after.Fingerprint);
        Assert.Empty(after.PathDigests);
    }

    [Theory]
    [InlineData(".aw/agenticworkflow.json")]
    [InlineData(".aw/deeper/notes.md")]
    [InlineData(".aw")]
    [InlineData(".AW/notes.md")]
    public async Task What_is_in_the_product_s_folder_is_observed_though_the_project_ignores_it(string path)
    {
        _repo.Write(".gitignore", ".aw\n");
        var before = await CaptureAsync();

        _repo.Write(path, "{}");
        var after = await CaptureAsync();

        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
        Assert.Contains(path, after.PathDigests.Keys);
    }

    [Fact]
    public async Task An_ignored_file_of_the_configuration_s_name_outside_the_product_s_folder_is_ignored_like_any_other()
    {
        _repo.Write(".gitignore", ".aw/\nagenticworkflow.json\n");
        _repo.Write(".aw/agenticworkflow.json", "{}");
        _repo.Write("agenticworkflow.json", "{}");
        _repo.Write("src/agenticworkflow.json", "{}");

        var state = await CaptureAsync();

        Assert.Equal([".aw/agenticworkflow.json", ".gitignore"], state.PathDigests.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_deleted_tracked_file_is_a_change()
    {
        var before = await CaptureAsync();

        File.Delete(_repo.PathOf("README.md"));
        var after = await CaptureAsync();

        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
        Assert.Equal("deleted", after.PathDigests["README.md"]);
    }

    [Fact]
    public async Task Staged_and_unstaged_edits_are_both_seen_relative_to_head()
    {
        _repo.Write("README.md", "staged edit\n");
        _repo.Git("add", "README.md");
        _repo.Write("src/Greeting.cs", "unstaged edit\n");

        var state = await CaptureAsync();

        Assert.Equal(["README.md", "src/Greeting.cs"], state.PathDigests.Keys.ToArray());
    }

    [Fact]
    public async Task Committing_the_same_content_changes_the_fingerprint_because_head_moved()
    {
        _repo.Write("README.md", "edit\n");
        var edited = await CaptureAsync();

        _repo.Git("commit", "-q", "-am", "commit the edit");
        var committed = await CaptureAsync();

        Assert.NotEqual(edited.Fingerprint, committed.Fingerprint);
        Assert.NotEqual(edited.BaseIdentity, committed.BaseIdentity);
        Assert.Empty(committed.PathDigests);
    }

    [Fact]
    public async Task Paths_with_spaces_and_unicode_round_trip()
    {
        _repo.Write("src/with space/été.cs", "x");

        var state = await CaptureAsync();

        Assert.Contains("src/with space/été.cs", state.PathDigests.Keys);
    }

    [Fact]
    public async Task Capturing_is_read_only_the_git_directory_is_untouched()
    {
        _repo.Write("src/Greeting.cs", "edited");
        _repo.Write("src/New.cs", "new");
        var before = Snapshot();

        await CaptureAsync();
        await CaptureAsync();

        Assert.Equal(before, Snapshot());
        Assert.False(File.Exists(Path.Combine(_repo.Root, ".git", "index.lock")));
    }

    [Fact]
    public async Task An_unborn_repository_is_captured_too()
    {
        using var empty = TempEmpty();
        File.WriteAllText(Path.Combine(empty, "a.txt"), "x");

        var state = await _provider.CaptureAsync(empty);

        Assert.Equal(GitImplementationStateProvider.UnbornHead, state.BaseIdentity);
        Assert.Contains("a.txt", state.PathDigests.Keys);
    }

    [Fact]
    public async Task A_subdirectory_of_a_repository_is_refused_so_paths_stay_unambiguous()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _provider.CaptureAsync(_repo.PathOf("src")));

        Assert.Contains("root of a Git repository", error.Message);
    }

    [Fact]
    public async Task A_missing_directory_is_refused()
    {
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => _provider.CaptureAsync(_repo.PathOf("nope")));
    }

    [Fact]
    public async Task A_missing_git_executable_is_a_clear_failure()
    {
        var provider = new GitImplementationStateProvider("git-that-does-not-exist-xyz");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.CaptureAsync(_repo.Root));

        Assert.Contains("Could not run git", error.Message);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    /// <summary>Every file under .git with a content hash: any write by a "read-only" capture would show up.</summary>
    private string Snapshot()
        => string.Join(
            "\n",
            Directory.EnumerateFiles(Path.Combine(_repo.Root, ".git"), "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(f => $"{f}:{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))}"));

    private static TempDir TempEmpty()
    {
        var path = Path.Combine(Path.GetTempPath(), "agenticworkflow-exec-tests-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(path);

        var git = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = path, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "init", "-q" })
            git.ArgumentList.Add(a);
        using (var p = System.Diagnostics.Process.Start(git)!)
        {
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit();
        }

        return new TempDir(path);
    }

    private sealed class TempDir(string path) : IDisposable
    {
        public static implicit operator string(TempDir dir) => dir.Path;

        public string Path { get; } = path;

        public void Dispose()
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);

                Directory.Delete(Path, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // ---- a rename by case alone, which Git does not report where it ignores case -----------------------------------------

    /// <summary>The repository as Git sets it up on Windows, whatever this machine's own settings say.</summary>
    private void IgnoreCase() => _repo.Git("config", "core.ignorecase", "true");

    private void Rename(string from, string to)
    {
        // Through a third name: a file system that ignores case may not rename one spelling straight to the other.
        var parked = _repo.PathOf(from) + ".parked";

        if (Directory.Exists(_repo.PathOf(from)))
        {
            Directory.Move(_repo.PathOf(from), parked);
            Directory.Move(parked, _repo.PathOf(to));
        }
        else
        {
            File.Move(_repo.PathOf(from), parked);
            File.Move(parked, _repo.PathOf(to));
        }
    }

    private static string Digest(string content) => GitImplementationStateProvider.ContentDigest(System.Text.Encoding.UTF8.GetBytes(content));

    [Fact]
    public async Task Renaming_a_tracked_file_by_case_alone_is_a_workspace_change()
    {
        if (!OperatingSystem.IsWindows())
            return;

        IgnoreCase();
        var before = await CaptureAsync();

        Rename("src/Greeting.cs", "src/greeting.cs");
        var after = await CaptureAsync();

        Assert.Empty(_repo.Git("status", "--porcelain", "--untracked-files=all").Trim());          // Git itself reports nothing
        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
        Assert.Equal(after.Fingerprint, after.OnDiskFingerprint);
        Assert.Equal(["src/Greeting.cs", "src/greeting.cs"], after.PathDigests.Keys);
        Assert.Equal("deleted", after.PathDigests["src/Greeting.cs"]);
        Assert.Equal(Digest(_repo.Read("src/greeting.cs")), after.PathDigests["src/greeting.cs"]);

        Rename("src/greeting.cs", "src/Greeting.cs");

        Assert.Equal(before.Fingerprint, (await CaptureAsync()).Fingerprint);
    }

    [Fact]
    public async Task Renaming_a_directory_of_tracked_files_by_case_alone_is_a_workspace_change()
    {
        if (!OperatingSystem.IsWindows())
            return;

        _repo.Write("src/Deep/Inner/One.cs", "one\n");
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "deeper");
        IgnoreCase();

        Rename("src/Deep", "src/deep");
        var after = await CaptureAsync();

        Assert.Equal(["src/Deep/Inner/One.cs", "src/deep/Inner/One.cs"], after.PathDigests.Keys);
        Assert.Equal("deleted", after.PathDigests["src/Deep/Inner/One.cs"]);
    }

    [Fact]
    public async Task A_tracked_file_the_project_also_ignores_is_not_renamed_unnoticed()
    {
        if (!OperatingSystem.IsWindows())
            return;

        _repo.Write(".gitignore", "*.log\n");
        _repo.Write("docs/Kept.log", "kept\n");
        _repo.Git("add", "-f", "-A");
        _repo.Git("commit", "-q", "-m", "a tracked log");
        IgnoreCase();

        Rename("docs/Kept.log", "docs/kept.log");

        Assert.Equal(["docs/Kept.log", "docs/kept.log"], (await CaptureAsync()).PathDigests.Keys);
    }

    [Fact]
    public async Task A_file_renamed_by_case_and_edited_is_listed_once_under_each_spelling()
    {
        if (!OperatingSystem.IsWindows())
            return;

        IgnoreCase();

        Rename("src/Greeting.cs", "src/greeting.cs");
        _repo.Write("src/greeting.cs", "edited\n");
        var after = await CaptureAsync();

        Assert.Equal(["src/Greeting.cs", "src/greeting.cs"], after.PathDigests.Keys);
        Assert.Equal("deleted", after.PathDigests["src/Greeting.cs"]);
        Assert.Equal(Digest("edited\n"), after.PathDigests["src/greeting.cs"]);
    }

    [Fact]
    public async Task A_rename_by_case_alone_is_seen_before_the_first_commit_and_under_a_name_outside_ascii()
    {
        if (!OperatingSystem.IsWindows())
            return;

        _repo.Write("src/Été.cs", "summer\n");
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "accented");
        _repo.Git("checkout", "-q", "--orphan", "unborn");
        IgnoreCase();

        Rename("src/Été.cs", "src/été.cs");
        var after = await CaptureAsync();

        Assert.Equal(GitImplementationStateProvider.UnbornHead, after.BaseIdentity);
        Assert.Equal("deleted", after.PathDigests["src/Été.cs"]);
        Assert.Equal(Digest("summer\n"), after.PathDigests["src/été.cs"]);
    }

    [Fact]
    public async Task Untouched_names_and_ignored_files_beside_tracked_ones_add_nothing()
    {
        _repo.Write(".gitignore", "bin/\nobj/\n*.tmp\n");
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "ignore");
        IgnoreCase();

        _repo.Write("src/GREETING.tmp", "ignored\n");
        _repo.Write("bin/readme.md", "ignored\n");

        Assert.Empty((await CaptureAsync()).PathDigests);
    }

    [Fact]
    public async Task A_capture_reads_the_repository_settings_and_never_writes_them()
    {
        IgnoreCase();
        var config = File.ReadAllBytes(_repo.PathOf(".git/config"));
        var index = File.ReadAllBytes(_repo.PathOf(".git/index"));

        Rename("src/Greeting.cs", "src/greeting.cs");
        await CaptureAsync();

        Assert.Equal(config, File.ReadAllBytes(_repo.PathOf(".git/config")));
        Assert.Equal(index, File.ReadAllBytes(_repo.PathOf(".git/index")));
    }
}
