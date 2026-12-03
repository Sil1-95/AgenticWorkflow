using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Application.Tests;

/// <summary>Which paths are specification artifacts. Everything not plainly one of them must stay implementation.</summary>
public sealed class SpecificationLayoutTests
{
    private static readonly SpecificationLayout Layout = new(activeChange: "add-login");

    [Fact]
    public void The_conventional_root_is_openspec_and_no_change_is_active_unless_one_is_named()
    {
        var layout = new SpecificationLayout();

        Assert.Equal("openspec", layout.Root);
        Assert.Null(layout.ActiveChange);
        Assert.Equal(["openspec/specs"], layout.ArtifactDirectories);
        Assert.Equal(["openspec/specs", "openspec/changes/add-login"], Layout.ArtifactDirectories);
    }

    [Theory]
    [InlineData("openspec/specs/auth/spec.md", SpecificationArtifactRole.CurrentWhat)]
    [InlineData("openspec/specs/platform/auth/spec.md", SpecificationArtifactRole.CurrentWhat)]
    [InlineData("openspec/specs/auth/design.md", SpecificationArtifactRole.CurrentHow)]
    [InlineData("openspec/changes/add-login/proposal.md", SpecificationArtifactRole.ChangeProposal)]
    [InlineData("openspec/changes/add-login/specs/auth/spec.md", SpecificationArtifactRole.ChangeWhat)]
    [InlineData("openspec/changes/add-login/specs/platform/auth/spec.md", SpecificationArtifactRole.ChangeWhat)]
    [InlineData("openspec/changes/add-login/specs/auth/design.md", SpecificationArtifactRole.ChangeHow)]
    [InlineData("openspec/changes/add-login/specs/platform/auth/design.md", SpecificationArtifactRole.ChangeHow)]
    [InlineData("openspec/changes/add-login/design.md", SpecificationArtifactRole.ChangeHow)]   // the earlier, generic layout: still classified, no longer a HOW
    [InlineData("openspec/changes/add-login/tasks.md", SpecificationArtifactRole.ChangeTasks)]
    [InlineData("openspec/changes/add-login/.openspec.yaml", SpecificationArtifactRole.ChangeMetadata)]
    public void Each_conventional_artifact_has_its_role(string path, SpecificationArtifactRole role)
        => Assert.Equal(role, Layout.Classify(path));

    [Theory]
    [InlineData("openspec")]
    [InlineData("openspec/config.yaml")]
    [InlineData("openspec/project.md")]
    [InlineData("openspec/specs")]
    [InlineData("openspec/specs/spec.md")]
    [InlineData("openspec/specs/design.md")]
    [InlineData("openspec/specs/auth/tasks.md")]
    [InlineData("openspec/specs/auth/notes.md")]
    [InlineData("openspec/specs/auth/spec.md.bak")]
    [InlineData("openspec/specs/auth/deploy.ps1")]
    [InlineData("openspec/changes/proposal.md")]
    [InlineData("openspec/changes/add-login/notes.md")]
    [InlineData("openspec/changes/add-login/specs/spec.md")]
    [InlineData("openspec/changes/add-login/specs/design.md")]
    [InlineData("openspec/changes/add-login/sub/design.md")]
    [InlineData("openspec/changes/add-login/specs.md")]
    [InlineData("openspec/changes/other-change/proposal.md")]
    [InlineData("openspec/changes/other-change/specs/auth/spec.md")]
    [InlineData("openspec/changes/archive/add-login/proposal.md")]
    [InlineData("openspec/changes/other-change/.openspec.yaml")]
    [InlineData("openspec/changes/archive/add-login/.openspec.yaml")]
    [InlineData("openspec/changes/.openspec.yaml")]
    [InlineData("openspec/changes/add-login/specs/.openspec.yaml")]
    [InlineData("openspec/changes/add-login/specs/auth/.openspec.yaml")]
    [InlineData("openspec/changes/add-login/sub/.openspec.yaml")]
    [InlineData("openspec/specs/auth/.openspec.yaml")]
    [InlineData("openspec/.openspec.yaml")]
    [InlineData("openspec/schemas/custom/schema.yaml")]
    [InlineData("openspec/changes/add-login/.env")]
    [InlineData("openspec/changes/add-login/.gitignore")]
    [InlineData("openspec/changes/add-login/.openspec.yml")]
    [InlineData("openspec/changes/add-login/openspec.yaml")]
    [InlineData("openspec/changes/add-login/.openspec.yaml.bak")]
    [InlineData("openspec/changes/add-login/.hidden.md")]
    [InlineData("src/openspec/specs/auth/spec.md")]
    [InlineData("openspecs/specs/auth/spec.md")]
    [InlineData("specs/auth/spec.md")]
    [InlineData("src/Greeting.cs")]
    [InlineData(".aw/agenticworkflow.json")]
    public void Everything_else_is_implementation(string path)
        => Assert.Null(Layout.Classify(path));

