using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Execution.Local.Tests;

/// <summary>
/// What specification-authoring authority covers, judged over two captures of a real repository: only the active change's artifacts, recognised from what the
/// captures list, by exact path and bytes.
/// </summary>
public sealed class SpecificationWriteAuthorityTests : IDisposable
{
    private const string CurrentSpec = "openspec/specs/auth/spec.md";
    private const string CurrentDesign = "openspec/specs/auth/design.md";
    private const string Change = "openspec/changes/add-login/";
    private const string Proposal = Change + "proposal.md";
    private const string Delta = Change + "specs/auth/spec.md";
    private const string Design = Change + "design.md";
    private const string Tasks = Change + "tasks.md";
    private const string Metadata = Change + ".openspec.yaml";
    private const string OtherChange = "openspec/changes/add-logout/proposal.md";
    private const string ProjectConfig = "openspec/config.yaml";
    private const string CustomSchema = "openspec/schemas/house/schema.yaml";
    private const string Source = "src/Greeting.cs";

    private static readonly SpecificationLayout Layout = new(activeChange: "add-login");
    private static readonly WriteAuthority Authoring = WriteAuthority.SpecificationAuthoring(Layout);

    private readonly TempRepo _repo = TempRepo.Create();
    private readonly GitImplementationStateProvider _provider = new();

    public SpecificationWriteAuthorityTests()
    {
        foreach (var path in new[] { CurrentSpec, CurrentDesign, Proposal, Delta, Design, Tasks, Metadata, OtherChange, ProjectConfig, CustomSchema, "docs/spec.md" })
            _repo.Write(path, path + "\nsecond line\n");

        Commit();
    }

    public void Dispose() => _repo.Dispose();

    private void Commit()
    {
        _repo.Git("add", "-A", "-f");
        _repo.Git("commit", "-q", "-m", "specifications");
    }

    private Task<ImplementationState> CaptureAsync() => _provider.CaptureWithSpecificationAsync(_repo.Root, Layout);

    /// <summary>What <paramref name="authority"/> does not cover of what <paramref name="write"/> did.</summary>
    private async Task<IReadOnlyList<string>> BeyondAsync(Action write, WriteAuthority? authority = null)
    {
        var before = await CaptureAsync();
        write();
        var after = await CaptureAsync();

        // The writes are always seen; only whether they are covered is in question.
        Assert.NotEmpty(WorkspaceChanges.Between(before, after));

        return WorkspaceChanges.Beyond(authority ?? Authoring, before, after);
    }

    private void Delete(string path) => File.Delete(_repo.PathOf(path));

