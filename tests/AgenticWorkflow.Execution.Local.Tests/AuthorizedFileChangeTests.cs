using System.Text;

namespace AgenticWorkflow.Execution.Local.Tests;

/// <summary>A file the product changed for a person is observed as it was before, and only that file, only while it holds what the product wrote.</summary>
public sealed class AuthorizedFileChangeTests : IDisposable
{
    private const string Path = "settings.json";

    private readonly TempRepo _repo = TempRepo.Create();
    private readonly Recorded _changes = new();

    public void Dispose() => _repo.Dispose();

    private sealed class Recorded : IAuthorizedFileChanges
    {
        public AuthorizedFileChange? Change { get; set; }

        public AuthorizedFileChange? Find(string workspacePath) => Change;
    }

    private GitImplementationStateProvider Provider => new(authorizedChanges: _changes);

    private static string DigestOf(string text) => GitImplementationStateProvider.ContentDigest(Encoding.UTF8.GetBytes(text));

    private string Head => _repo.Git("rev-parse", "HEAD").Trim();

    private void Commit(string content)
    {
        _repo.Write(Path, content);
        _repo.Git("add", Path);
        _repo.Git("commit", "-q", "-m", "settings");
    }

    private void Authorize(string? anchor, params string[] accepted)
        => _changes.Change = new AuthorizedFileChange(Path, Head, anchor, [.. accepted.Select(DigestOf)]);

    [Fact]
    public async Task A_recorded_change_to_a_committed_file_leaves_the_implementation_as_it_was()
    {
        Commit("old");
        var before = await Provider.CaptureAsync(_repo.Root);

        _repo.Write(Path, "new");
        Authorize(anchor: null, "new");
        var after = await Provider.CaptureAsync(_repo.Root);

        Assert.Equal(before.Fingerprint, after.Fingerprint);
        Assert.Empty(after.PathDigests);
        Assert.NotEqual(after.Fingerprint, after.OnDiskFingerprint);
        Assert.Equal((await new GitImplementationStateProvider().CaptureAsync(_repo.Root)).Fingerprint, after.OnDiskFingerprint);
    }

    [Fact]
    public async Task A_file_that_already_differed_is_observed_as_it_was_before_the_change()
    {
        _repo.Write(Path, "uncommitted");
        var before = await Provider.CaptureAsync(_repo.Root);

        _repo.Write(Path, "new");
        Authorize(DigestOf("uncommitted"), "new");
        var after = await Provider.CaptureAsync(_repo.Root);

        Assert.Equal(before.Fingerprint, after.Fingerprint);
        Assert.Equal(before.PathDigests, after.PathDigests);
    }

    [Fact]
    public async Task Writing_back_the_committed_content_is_still_observed_as_before_the_change()
    {
        Commit("committed");
        _repo.Write(Path, "uncommitted");
        var before = await Provider.CaptureAsync(_repo.Root);

        _repo.Write(Path, "committed");
        Authorize(DigestOf("uncommitted"), "committed");

        Assert.Equal(before.Fingerprint, (await Provider.CaptureAsync(_repo.Root)).Fingerprint);
    }

    [Fact]
    public async Task Content_the_product_did_not_write_is_observed()
    {
        Commit("old");
        var before = await Provider.CaptureAsync(_repo.Root);

        _repo.Write(Path, "someone else's");
        Authorize(anchor: null, "new");
        var after = await Provider.CaptureAsync(_repo.Root);

        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
        Assert.Equal([Path], after.PathDigests.Keys.ToArray());
        Assert.Equal(after.Fingerprint, after.OnDiskFingerprint);
    }

    [Fact]
    public async Task A_record_made_against_another_commit_says_nothing()
    {
        Commit("old");
        _repo.Write(Path, "new");
        _changes.Change = new AuthorizedFileChange(Path, "0000000000000000000000000000000000000000", null, [DigestOf("new")]);

        var state = await Provider.CaptureAsync(_repo.Root);

        Assert.Equal([Path], state.PathDigests.Keys.ToArray());
    }

    [Fact]
    public async Task Only_the_recorded_file_and_its_transient_file_are_left_out()
    {
        Commit("old");
        var before = await Provider.CaptureAsync(_repo.Root);

        _repo.Write(Path, "new");
        _repo.Write(Path + ".1234.tmp", "new");
        _changes.Change = new AuthorizedFileChange(Path, Head, null, [DigestOf("old"), DigestOf("new")], Path + ".1234.tmp");

        Assert.Equal(before.Fingerprint, (await Provider.CaptureAsync(_repo.Root)).Fingerprint);

        _repo.Write("src/Greeting.cs", "work");
        Assert.Equal(["src/Greeting.cs"], (await Provider.CaptureAsync(_repo.Root)).PathDigests.Keys.ToArray());
    }
}
