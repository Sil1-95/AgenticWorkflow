using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Application.Tests;

/// <summary>Which paths each write authority permits.</summary>
public sealed class WriteAuthorityTests
{
    private static readonly WriteAuthority Authoring = WriteAuthority.SpecificationAuthoring(new SpecificationLayout("docs/openspec", "add-login"));

    [Theory]
    [InlineData("docs/openspec/changes/add-login/proposal.md")]
    [InlineData("docs/openspec/changes/add-login/design.md")]
    [InlineData("docs/openspec/changes/add-login/tasks.md")]
    [InlineData("docs/openspec/changes/add-login/.openspec.yaml")]
    [InlineData("docs/openspec/changes/add-login/specs/auth/spec.md")]
    [InlineData("docs/openspec/changes/add-login/specs/auth/design.md")]
    [InlineData("docs/openspec/changes/add-login/specs/auth/tokens/spec.md")]
    public void Authoring_permits_the_active_changes_artifacts_under_the_layouts_root(string path)
    {
        Assert.True(Authoring.Permits(path));
        Assert.False(WriteAuthority.None.Permits(path));
    }

    [Theory]
    [InlineData("openspec/changes/add-login/proposal.md")]
    [InlineData("docs/openspec/specs/auth/spec.md")]
    [InlineData("docs/openspec/specs/auth/design.md")]
    [InlineData("docs/openspec/changes/add-logout/proposal.md")]
    [InlineData("docs/openspec/changes/archive/add-login/proposal.md")]
    [InlineData("docs/openspec/changes/add-login")]
    [InlineData("docs/openspec/changes/add-login/payload.exe")]
    [InlineData("docs/openspec/changes/add-login/specs/spec.md")]
    [InlineData("docs/openspec/changes/add-login/specs/design.md")]
    [InlineData("docs/openspec/changes/add-login/../add-logout/proposal.md")]
    [InlineData("docs/openspec/changes/add-login/proposal.md.")]
    [InlineData("docs/openspec/config.yaml")]
    [InlineData("docs/openspec/schemas/house/schema.yaml")]
    [InlineData(".aw/project.json")]
    [InlineData("src/Greeting.cs")]
    [InlineData("(repository history)")]
    public void Authoring_permits_nothing_else(string path) => Assert.False(Authoring.Permits(path));

    [Fact]
    public void A_protected_path_stays_protected()
    {
        var authority = WriteAuthority.SpecificationAuthoring(new SpecificationLayout(activeChange: "add-login"), ["openspec/changes/add-login/specs/"]);

        Assert.True(authority.Permits("openspec/changes/add-login/proposal.md"));
        Assert.False(authority.Permits("openspec/changes/add-login/specs/auth/spec.md"));
    }

    [Fact]
    public void Implementation_is_the_only_authority_that_is_not_narrowed_here()
    {
        Assert.True(WriteAuthority.Implementation.IsImplementation);
        Assert.True(WriteAuthority.Implementation.Permits("src/Greeting.cs"));
        Assert.False(Authoring.IsImplementation);
        Assert.False(WriteAuthority.None.IsImplementation);
        Assert.Null(WriteAuthority.None.Authoring);
    }
}