    private void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_repo.PathOf(to))!);
        File.Move(_repo.PathOf(from), _repo.PathOf(to));
    }

    private void ToCrLf(string path)
        => File.WriteAllBytes(_repo.PathOf(path), Encoding.UTF8.GetBytes(_repo.Read(path).Replace("\n", "\r\n", StringComparison.Ordinal)));

    // ---- the capture ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_capture_with_specification_is_the_plain_capture_with_the_manifest_beside_it()
    {
        _repo.Write(Proposal, "changed\n");
        _repo.Write(Source, "changed\n");

        var plain = await _provider.CaptureAsync(_repo.Root);
        var listed = await CaptureAsync();
        var partitioned = await _provider.CapturePartitionedAsync(_repo.Root, Layout);

        Assert.Null(plain.Specification);
        Assert.Equal(plain.Fingerprint, listed.Fingerprint);
        Assert.Equal(plain.OnDiskFingerprint, listed.OnDiskFingerprint);
        Assert.Equal(plain.PathDigests, listed.PathDigests);
        Assert.Equal(partitioned.Specification!.WorkspaceFingerprint, listed.Specification!.WorkspaceFingerprint);
    }

    // ---- covered --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Proposal)]
    [InlineData(Delta)]
    [InlineData(Design)]
    [InlineData(Tasks)]
    [InlineData(Metadata)]
    public async Task Editing_or_deleting_an_artifact_of_the_active_change_is_covered(string path)
    {
        Assert.Empty(await BeyondAsync(() => _repo.Write(path, "rewritten\n")));
        Assert.Empty(await BeyondAsync(() => Delete(path)));
    }

    [Theory]
    [InlineData(Proposal)]
    [InlineData(Delta)]
    [InlineData(Design)]
    [InlineData(Tasks)]
    [InlineData(Metadata)]
    [InlineData(Change + "specs/billing/invoices/spec.md")]
    public async Task Creating_an_artifact_of_the_active_change_is_covered(string path)
    {
        if (File.Exists(_repo.PathOf(path)))
        {
            Delete(path);
            Commit();
        }

        Assert.Empty(await BeyondAsync(() => _repo.Write(path, "new\n")));
    }

    [Fact]
    public async Task Renaming_one_artifact_of_the_active_change_to_another_is_covered()
        => Assert.Empty(await BeyondAsync(() => Move(Delta, Change + "specs/identity/spec.md")));

    [Fact]
    public async Task Renaming_an_artifact_of_the_active_change_by_case_alone_is_covered()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Assert.Empty(await BeyondAsync(() => Move(Proposal, Change + "Proposal.md")));
    }

    [Fact]
    public async Task Artifacts_the_project_ignores_are_judged_too()
    {
        _repo.Write(".gitignore", "bin/\nobj/\nopenspec/changes/add-new/\nopenspec/specs/ignored/\n");
        Commit();

        var layout = new SpecificationLayout(activeChange: "add-new");
        _repo.Write("openspec/specs/ignored/spec.md", "current\n");
        var before = await _provider.CaptureWithSpecificationAsync(_repo.Root, layout);
        _repo.Write("openspec/changes/add-new/proposal.md", "new\n");
        _repo.Write("openspec/specs/ignored/spec.md", "rewritten\n");
        var after = await _provider.CaptureWithSpecificationAsync(_repo.Root, layout);

        // Git reports neither, so only the manifests show them.
        Assert.Equal(before.Fingerprint, after.Fingerprint);
        Assert.True(WorkspaceChanges.Any(before, after));
        Assert.Equal(["openspec/specs/ignored/spec.md"], WorkspaceChanges.Beyond(WriteAuthority.SpecificationAuthoring(layout), before, after));
    }

    // ---- not covered ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(CurrentSpec)]
    [InlineData(CurrentDesign)]
    [InlineData(OtherChange)]
    [InlineData(ProjectConfig)]
    [InlineData(CustomSchema)]
    [InlineData(Source)]
    [InlineData("README.md")]
    public async Task Editing_or_deleting_anything_else_is_not_covered(string path)
    {
        Assert.Equal([path], await BeyondAsync(() => _repo.Write(path, "rewritten\n")));
        Assert.Equal([path], await BeyondAsync(() => Delete(path)));
    }

    [Theory]
    [InlineData("openspec/specs/billing/spec.md")]
    [InlineData("openspec/specs/billing/design.md")]
    [InlineData("openspec/changes/add-logout/design.md")]
    [InlineData("openspec/changes/archive/2026-01-01-add-login/proposal.md")]
    [InlineData(Change + "payload.exe")]
    [InlineData(Change + "notes.tmp")]
    [InlineData(Change + ".something-else")]
    [InlineData(Change + "specs/auth/design.md")]
    [InlineData(Change + "docs/proposal.md")]
    [InlineData("openspec/project.md")]
    [InlineData(".aw/project.json")]
    [InlineData(".aw/anything/spec.md")]
    [InlineData("src/New.cs")]
    [InlineData("Directory.Build.props")]
    [InlineData("docs/design.md")]
    public async Task Creating_anything_else_is_not_covered(string path)
        => Assert.Equal([path], await BeyondAsync(() => _repo.Write(path, "new\n")));

    [Fact]
    public async Task Renaming_a_current_specification_into_the_active_change_is_not_covered()
        => Assert.Equal([CurrentSpec], await BeyondAsync(() => Move(CurrentSpec, Change + "specs/moved/spec.md")));

    [Fact]
    public async Task Renaming_an_artifact_of_the_active_change_over_current_truth_is_not_covered()
        => Assert.Equal([CurrentSpec], await BeyondAsync(() =>
        {
            Delete(CurrentSpec);
            Move(Delta, CurrentSpec);
        }));

    [Fact]
    public async Task Renaming_a_current_specification_by_case_alone_is_not_covered()
    {
        if (!OperatingSystem.IsWindows())
            return;

        const string renamed = "openspec/specs/auth/Spec.md";

        var beyond = await BeyondAsync(() => Move(CurrentSpec, renamed));

        Assert.Contains(CurrentSpec, beyond);
        Assert.Contains(renamed, beyond);
    }

    [Fact]
    public async Task Renaming_an_implementation_file_to_an_artifact_name_is_not_covered_where_it_left()
        => Assert.Equal([Source], await BeyondAsync(() => Move(Source, Change + "specs/greeting/spec.md")));

    [Fact]
    public async Task Deleting_an_implementation_file_that_is_named_like_a_specification_is_not_covered()
        => Assert.Equal(["docs/spec.md"], await BeyondAsync(() => Delete("docs/spec.md")));

    [Fact]
    public async Task Deleting_what_only_had_an_artifacts_name_stays_visible()
    {
        // A submodule's entry (a gitlink), not checked out: a directory where an artifact's name would have a file. No capture lists it as an artifact.
        const string path = Change + "specs/vendor/spec.md";
        _repo.Git("update-index", "--add", "--cacheinfo", $"160000,{_repo.Git("rev-parse", "HEAD").Trim()},{path}");
        Directory.CreateDirectory(_repo.PathOf(path));
        _repo.Git("commit", "-q", "-m", "gitlink");

        Assert.Equal([path], await BeyondAsync(() => Directory.Delete(_repo.PathOf(path))));
    }

    [Fact]
    public async Task Putting_a_directory_where_an_artifact_was_covers_neither_it_nor_what_is_in_it()
        => Assert.Equal([Proposal, Proposal + "/payload.exe"], await BeyondAsync(() =>
        {
            Delete(Proposal);
            _repo.Write(Proposal + "/payload.exe", "payload\n");
        }));

    [Fact]
    public async Task An_allowed_artifact_edit_does_not_carry_an_implementation_change_with_it()
        => Assert.Equal([Source], await BeyondAsync(() =>
        {
            _repo.Write(Proposal, "rewritten\n");
            _repo.Write(Source, "rewritten\n");
        }));

    [Fact]
    public async Task Moving_HEAD_is_not_covered()
    {
        var beyond = await BeyondAsync(() =>
        {
            _repo.Write(Proposal, "rewritten\n");
            Commit();
        });

        Assert.Contains(WorkspaceChanges.RepositoryHistory, beyond);
    }

    [Fact]
    public async Task A_protected_path_stays_protected_among_the_active_changes_artifacts()
        => Assert.Equal([Metadata], await BeyondAsync(
            () =>
            {
                _repo.Write(Metadata, "schema: other\n");
                _repo.Write(Proposal, "rewritten\n");
            },
            WriteAuthority.SpecificationAuthoring(Layout, [Metadata])));

    // ---- identity -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_current_specification_rewritten_only_in_its_line_endings_is_a_change_although_it_says_the_same()
    {
        var before = await CaptureAsync();
        ToCrLf(CurrentSpec);
        var after = await CaptureAsync();

        Assert.Equal(before.Specification!.SemanticFingerprint, after.Specification!.SemanticFingerprint);
        Assert.NotEqual(before.Specification.WorkspaceFingerprint, after.Specification.WorkspaceFingerprint);
        Assert.Equal([CurrentSpec], WorkspaceChanges.Beyond(Authoring, before, after));
    }

    // ---- other authorities ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task With_no_write_authority_an_artifact_edit_is_beyond_it()
        => Assert.Equal([Proposal], await BeyondAsync(() => _repo.Write(Proposal, "rewritten\n"), WriteAuthority.None));

    [Fact]
    public async Task Implementation_authority_is_not_narrowed_here()
        => Assert.Empty(await BeyondAsync(
            () =>
            {
                _repo.Write(Source, "rewritten\n");
                _repo.Write(CurrentSpec, "rewritten\n");
            },
            WriteAuthority.Implementation));

    [Fact]
    public async Task Where_either_capture_lists_no_artifacts_nothing_is_covered()
    {
        var listed = await CaptureAsync();
        var plain = await _provider.CaptureAsync(_repo.Root);
        _repo.Write(Proposal, "rewritten\n");
        var after = await CaptureAsync();

        Assert.Equal([Proposal], WorkspaceChanges.Beyond(Authoring, plain, after));
        Assert.Equal([Proposal], WorkspaceChanges.Beyond(Authoring, listed, await _provider.CaptureAsync(_repo.Root)));
    }

    [Fact]
    public async Task Captures_listing_another_changes_artifacts_cover_nothing()
    {
        var other = new SpecificationLayout(activeChange: "add-logout");
        var before = await _provider.CaptureWithSpecificationAsync(_repo.Root, other);
        _repo.Write(Proposal, "rewritten\n");
        var after = await _provider.CaptureWithSpecificationAsync(_repo.Root, other);

        Assert.Equal([Proposal], WorkspaceChanges.Beyond(Authoring, before, after));
    }
}
