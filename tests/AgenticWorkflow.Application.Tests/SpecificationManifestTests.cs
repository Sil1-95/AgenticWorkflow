using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Application.Tests;

/// <summary>The two identities of a specification artifact's content and of a set of artifacts: exact bytes, and what is said.</summary>
public sealed class SpecificationManifestTests
{
    private const string Proposal = "openspec/changes/add-login/proposal.md";
    private const string Delta = "openspec/changes/add-login/specs/auth/spec.md";
    private const string Design = "openspec/changes/add-login/design.md";
    private const string Tasks = "openspec/changes/add-login/tasks.md";
    private const string Metadata = "openspec/changes/add-login/.openspec.yaml";
    private const string Current = "openspec/specs/auth/spec.md";
    private const string CurrentDesign = "openspec/specs/auth/design.md";

    private static readonly SpecificationLayout Layout = new(activeChange: "add-login");

    private static SpecificationContent Content(string text) => SpecificationContent.Of(Encoding.UTF8.GetBytes(text));

    private static string Normalized(string text) => Content(text).NormalizedTextDigest;

    private static SpecificationManifest Manifest(params (string Path, string Text)[] files)
        => new(Layout, files.Select(f => (f.Path, Content(f.Text))));

    // ---- content ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("# Auth\r\n\r\nUsers sign in.\r\n")]
    [InlineData("# Auth\r\rUsers sign in.\r")]
    [InlineData("# Auth\r\n\rUsers sign in.\n")]
    public void Line_endings_change_the_bytes_and_not_what_a_specification_says(string written)
    {
        var lineFeeds = Content("# Auth\n\nUsers sign in.\n");
        var other = Content(written);

        Assert.Equal(lineFeeds.NormalizedTextDigest, other.NormalizedTextDigest);
        Assert.NotEqual(lineFeeds.BytesDigest, other.BytesDigest);
    }

    [Fact]
    public void The_two_digests_are_the_sha_256_of_the_bytes_and_of_the_text_with_line_feeds()
    {
        var content = Content("a\r\nb\r");

        Assert.Equal("sha256:" + Convert.ToHexStringLower(SHA256.HashData("a\r\nb\r"u8)), content.BytesDigest);
        Assert.Equal("text-sha256:" + Convert.ToHexStringLower(SHA256.HashData("a\nb\n"u8)), content.NormalizedTextDigest);
    }

    [Theory]
    [InlineData("Users sign in!\n")]
    [InlineData("users sign in.\n")]
    [InlineData("Users sign in. \n")]
    [InlineData(" Users sign in.\n")]
    [InlineData("Users\tsign in.\n")]
    [InlineData("Users sign in.")]
    [InlineData("Users sign in.\n\n")]
    [InlineData("﻿Users sign in.\n")]
    public void Nothing_else_is_normalized(string other)
    {
        Assert.NotEqual(Normalized("Users sign in.\n"), Normalized(other));
        Assert.NotEqual(Content("Users sign in.\n").BytesDigest, Content(other).BytesDigest);
    }

    [Fact]
    public void Content_is_not_reordered()
        => Assert.NotEqual(Normalized("- a\n- b\n"), Normalized("- b\n- a\n"));

    [Fact]
    public void Unicode_text_has_stable_digests_and_is_not_unicode_normalized()
    {
        const string composed = "# Café — 認証 🔐\n";
        const string decomposed = "# Café — 認証 🔐\n";

        Assert.Equal(Content(composed), Content(composed));
        Assert.Equal(Normalized(composed), Normalized(composed.Replace("\n", "\r\n")));
        Assert.NotEqual(Normalized(composed), Normalized(decomposed));
        Assert.NotEqual(Normalized(composed), Normalized(composed.Replace("認証", "認可")));
    }

    [Theory]
    [InlineData(new byte[] { 0xff, 0xfe, 0x61, 0x00 })]
    [InlineData(new byte[] { 0x61, 0xc3 })]
    [InlineData(new byte[] { 0xe9, 0x74, 0xe9 })]
    public void Content_that_is_not_utf_8_text_is_refused(byte[] bytes)
        => Assert.Throws<InvalidDataException>(() => SpecificationContent.Of(bytes));

    // ---- sets ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Every_artifact_carries_its_path_role_change_and_content()
    {
        var manifest = Manifest((Tasks, "- [ ] one\n"), (Current, "now\n"), (Delta, "delta\n"), (Metadata, "schema: spec-driven\n"));

        Assert.Equal(
            [
                new SpecificationArtifact(Metadata, SpecificationArtifactRole.ChangeMetadata, "add-login", Content("schema: spec-driven\n")),
                new SpecificationArtifact(Delta, SpecificationArtifactRole.ChangeWhat, "add-login", Content("delta\n")),
                new SpecificationArtifact(Tasks, SpecificationArtifactRole.ChangeTasks, "add-login", Content("- [ ] one\n")),
                new SpecificationArtifact(Current, SpecificationArtifactRole.CurrentWhat, null, Content("now\n")),
            ],
            manifest.Artifacts);
        Assert.True(manifest.Find(Current)!.IsCurrentTruth);
        Assert.False(manifest.Find(Delta)!.IsCurrentTruth);
        Assert.False(manifest.Find(Metadata)!.IsCurrentTruth);
        Assert.True(manifest.Find(Tasks)!.IsOperational);
        Assert.False(manifest.Find(Delta)!.IsOperational);
        Assert.False(manifest.Find(Metadata)!.IsOperational);
        Assert.Null(manifest.Find(Proposal));
        Assert.StartsWith("specification-workspace-sha256:", manifest.WorkspaceFingerprint.Value);
        Assert.StartsWith("specification-semantic-sha256:", manifest.SemanticFingerprint.Value);
    }