    [Theory]
    [InlineData("openspec/specs/../../src/spec.md")]
    [InlineData("openspec/specs/auth/../spec.md")]
    [InlineData("openspec/specs/./spec.md")]
    [InlineData("openspec/specs//spec.md")]
    [InlineData("/openspec/specs/auth/spec.md")]
    [InlineData("C:/openspec/specs/auth/spec.md")]
    [InlineData("openspec\\specs\\auth\\spec.md")]
    [InlineData("openspec/specs/auth./spec.md")]
    [InlineData("openspec/specs/auth /spec.md")]
    [InlineData("openspec/specs/auth/spec.md ")]
    [InlineData("openspec/specs/auth:stream/spec.md")]
    [InlineData("openspec/specs/au*th/spec.md")]
    [InlineData("openspec/specs/au\0th/spec.md")]
    [InlineData("openspec/specs/au\nth/spec.md")]
    [InlineData("")]
    public void A_path_that_does_not_plainly_name_itself_is_never_an_artifact(string path)
        => Assert.Null(Layout.Classify(path));

    [Fact]
    public void Without_an_active_change_only_current_truth_is_specification()
    {
        var layout = new SpecificationLayout();

        Assert.Equal(SpecificationArtifactRole.CurrentWhat, layout.Classify("openspec/specs/auth/spec.md"));
        Assert.Null(layout.Classify("openspec/changes/add-login/proposal.md"));
        Assert.Null(layout.Classify("openspec/changes/add-login/specs/auth/spec.md"));
        Assert.Null(layout.Classify("openspec/changes/add-login/.openspec.yaml"));
    }

    [Theory]
    [InlineData("OpenSpec/Specs/Auth/Spec.MD")]
    [InlineData("OPENSPEC/CHANGES/ADD-LOGIN/TASKS.MD")]
    [InlineData("openspec/changes/add-login/.OpenSpec.YAML")]
    public void Names_are_compared_as_the_file_system_compares_them(string path)
        => Assert.Equal(OperatingSystem.IsWindows(), Layout.Classify(path) is not null);

    [Theory]
    [InlineData("docs/openspec", "docs/openspec")]
    [InlineData("docs\\openspec\\", "docs/openspec")]
    [InlineData("./openspec/", "openspec")]
    public void A_root_is_normalized(string written, string root)
    {
        var layout = new SpecificationLayout(written);

        Assert.Equal(root, layout.Root);
        Assert.Equal(SpecificationArtifactRole.CurrentWhat, layout.Classify(root + "/specs/auth/spec.md"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("./")]
    [InlineData("..")]
    [InlineData("../openspec")]
    [InlineData("openspec/../..")]
    [InlineData("docs/../openspec")]
    [InlineData("/openspec")]
    [InlineData("\\openspec")]
    [InlineData("\\\\server\\share")]
    [InlineData("C:\\openspec")]
    [InlineData("C:openspec")]
    [InlineData("openspec//specs")]
    [InlineData("openspec.")]
    [InlineData("openspec /x")]
    [InlineData("open*spec")]
    public void A_root_that_could_lead_anywhere_but_a_directory_of_the_workspace_is_refused(string root)
        => Assert.Throws<ArgumentException>(() => new SpecificationLayout(root));

    [Theory]
    [InlineData(".aw")]
    [InlineData(".AW")]
    [InlineData(".aw/openspec")]
    [InlineData("./.aw/openspec")]
    [InlineData(".aw.")]
    [InlineData(".aw ")]
    [InlineData(".git")]
    [InlineData("vendor/.Git/openspec")]
    public void A_reserved_directory_can_never_hold_specifications(string root)
        => Assert.Throws<ArgumentException>(() => new SpecificationLayout(root));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("../../src")]
    [InlineData("C:x")]
    [InlineData("add-login.")]
    [InlineData("archive")]
    public void A_change_is_one_directory_name_and_never_the_archive(string change)
        => Assert.Throws<ArgumentException>(() => new SpecificationLayout(activeChange: change));
}
