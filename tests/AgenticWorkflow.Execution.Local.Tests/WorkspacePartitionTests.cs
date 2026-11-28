using System.Diagnostics;
using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Execution.Local.Tests;

/// <summary>A workspace observed as implementation and specification, over a real repository and file system.</summary>
public sealed class WorkspacePartitionTests : IDisposable
{
    private const string CurrentSpec = "openspec/specs/auth/spec.md";
    private const string CurrentDesign = "openspec/specs/auth/design.md";
    private const string Proposal = "openspec/changes/add-login/proposal.md";
    private const string Delta = "openspec/changes/add-login/specs/auth/spec.md";
    private const string Design = "openspec/changes/add-login/design.md";
    private const string Tasks = "openspec/changes/add-login/tasks.md";
    private const string Metadata = "openspec/changes/add-login/.openspec.yaml";

    private static readonly SpecificationLayout Layout = new(activeChange: "add-login");

    private readonly TempRepo _repo = TempRepo.Create();
    private readonly GitImplementationStateProvider _provider = new();
    private readonly List<string> _links = [];
    private readonly List<string> _outside = [];

    public void Dispose()
    {
        // A link is removed by itself first, so that nothing is deleted through it.
        foreach (var link in _links.Where(Directory.Exists))
            Directory.Delete(link);

        foreach (var directory in _outside.Where(Directory.Exists))
            Directory.Delete(directory, recursive: true);

        _repo.Dispose();
    }

    private Task<WorkspaceState> CaptureAsync(SpecificationLayout? layout) => _provider.CapturePartitionedAsync(_repo.Root, layout);

    private Task<WorkspaceState> CaptureAsync() => CaptureAsync(Layout);

    private void WriteEveryArtifact()
    {
        foreach (var path in new[] { CurrentSpec, CurrentDesign, Proposal, Delta, Design, Tasks, Metadata })
            _repo.Write(path, path + "\n");
    }

    private void Commit()
    {
        _repo.Git("add", "-A", "-f");
        _repo.Git("commit", "-q", "-m", "specifications");
    }

    // ---- without a layout ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_a_layout_everything_is_implementation_exactly_as_a_plain_capture_sees_it()
    {
        WriteEveryArtifact();
        _repo.Write("src/Greeting.cs", "edited");

        var plain = await _provider.CaptureAsync(_repo.Root);
        var partitioned = await CaptureAsync(null);

        Assert.Null(partitioned.Specification);
        Assert.Equal(plain.Fingerprint, partitioned.Implementation.Fingerprint);
        Assert.Equal(plain.OnDiskFingerprint, partitioned.Implementation.OnDiskFingerprint);
        Assert.Equal(plain.BaseIdentity, partitioned.Implementation.BaseIdentity);
        Assert.Equal(plain.PathDigests, partitioned.Implementation.PathDigests);
        Assert.Contains(CurrentSpec, plain.PathDigests.Keys);
        Assert.Contains(Tasks, plain.PathDigests.Keys);
    }

    [Fact]
    public async Task A_project_without_specifications_is_the_same_under_a_layout_and_gets_no_directory()
    {
        _repo.Write("src/Greeting.cs", "edited");

        var plain = await _provider.CaptureAsync(_repo.Root);
        var partitioned = await CaptureAsync();

        Assert.Equal(plain.Fingerprint, partitioned.Implementation.Fingerprint);
        Assert.Equal(plain.PathDigests, partitioned.Implementation.PathDigests);
        Assert.Empty(partitioned.Specification!.Artifacts);
        Assert.False(Directory.Exists(_repo.PathOf("openspec")));
    }

    // ---- classification -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Current_truth_and_the_active_change_are_listed_with_their_roles()
    {
        WriteEveryArtifact();

        var state = await CaptureAsync();

        Assert.Equal(
            [
                (Metadata, SpecificationArtifactRole.ChangeMetadata),
                (Design, SpecificationArtifactRole.ChangeHow),
                (Proposal, SpecificationArtifactRole.ChangeProposal),
                (Delta, SpecificationArtifactRole.ChangeWhat),
                (Tasks, SpecificationArtifactRole.ChangeTasks),
                (CurrentDesign, SpecificationArtifactRole.CurrentHow),
                (CurrentSpec, SpecificationArtifactRole.CurrentWhat),
            ],
            state.Specification!.Artifacts.Select(a => (a.Path, a.Role)));
        Assert.Empty(state.Implementation.PathDigests);
    }