    [Fact]
    public void The_order_artifacts_are_listed_in_does_not_matter()
    {
        var one = Manifest((Current, "now\n"), (Delta, "delta\n"));
        var other = Manifest((Delta, "delta\n"), (Current, "now\n"));

        Assert.Equal(one.WorkspaceFingerprint, other.WorkspaceFingerprint);
        Assert.Equal(one.SemanticFingerprint, other.SemanticFingerprint);
    }

    [Theory]
    [InlineData(Current)]
    [InlineData(CurrentDesign)]
    [InlineData(Proposal)]
    [InlineData(Delta)]
    [InlineData(Design)]
    [InlineData(Metadata)]
    public void Changing_anything_but_the_task_list_changes_both_identities(string path)
    {
        var before = Manifest((path, "one\n"));
        var after = Manifest((path, "two\n"));

        Assert.NotEqual(before.WorkspaceFingerprint, after.WorkspaceFingerprint);
        Assert.NotEqual(before.SemanticFingerprint, after.SemanticFingerprint);
    }

    [Theory]
    [InlineData(Current)]
    [InlineData(CurrentDesign)]
    [InlineData(Proposal)]
    [InlineData(Delta)]
    [InlineData(Design)]
    [InlineData(Tasks)]
    [InlineData(Metadata)]
    public void Converting_line_endings_is_a_write_that_says_nothing_new(string path)
    {
        var before = Manifest((path, "one\ntwo\n"));
        var after = Manifest((path, "one\r\ntwo\r\n"));

        Assert.NotEqual(before.WorkspaceFingerprint, after.WorkspaceFingerprint);
        Assert.Equal(before.SemanticFingerprint, after.SemanticFingerprint);
    }

    [Fact]
    public void Ticking_a_task_is_a_write_and_changes_nothing_a_person_approves()
    {
        (string, string)[] approved = [(Current, "now\n"), (Delta, "delta\n"), (Design, "how\n")];

        var before = Manifest([.. approved, (Tasks, "- [ ] one\n")]);
        var ticked = Manifest([.. approved, (Tasks, "- [x] one\n")]);
        var without = Manifest(approved);

        Assert.NotEqual(before.WorkspaceFingerprint, ticked.WorkspaceFingerprint);
        Assert.NotEqual(before.WorkspaceFingerprint, without.WorkspaceFingerprint);
        Assert.Equal(before.SemanticFingerprint, ticked.SemanticFingerprint);
        Assert.Equal(before.SemanticFingerprint, without.SemanticFingerprint);
    }

    [Fact]
    public void The_same_content_at_another_path_in_another_role_or_exchanged_is_another_set()
    {
        var sets = new[]
        {
            Manifest(),
            Manifest((Current, "text\n")),
            Manifest(("openspec/specs/billing/spec.md", "text\n")),
            Manifest((CurrentDesign, "text\n")),
            Manifest((Delta, "text\n")),
            Manifest((Design, "text\n")),
            Manifest((Proposal, "text\n")),
            Manifest((Metadata, "text\n")),
            Manifest((Current, "a\n"), (Delta, "b\n")),
            Manifest((Current, "b\n"), (Delta, "a\n")),
        };

        Assert.Equal(sets.Length, sets.Select(s => s.WorkspaceFingerprint).Distinct().Count());
        Assert.Equal(sets.Length, sets.Select(s => s.SemanticFingerprint).Distinct().Count());
    }

    [Fact]
    public void Another_change_or_root_is_another_set_even_when_it_lists_the_same_files()
    {
        (string, SpecificationContent)[] files = [(Current, Content("now\n"))];

        SpecificationManifest[] sets =
        [
            new(new SpecificationLayout(), files),
            new(Layout, files),
            new(new SpecificationLayout(activeChange: "add-logout"), files),
            new(new SpecificationLayout("docs/openspec"), []),
            new(new SpecificationLayout(), []),
        ];

        Assert.Equal(sets.Length, sets.Select(s => s.WorkspaceFingerprint).Distinct().Count());
        Assert.Equal(sets.Length, sets.Select(s => s.SemanticFingerprint).Distinct().Count());
    }

    [Fact]
    public void A_name_s_case_picks_another_file_only_where_the_file_system_says_so_and_renaming_it_is_still_a_write()
    {
        const string renamed = "openspec/specs/AUTH/Spec.md";
        var lower = Manifest((Current, "now\n"));
        var upper = Manifest((renamed, "now\n"));

        Assert.NotEqual(lower.WorkspaceFingerprint, upper.WorkspaceFingerprint);

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(lower.SemanticFingerprint, upper.SemanticFingerprint);
            Assert.NotNull(lower.Find("OPENSPEC/Specs/auth/SPEC.md"));
            Assert.Throws<ArgumentException>(() => Manifest((Current, "now\n"), (renamed, "now\n")));
        }
        else
        {
            Assert.NotEqual(lower.SemanticFingerprint, upper.SemanticFingerprint);
        }
    }

    [Theory]
    [InlineData("src/Greeting.cs")]
    [InlineData(".aw/agenticworkflow.json")]
    [InlineData("openspec/specs/../../src/spec.md")]
    [InlineData("openspec/changes/other/proposal.md")]
    [InlineData("openspec/changes/other/.openspec.yaml")]
    public void A_set_never_lists_a_path_that_is_no_artifact_of_its_layout(string path)
        => Assert.Throws<ArgumentException>(() => Manifest((path, "text\n")));

    [Fact]
    public void An_artifact_is_listed_once()
        => Assert.Throws<ArgumentException>(() => Manifest((Current, "a\n"), (Current, "b\n")));
}
