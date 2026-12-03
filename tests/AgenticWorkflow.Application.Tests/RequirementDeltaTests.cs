using AgenticWorkflow.Application.Finalization;

namespace AgenticWorkflow.Application.Tests;

/// <summary>The effective WHAT of a capability is its current specification with the change's delta applied: deterministic, strict, and never a copy of the delta.</summary>
public sealed class RequirementDeltaTests
{
    private const string Current = "# auth Specification\n\n## Purpose\n\nSign people in.\n\n## Requirements\n\n### Requirement: Login\n\nUsers SHALL log in.\n\n#### Scenario: Valid\n\n- **WHEN** valid\n- **THEN** in\n\n### Requirement: Logout\n\nUsers SHALL log out.\n\n## Notes\n\nKept as they are.\n";

    private static string Merged(string? current, string delta)
    {
        var result = RequirementDelta.Merge("auth", current, delta);

        Assert.True(result.Succeeded, string.Join("; ", result.Problems));

        return result.Text!;
    }

    private static IReadOnlyList<string> Problems(string? current, string delta)
    {
        var result = RequirementDelta.Merge("auth", current, delta);

        Assert.False(result.Succeeded);
        Assert.Null(result.Text);

        return result.Problems;
    }

    [Fact]
    public void An_added_requirement_follows_the_existing_ones_and_everything_else_is_kept()
    {
        var text = Merged(Current, "## ADDED Requirements\n\n### Requirement: Reset\n\nUsers SHALL reset passwords.\n");

        Assert.Equal(
            "# auth Specification\n\n## Purpose\n\nSign people in.\n\n## Requirements\n\n### Requirement: Login\n\nUsers SHALL log in.\n\n#### Scenario: Valid\n\n- **WHEN** valid\n- **THEN** in\n\n### Requirement: Logout\n\nUsers SHALL log out.\n\n### Requirement: Reset\n\nUsers SHALL reset passwords.\n\n## Notes\n\nKept as they are.\n",
            text);
    }

    [Fact]
    public void A_modified_requirement_is_replaced_in_place_and_its_neighbours_are_untouched()
    {
        var text = Merged(Current, "## MODIFIED Requirements\n\n### Requirement: Login\n\nUsers SHALL log in with a passkey.\n");

        Assert.Contains("### Requirement: Login\n\nUsers SHALL log in with a passkey.\n\n### Requirement: Logout\n\nUsers SHALL log out.\n", text);
        Assert.DoesNotContain("Scenario: Valid", text);
        Assert.StartsWith("# auth Specification\n\n## Purpose\n\nSign people in.\n\n## Requirements\n", text);
        Assert.EndsWith("## Notes\n\nKept as they are.\n", text);
    }

    [Fact]
    public void A_removed_requirement_goes_whatever_text_the_delta_gives_it()
    {
        var text = Merged(Current, "## REMOVED Requirements\n\n### Requirement: Logout\n\nDeprecated.\n\n**Migration**: none.\n");

        Assert.DoesNotContain("Logout", text);
        Assert.Contains("### Requirement: Login", text);
        Assert.Contains("## Notes", text);
    }

    [Fact]
    public void Added_modified_and_removed_apply_together_whatever_order_the_delta_lists_them_in()
    {
        var delta = "# Delta\n\nIntroduction ignored.\n\n## REMOVED Requirements\n\n### Requirement: Logout\n\n## ADDED Requirements\n\n### Requirement: Reset\n\nReset SHALL work.\n\n## MODIFIED Requirements\n\n### Requirement: Login\n\nLogin SHALL change.\n";

        var text = Merged(Current, delta);

        Assert.Equal(
            "# auth Specification\n\n## Purpose\n\nSign people in.\n\n## Requirements\n\n### Requirement: Login\n\nLogin SHALL change.\n\n### Requirement: Reset\n\nReset SHALL work.\n\n## Notes\n\nKept as they are.\n",
            text);
    }

    [Fact]
    public void The_same_inputs_always_give_the_same_text()
    {
        var delta = "## ADDED Requirements\n\n### Requirement: Reset\n\nReset SHALL work.\n\n## MODIFIED Requirements\n\n### Requirement: Login\n\nLogin SHALL change.\n";

        Assert.Equal(Merged(Current, delta), Merged(Current, delta));
        Assert.Equal(Merged(Current, delta), Merged(Current.Replace("\n", "\r\n"), delta.Replace("\n", "\r\n")));
    }