    [Fact]
    public async Task Committed_unchanged_specifications_are_listed_though_git_reports_no_change()
    {
        WriteEveryArtifact();
        Commit();

        var state = await CaptureAsync();

        Assert.Equal(7, state.Specification!.Artifacts.Count);
        Assert.Empty(state.Implementation.PathDigests);
    }

    [Fact]
    public async Task Whatever_else_lies_under_the_root_stays_implementation()
    {
        string[] others =
        [
            "openspec/config.yaml",
            "openspec/specs/auth/helper.ps1",
            "openspec/changes/add-login/notes.md",
            "openspec/changes/add-login/.env",
            "openspec/changes/add-login/.openspec.yml",
            "openspec/changes/other/.openspec.yaml",
            "openspec/changes/other/proposal.md",
            "openspec/changes/archive/old/tasks.md",
        ];

        foreach (var path in others)
            _repo.Write(path, "x");

        var state = await CaptureAsync();

        Assert.Empty(state.Specification!.Artifacts);
        Assert.Equal(others.Order(StringComparer.Ordinal), state.Implementation.PathDigests.Keys);
    }

    [Fact]
    public async Task Without_an_active_change_a_change_s_files_stay_implementation()
    {
        WriteEveryArtifact();

        var state = await CaptureAsync(new SpecificationLayout());

        Assert.Equal([CurrentDesign, CurrentSpec], state.Specification!.Artifacts.Select(a => a.Path));
        Assert.Equal([Metadata, Design, Proposal, Delta, Tasks], state.Implementation.PathDigests.Keys);
    }

    [Fact]
    public async Task Ignored_specifications_are_observed_all_the_same()
    {
        _repo.Write(".gitignore", "openspec/\n");
        var before = await CaptureAsync();

        _repo.Write(CurrentSpec, "one");
        _repo.Write(Delta, "two");
        var after = await CaptureAsync();
        _repo.Write(Delta, "three");
        var edited = await CaptureAsync();

        Assert.Equal([Delta, CurrentSpec], after.Specification!.Artifacts.Select(a => a.Path));
        Assert.NotEqual(before.Specification!.WorkspaceFingerprint, after.Specification.WorkspaceFingerprint);
        Assert.NotEqual(after.Specification.WorkspaceFingerprint, edited.Specification!.WorkspaceFingerprint);
        Assert.Equal(before.Implementation.Fingerprint, edited.Implementation.Fingerprint);
    }