    [Fact]
    public void A_new_capability_is_made_of_its_added_requirements_alone()
    {
        var text = Merged(null, "## ADDED Requirements\n\n### Requirement: Reset\n\nReset SHALL work.\n\n### Requirement: Audit\n\nAudit SHALL log.\n");

        Assert.Equal("# auth Specification\n\n## Requirements\n\n### Requirement: Reset\n\nReset SHALL work.\n\n### Requirement: Audit\n\nAudit SHALL log.\n", text);
    }

    [Fact]
    public void A_specification_without_a_requirements_section_gets_one_for_what_is_added()
    {
        var text = Merged("# auth Specification\n\nJust prose.\n", "## ADDED Requirements\n\n### Requirement: Reset\n\nReset SHALL work.\n");

        Assert.Equal("# auth Specification\n\nJust prose.\n\n## Requirements\n\n### Requirement: Reset\n\nReset SHALL work.\n", text);
    }

    [Fact]
    public void Requirements_are_named_by_their_heading_without_regard_to_spacing_but_with_regard_to_case()
    {
        Assert.Contains("Login SHALL change.", Merged(Current, "## MODIFIED Requirements\n\n### Requirement:   Login  \n\nLogin SHALL change.\n"));
        Assert.Contains("has no such requirement", string.Join(" ", Problems(Current, "## MODIFIED Requirements\n\n### Requirement: login\n\nx\n")));
    }

    [Fact]
    public void Headings_inside_fenced_code_are_text_not_structure()
    {
        var current = "## Requirements\n\n### Requirement: Login\n\n```text\n## Not a section\n### Requirement: Fake\n```\n\nEnd.\n";

        var text = Merged(current, "## ADDED Requirements\n\n### Requirement: Fake\n\nFake SHALL be a real one.\n");

        Assert.Contains("### Requirement: Fake\n```", text);
        Assert.EndsWith("### Requirement: Fake\n\nFake SHALL be a real one.\n", text);
    }

    [Fact]
    public void A_delta_that_does_not_fit_the_current_specification_is_refused_with_every_reason()
    {
        var problems = Problems(
            Current,
            "## ADDED Requirements\n\n### Requirement: Login\n\nAgain.\n\n## MODIFIED Requirements\n\n### Requirement: Missing\n\nx\n\n## REMOVED Requirements\n\n### Requirement: Gone\n");

        Assert.Equal(
            [
                "auth: requirement 'Login' is added, but the current specification already has it",
                "auth: requirement 'Missing' is modified, but the current specification has no such requirement",
                "auth: requirement 'Gone' is removed, but the current specification has no such requirement",
            ],
            problems);
    }

    [Fact]
    public void A_new_capability_cannot_modify_or_remove()
    {
        Assert.Contains("has no current specification", Problems(null, "## MODIFIED Requirements\n\n### Requirement: Login\n\nx\n").Single());
        Assert.Contains("has no current specification", Problems(null, "## REMOVED Requirements\n\n### Requirement: Login\n").Single());
    }

    [Fact]
    public void What_the_delta_cannot_say_unambiguously_is_refused_not_guessed()
    {
        Assert.Contains("RENAMED Requirements", Problems(Current, "## RENAMED Requirements\n\n- FROM: `### Requirement: Login`\n- TO: `### Requirement: Signin`\n").Single());
        Assert.Contains("named more than once", Problems(Current, "## ADDED Requirements\n\n### Requirement: A\n\nx\n\n## MODIFIED Requirements\n\n### Requirement: A\n\ny\n").Single());
        Assert.Contains("holds no added, modified or removed requirement", Problems(Current, "# Just a title\n\nNothing else.\n").Single());
        Assert.Contains("has no text", Problems(Current, "## ADDED Requirements\n\n### Requirement: Empty\n").Single());
    }

    [Fact]
    public void A_specification_that_names_a_requirement_twice_is_refused()
    {
        var current = "## Requirements\n\n### Requirement: A\n\nx\n\n### Requirement: A\n\ny\n";

        Assert.Contains("more than once", string.Join(" ", Problems(current, "## ADDED Requirements\n\n### Requirement: B\n\nz\n")));
    }
}