    // ---- the two fingerprints -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(CurrentSpec)]
    [InlineData(CurrentDesign)]
    [InlineData(Proposal)]
    [InlineData(Delta)]
    [InlineData(Design)]
    [InlineData(Tasks)]
    [InlineData(Metadata)]
    public async Task A_specification_only_change_leaves_the_implementation_as_it_was(string path)
    {
        WriteEveryArtifact();
        Commit();
        var before = await CaptureAsync();

        _repo.Write(path, "revised\n");
        var after = await CaptureAsync();

        Assert.Equal(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
        Assert.Equal(before.Implementation.OnDiskFingerprint, after.Implementation.OnDiskFingerprint);
        Assert.Empty(after.Implementation.PathDigests);
        Assert.NotEqual(before.Specification!.WorkspaceFingerprint, after.Specification!.WorkspaceFingerprint);
        Assert.NotEqual(before.Specification.Find(path)!.Content, after.Specification.Find(path)!.Content);

        // The same edit is still a change to anyone observing the workspace whole, as every task does today.
        Assert.Contains(path, (await _provider.CaptureAsync(_repo.Root)).PathDigests.Keys);
    }

    [Fact]
    public async Task An_implementation_only_change_leaves_the_specification_as_it_was()
    {
        WriteEveryArtifact();
        var before = await CaptureAsync();

        _repo.Write("src/Greeting.cs", "edited");
        var after = await CaptureAsync();

        Assert.NotEqual(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
        Assert.Equal(["src/Greeting.cs"], after.Implementation.PathDigests.Keys);
        Assert.Equal(before.Specification!.WorkspaceFingerprint, after.Specification!.WorkspaceFingerprint);
    }

    [Fact]
    public async Task Changes_to_both_are_each_represented_on_their_own_side()
    {
        WriteEveryArtifact();
        Commit();
        var before = await CaptureAsync();

        _repo.Write("src/Greeting.cs", "edited");
        _repo.Write(Delta, "revised\n");
        var after = await CaptureAsync();

        Assert.NotEqual(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
        Assert.Equal(["src/Greeting.cs"], after.Implementation.PathDigests.Keys);
        Assert.NotEqual(before.Specification!.WorkspaceFingerprint, after.Specification!.WorkspaceFingerprint);
    }

    [Theory]
    [InlineData(CurrentSpec)]
    [InlineData(Metadata)]
    public async Task A_deleted_artifact_changes_the_specification_and_is_still_an_implementation_change(string path)
    {
        WriteEveryArtifact();
        Commit();
        var before = await CaptureAsync();

        File.Delete(_repo.PathOf(path));
        var after = await CaptureAsync();

        Assert.Null(after.Specification!.Find(path));
        Assert.NotEqual(before.Specification!.WorkspaceFingerprint, after.Specification.WorkspaceFingerprint);
        Assert.NotEqual(before.Specification.SemanticFingerprint, after.Specification.SemanticFingerprint);

        // Nothing there any more says it was an artifact, so it is not taken out of the implementation on the strength of its name.
        Assert.NotEqual(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
        Assert.Equal("deleted", Assert.Single(after.Implementation.PathDigests, d => d.Key == path).Value);
    }

    [Fact]
    public async Task Deleting_something_else_that_has_an_artifact_s_name_is_not_hidden_from_both_sides()
    {
        // A submodule's entry (a gitlink), not checked out: a directory where an artifact's name would have a file.
        _repo.Git("update-index", "--add", "--cacheinfo", $"160000,{_repo.Git("rev-parse", "HEAD").Trim()},{CurrentSpec}");
        Directory.CreateDirectory(_repo.PathOf(CurrentSpec));
        _repo.Git("commit", "-q", "-m", "submodule");
        var before = await CaptureAsync();

        Directory.Delete(_repo.PathOf(CurrentSpec));
        var after = await CaptureAsync();

        Assert.Empty(before.Implementation.PathDigests);
        Assert.Empty(before.Specification!.Artifacts);
        Assert.Equal(before.Specification.WorkspaceFingerprint, after.Specification!.WorkspaceFingerprint);
        Assert.NotEqual(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
        Assert.Equal("deleted", after.Implementation.PathDigests[CurrentSpec]);
    }

    [Fact]
    public async Task The_change_s_metadata_is_observed_though_it_is_hidden_and_ignored()
    {
        _repo.Write(".gitignore", ".openspec.yaml\n");
        _repo.Write(Metadata, "schema: spec-driven\n");
        File.SetAttributes(_repo.PathOf(Metadata), FileAttributes.Hidden);
        var before = await CaptureAsync();

        File.SetAttributes(_repo.PathOf(Metadata), FileAttributes.Normal);
        _repo.Write(Metadata, "schema: other\n");
        var after = await CaptureAsync();

        Assert.Equal(SpecificationArtifactRole.ChangeMetadata, before.Specification!.Find(Metadata)!.Role);
        Assert.NotEqual(before.Specification.WorkspaceFingerprint, after.Specification!.WorkspaceFingerprint);
        Assert.NotEqual(before.Specification.SemanticFingerprint, after.Specification.SemanticFingerprint);
        Assert.Equal(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
    }

    [Fact]
    public async Task Another_change_s_metadata_takes_no_part_in_this_change_s_specification()
    {
        const string other = "openspec/changes/other/.openspec.yaml";
        WriteEveryArtifact();
        _repo.Write(other, "schema: spec-driven\n");
        var before = await CaptureAsync();

        _repo.Write(other, "schema: other\n");
        var after = await CaptureAsync();

        Assert.Null(after.Specification!.Find(other));
        Assert.Equal(before.Specification!.WorkspaceFingerprint, after.Specification.WorkspaceFingerprint);
        Assert.NotEqual(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
    }

    [Fact]
    public async Task A_deleted_file_that_is_no_artifact_stays_an_implementation_change()
    {
        _repo.Write("openspec/config.yaml", "x");
        Commit();

        File.Delete(_repo.PathOf("openspec/config.yaml"));
        var state = await CaptureAsync();

        Assert.Equal("deleted", state.Implementation.PathDigests["openspec/config.yaml"]);
    }

    [Fact]
    public async Task An_artifact_replaced_by_a_directory_of_its_name_does_not_vanish()
    {
        WriteEveryArtifact();
        Commit();
        var before = await CaptureAsync();

        File.Delete(_repo.PathOf(CurrentSpec));
        _repo.Write(CurrentSpec + "/payload.ps1", "x");
        var after = await CaptureAsync();

        Assert.NotEqual(before.Specification!.WorkspaceFingerprint, after.Specification!.WorkspaceFingerprint);
        Assert.NotEqual(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
        Assert.Contains(CurrentSpec + "/payload.ps1", after.Implementation.PathDigests.Keys);
    }

    [Theory]
    [InlineData(CurrentSpec)]
    [InlineData(CurrentDesign)]
    [InlineData(Proposal)]
    [InlineData(Delta)]
    [InlineData(Design)]
    [InlineData(Tasks)]
    [InlineData(Metadata)]
    public async Task Converting_an_artifact_s_line_endings_is_seen_as_a_write_and_as_saying_nothing_new(string path)
    {
        WriteEveryArtifact();
        Commit();
        var before = await CaptureAsync();

        _repo.Write(path, path + "\r\n");
        var after = await CaptureAsync();

        Assert.NotEqual(before.Specification!.WorkspaceFingerprint, after.Specification!.WorkspaceFingerprint);
        Assert.Equal(before.Specification.SemanticFingerprint, after.Specification.SemanticFingerprint);
        Assert.Equal(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
    }

    [Fact]
    public async Task An_artifact_s_bytes_digest_is_the_one_a_whole_capture_records_and_unicode_names_and_text_round_trip()
    {
        const string path = "openspec/specs/été 認証/spec.md";
        _repo.Write(path, "Café 🔐\r\nsecond\r\n");

        var content = (await CaptureAsync()).Specification!.Find(path)!.Content;

        Assert.Equal((await _provider.CaptureAsync(_repo.Root)).PathDigests[path], content.BytesDigest);
        Assert.Equal(SpecificationContent.Of(Encoding.UTF8.GetBytes("Café 🔐\nsecond\n")).NormalizedTextDigest, content.NormalizedTextDigest);
    }

    [Fact]
    public async Task Ticking_a_task_is_observed_and_changes_nothing_a_person_approves()
    {
        WriteEveryArtifact();
        _repo.Write(Tasks, "- [ ] one\n");
        var before = await CaptureAsync();

        _repo.Write(Tasks, "- [x] one\n");
        var after = await CaptureAsync();

        Assert.NotEqual(before.Specification!.WorkspaceFingerprint, after.Specification!.WorkspaceFingerprint);
        Assert.Equal(before.Specification.SemanticFingerprint, after.Specification.SemanticFingerprint);
        Assert.Equal(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
    }

    [Fact]
    public async Task The_product_s_folder_is_observed_as_implementation_under_any_layout()
    {
        _repo.Write(".gitignore", ".aw\nopenspec/\n");
        var before = await CaptureAsync();

        _repo.Write(".aw/openspec/specs/auth/spec.md", "x");
        var after = await CaptureAsync();

        Assert.NotEqual(before.Implementation.Fingerprint, after.Implementation.Fingerprint);
        Assert.Contains(".aw/openspec/specs/auth/spec.md", after.Implementation.PathDigests.Keys);
        Assert.Empty(after.Specification!.Artifacts);
    }

    [Fact]
    public async Task The_case_a_name_is_written_in_does_not_hide_or_duplicate_it()
    {
        if (!OperatingSystem.IsWindows())
            return;

        _repo.Write("OpenSpec/Specs/Auth/Spec.md", "one");
        Commit();
        var layout = new SpecificationLayout("OPENSPEC");

        var state = await CaptureAsync(layout);

        var artifact = Assert.Single(state.Specification!.Artifacts);
        Assert.Equal("OpenSpec/Specs/Auth/Spec.md", artifact.Path);
        Assert.Equal(state.Specification.WorkspaceFingerprint, (await CaptureAsync(new SpecificationLayout("openspec"))).Specification!.WorkspaceFingerprint);

        _repo.Write("OpenSpec/Specs/Auth/Spec.md", "two");
        Assert.Empty((await CaptureAsync(layout)).Implementation.PathDigests);
    }

    [Fact]
    public async Task An_artifact_that_is_not_utf_8_text_fails_the_capture_by_name()
    {
        _repo.Write(CurrentSpec, "x");
        File.WriteAllBytes(_repo.PathOf(CurrentSpec), [0xff, 0xfe, 0x00]);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => CaptureAsync());

        Assert.Contains(CurrentSpec, error.Message);
    }

    [Fact]
    public async Task A_partitioned_capture_writes_nothing()
    {
        WriteEveryArtifact();
        var before = Files();

        await CaptureAsync();

        Assert.Equal(before, Files());

        string Files() => string.Join(
            "\n",
            Directory.EnumerateFiles(_repo.Root, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(f => $"{f}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))}"));
    }

    // ---- links --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("openspec")]
    [InlineData("openspec/specs")]
    [InlineData("openspec/specs/auth")]
    [InlineData("openspec/changes")]
    [InlineData("openspec/changes/add-login")]
    [InlineData("openspec/changes/add-login/specs")]
    [InlineData("openspec/changes/add-login/assets")]
    public async Task A_link_out_of_the_workspace_on_the_way_to_or_inside_an_area_refuses_the_capture(string link)
    {
        var outside = Outside();
        File.WriteAllText(Path.Combine(outside, "spec.md"), "not this project's");
        Link(link, outside);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => CaptureAsync());

        Assert.Contains($"'{link}' is a link", error.Message);
    }

    [Theory]
    [InlineData("src")]
    [InlineData(".aw")]
    public async Task A_link_to_somewhere_else_in_the_workspace_is_refused_too(string target)
    {
        Directory.CreateDirectory(_repo.PathOf(target));
        Link("openspec/specs/auth", _repo.PathOf(target));

        await Assert.ThrowsAsync<InvalidOperationException>(() => CaptureAsync());
    }

    [Fact]
    public async Task A_dangling_link_is_refused()
    {
        var outside = Outside();
        Link("openspec/specs/auth", outside);
        Directory.Delete(outside);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CaptureAsync());
    }

    [Fact]
    public async Task A_link_outside_the_observed_areas_changes_nothing()
    {
        Link("openspec/changes/other", Outside());
        _repo.Write(CurrentSpec, "x");

        var state = await CaptureAsync();

        Assert.Equal([CurrentSpec], state.Specification!.Artifacts.Select(a => a.Path));
    }

    [Fact]
    public async Task A_short_or_otherwise_other_name_for_a_directory_leads_to_no_artifact()
    {
        _repo.Write(".aw/specs/auth/spec.md", "x");

        // The short name Windows may give '.aw'; the layout accepts it as a name and finds no directory that is actually called so.
        var state = await CaptureAsync(new SpecificationLayout("AW~1"));

        Assert.Empty(state.Specification!.Artifacts);
        Assert.Contains(".aw/specs/auth/spec.md", state.Implementation.PathDigests.Keys);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    private string Outside()
    {
        var directory = Path.Combine(Path.GetTempPath(), "agenticworkflow-exec-tests-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(directory);
        _outside.Add(directory);

        return directory;
    }

    /// <summary>A junction on Windows, which needs no privilege; a symbolic link elsewhere.</summary>
    private void Link(string relative, string target)
    {
        var link = _repo.PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);

        if (OperatingSystem.IsWindows())
        {
            // With a working directory of its own: an inherited one may be a directory another test made current for a moment, which this child would then hold.
            using var process = Process.Start(new ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, target]) { WorkingDirectory = _repo.Root, RedirectStandardOutput = true })!;
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }

        _links.Add(link);
    }
}
