using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Runtime.Herdr;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Cli.Tests;

public sealed class ConfigurationTests
{
    private const string Valid = """
        {
          "version": 2,
          "roles": { "primary": "claude-default" },
          "profiles": { "claude-default": { "harness": "claude-code" } },
          "toolchain": "flutter",
          "maxTurns": 4,
          "verification": [
            { "id": "analyze", "executable": "flutter", "arguments": ["analyze"] },
            { "id": "tests", "executable": "flutter", "arguments": ["test", "--no-pub"], "timeoutSeconds": 900, "description": "unit tests" }
          ],
          "scope": { "writable": ["lib/**", "test/**"], "protected": [".git/**", "AGENTS.md"] },
          "allowCommands": ["dart format"],
          "operatingNotes": "Prefer small commits of thought."
        }
        """;

    private static IReadOnlyList<string> Problems(string json)
        => Assert.Throws<ConfigurationException>(() => ProjectConfigParser.Parse(json)).Problems;

    private const string TwoMoreProfiles = """
        "strong": { "harness": "claude-code" }, "small": { "harness": "pi" },
        """;

    private static string WithRoles(string roles, string extra = "")
        => Valid
            .Replace("\"roles\": { \"primary\": \"claude-default\" },", $"\"roles\": {roles},")
            .Replace("\"profiles\": { ", $"\"profiles\": {{ {TwoMoreProfiles} ")
            .Replace("\"version\": 2,", $"\"version\": 2, {extra}");

    // ---- role selections and the execution strategy -----------------------------------------------------------------------

    [Fact]
    public void Each_role_selects_a_profile_of_its_own_and_the_strategy_defaults_to_adaptive()
    {
        var config = ProjectConfigParser.Parse(WithRoles("""{ "primary": "strong", "worker": "small", "reviewer": "claude-default", "prover": "small" }"""));

        Assert.Equal(new RoleDefaults("strong", "small", "claude-default", "small"), config.Roles);
        Assert.Equal(ExecutionStrategy.Adaptive, config.ExecutionStrategy);
    }

    [Theory]
    [InlineData("adaptive", ExecutionStrategy.Adaptive)]
    [InlineData("primary_only", ExecutionStrategy.PrimaryOnly)]
    [InlineData("delegate_execution", ExecutionStrategy.DelegateExecution)]
    public void The_execution_strategy_is_stated_never_derived_from_the_profiles(string word, ExecutionStrategy expected)
    {
        var config = ProjectConfigParser.Parse(WithRoles("""{ "primary": "strong", "worker": "strong" }""", $"\"executionStrategy\": \"{word}\","));

        Assert.Equal(expected, config.ExecutionStrategy);
    }

    [Fact]
    public void An_unknown_execution_strategy_is_refused()
        => Assert.Contains(
            Problems(WithRoles("""{ "primary": "strong" }""", "\"executionStrategy\": \"swarm\",")),
            p => p.StartsWith("'executionStrategy' must be one of", StringComparison.Ordinal));

    [Theory]
    [InlineData("""{ "worker": "small" }""", "primary")]
    [InlineData("""{ "primary": "ghost" }""", "Primary profile 'ghost' is not defined")]
    [InlineData("""{ "primary": "strong", "worker": "ghost" }""", "Worker profile 'ghost' is not defined")]
    [InlineData("""{ "primary": "strong", "lead": "small" }""", "lead")]
    public void Role_selections_are_strict_and_nothing_stands_in_for_a_missing_profile(string roles, string problem)
        => Assert.Contains(Problems(WithRoles(roles)), p => p.Contains(problem, StringComparison.Ordinal));

    [Fact]
    public void The_name_root_is_not_a_role_and_never_selects_the_Primary()
    {
        var problems = Problems(WithRoles("""{ "root": "strong" }"""));

        Assert.Contains("'roles.root' is not a recognised setting.", problems);
        Assert.Contains("'roles.primary' is required.", problems);
    }

    [Theory]
    [InlineData("\"role\": \"primary\",", "role")]
    [InlineData("\"profile\": \"strong\",", "profile")]
    [InlineData("\"reviewerProfile\": \"strong\",", "reviewerProfile")]
    public void A_role_is_selected_only_under_roles(string member, string name)
        => Assert.Contains($"'{name}' is not a recognised setting.", Problems(WithRoles("""{ "primary": "strong" }""", member)));

    [Fact]
    public void A_version_1_file_is_refused_for_its_version_and_nothing_in_it_is_translated()
    {
        const string versionOne = """
            {
              "version": 1,
              "role": "root",
              "profile": "claude-default",
              "toolchain": "flutter",
              "verification": [ { "id": "analyze", "executable": "flutter", "arguments": ["analyze"] } ],
              "scope": { "writable": ["lib/**"] }
            }
            """;

        Assert.Equal(["Configuration version 1 is not supported; this build reads version 2 only."], Problems(versionOne));
    }

    [Fact]
    public void Changing_a_role_selection_or_the_default_strategy_does_not_change_what_a_recorded_run_may_do()
    {
        using var harness = new CliHarness(WithRoles("""{ "primary": "strong" }"""));
        var run = new TaskId(Guid.NewGuid());
        byte[] Recorded() => RunSettingsFile.Serialize(
            run,
            ProjectResolver.Resolve(harness.Workspace, harness.Workspace).Settings with { Specification = SpecificationLayout.ForTask(run) });

        var before = Recorded();
        File.WriteAllText(
            ProjectConfigLocation.Of(harness.Workspace),
            WithRoles("""{ "primary": "small", "worker": "strong" }""", "\"executionStrategy\": \"delegate_execution\","));

        Assert.Equal(before, Recorded());
    }

    [Fact]
    public void A_valid_configuration_loads_with_every_setting()
    {
        var config = ProjectConfigParser.Parse(Valid);

        Assert.Equal(new RoleDefaults("claude-default"), config.Roles);
        Assert.Equal(ExecutionStrategy.Adaptive, config.ExecutionStrategy);
        Assert.Equal("flutter", config.Toolchain);
        Assert.Equal(4, config.MaxTurns);
        Assert.Equal(["analyze", "tests"], config.Verification.Select(c => c.Id));
        Assert.Equal(["test", "--no-pub"], config.Verification[1].Arguments);
        Assert.Equal(900, config.Verification[1].TimeoutSeconds);
        Assert.Equal(ProjectConfig.DefaultCheckTimeoutSeconds, config.Verification[0].TimeoutSeconds);
        Assert.Equal(["lib/**", "test/**"], config.Writable);
        Assert.Equal(["dart format"], config.AllowCommands);
        Assert.Equal("Prefer small commits of thought.", config.OperatingNotes);
    }

    [Fact]
    public void Max_turns_is_optional_and_defaults_visibly()
        => Assert.Equal(
            ProjectConfig.DefaultMaxTurns,
            ProjectConfigParser.Parse(Valid.Replace("\"maxTurns\": 4,", string.Empty)).MaxTurns);

    [Theory]
    [InlineData("\"version\": 1")]
    [InlineData("\"version\": 3")]
    [InlineData("\"version\": 0")]
    [InlineData("\"version\": \"2\"")]
    public void An_unsupported_version_is_rejected(string replacement)
    {
        var problems = Problems(Valid.Replace("\"version\": 2", replacement));

        Assert.Contains(problems, p => p.Contains("version", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void An_unknown_member_is_rejected_not_ignored()
        => Assert.Contains("'colour' is not a recognised setting.", Problems(Valid.Replace("\"version\": 2,", "\"version\": 2, \"colour\": \"red\",")));

    [Fact]
    public void An_unknown_member_inside_a_check_or_the_scope_is_rejected_with_its_path()
    {
        var inCheck = Problems(Valid.Replace("\"id\": \"analyze\",", "\"id\": \"analyze\", \"retries\": 3,"));
        var inScope = Problems(Valid.Replace("\"writable\":", "\"readonly\": [], \"writable\":"));

        Assert.Contains("'verification[0].retries' is not a recognised setting.", inCheck);
        Assert.Contains("'scope.readonly' is not a recognised setting.", inScope);
    }

    [Fact]
    public void A_duplicate_member_is_rejected_rather_than_silently_resolved()
        => Assert.Contains(Problems(Valid.Replace("\"maxTurns\": 4,", "\"maxTurns\": 4, \"maxTurns\": 5,")), p => p.Contains("'maxTurns' appears more than once"));

    [Theory]
    [InlineData("roles")]
    [InlineData("toolchain")]
    [InlineData("verification")]
    [InlineData("scope")]
    [InlineData("version")]
    public void A_missing_required_setting_is_rejected(string name)
    {
        var document = System.Text.Json.Nodes.JsonNode.Parse(Valid)!.AsObject();
        document.Remove(name);

        Assert.Contains($"'{name}' is required.", Problems(document.ToJsonString()));
    }

    [Fact]
    public void Every_problem_is_reported_in_one_pass()
    {
        var problems = Problems("""{ "version": 2, "extra": 1 }""");

        Assert.Contains("'roles' is required.", problems);
        Assert.Contains("'toolchain' is required.", problems);
        Assert.Contains("'verification' is required.", problems);
        Assert.Contains("'scope' is required.", problems);
        Assert.Contains("'extra' is not a recognised setting.", problems);
    }

    [Fact]
    public void Duplicate_check_ids_are_rejected()
        => Assert.Contains(
            "Verification check id 'analyze' is used more than once.",
            Problems(Valid.Replace("\"id\": \"tests\"", "\"id\": \"analyze\"")));

    [Theory]
    [InlineData("workspace_scope")]
    [InlineData("workspace_stable")]
    public void A_check_cannot_shadow_the_controllers_own_sensors(string id)
        => Assert.Contains(Problems(Valid.Replace("\"id\": \"tests\"", $"\"id\": \"{id}\"")), p => p.Contains("reserved"));

    [Theory]
    [InlineData("""{ "id": "Bad Id", "executable": "x" }""")]
    [InlineData("""{ "id": "a", "executable": " x" }""")]
    [InlineData("""{ "id": "a", "executable": "" }""")]
    [InlineData("""{ "id": "a" }""")]
    [InlineData("""{ "executable": "x" }""")]
    [InlineData("""{ "id": "a", "executable": "x", "arguments": "analyze" }""")]
    [InlineData("""{ "id": "a", "executable": "x", "arguments": [1] }""")]
    [InlineData("""{ "id": "a", "executable": "x", "arguments": ["a\nb"] }""")]
    [InlineData("""{ "id": "a", "executable": "x", "timeoutSeconds": 0 }""")]
    [InlineData("""{ "id": "a", "executable": "x", "timeoutSeconds": 999999 }""")]
    [InlineData("""{ "id": "a", "executable": "x", "timeoutSeconds": "5" }""")]
    public void A_malformed_check_is_rejected(string check)
        => Assert.NotEmpty(Problems(Valid.Replace("""{ "id": "analyze", "executable": "flutter", "arguments": ["analyze"] }""", check)));

    [Fact]
    public void A_configuration_with_no_checks_is_rejected_because_completion_needs_controller_evidence()
        => Assert.Contains(Problems(WithNoChecks(Valid)), p => p.Contains("at least one check"));

    private static string WithNoChecks(string json)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        node["verification"] = new System.Text.Json.Nodes.JsonArray();

        return node.ToJsonString();
    }

    [Theory]
    [InlineData("""{ "writable": [] }""")]
    [InlineData("""{ "protected": ["x"] }""")]
    [InlineData("""{ "writable": "lib/**" }""")]
    [InlineData("""{ "writable": [""] }""")]
    public void An_impossible_or_malformed_scope_is_rejected(string scope)
        => Assert.NotEmpty(Problems(Valid.Replace("""{ "writable": ["lib/**", "test/**"], "protected": [".git/**", "AGENTS.md"] }""", scope)));

    [Fact]
    public void An_unsupported_toolchain_is_rejected_and_never_guessed()
    {
        var problems = Problems(Valid.Replace("\"flutter\"", "\"npm\""));

        Assert.Contains(problems, p => p.Contains("'npm' is not supported") && p.Contains("never detected"));
    }

    [Fact]
    public void A_selected_profile_that_is_unavailable_is_an_error_not_a_substitution()
        => Assert.Contains(Problems(Valid.Replace("\"primary\": \"claude-default\"", "\"primary\": \"codex-local\"")), p => p.Contains("'codex-local' is not defined") && p.Contains("no fallback"));

    [Theory]
    [InlineData("""["bash -c x"]""")]
    [InlineData("""["pwsh"]""")]
    [InlineData("""["git push"]""")]
    [InlineData("""["dotnet format *"]""")]
    [InlineData("""["dart format; rm x"]""")]
    [InlineData("""["dart format", "dart format"]""")]
    public void Extra_permitted_commands_stay_narrow(string commands)
        => Assert.NotEmpty(Problems(Valid.Replace("""["dart format"]""", commands)));

    [Theory]
    [InlineData("{ \"version\": 2, }")]
    [InlineData("{ \"version\": 2 /* no comments */ }")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("")]
    public void Anything_but_plain_strict_json_object_is_rejected(string json)
        => Assert.NotEmpty(Problems(json));

    // ---- resolution against a workspace -------------------------------------------------------------------------------------

    [Fact]
    public void Resolution_builds_the_existing_scope_and_check_objects_and_keeps_the_explicit_binding()
    {
        using var harness = new CliHarness(CliHarness.ValidConfig(toolchain: "flutter"));

        var project = ProjectResolver.Resolve(harness.Workspace, harness.Workspace);

        Assert.Equal("claude-default", project.Defaults.Primary.Id.Value);
        Assert.Null(project.Defaults.Worker);
        Assert.Equal(["src/"], project.Scope.AllowedPaths);
        Assert.Equal(["src/locked.txt", .. ProjectControlFiles.ProtectedPaths], project.Scope.ProtectedPaths);
        Assert.Equal("symbol_present", Assert.Single(project.Checks).Id.Value);
        Assert.Equal("git", project.Checks[0].Executable);
        Assert.Equal(64, project.ConfigSha256.Length);

        var selections = RoleBindingResolver.SelectForStart(project, new Dictionary<RoleId, ProfileId>(), project.Config.ExecutionStrategy, requireReview: false, requireProve: false);
        var definition = project.Settings.ToDefinition("do it", [.. selections.Select(s => s.Binding)]);
        Assert.Equal(project.Defaults.Primary.Id, definition.PrimaryProfile);
        Assert.Null(definition.WorkerProfile);
    }

    [Fact]
    public void The_toolchain_never_chooses_the_profile()
    {
        foreach (var toolchain in new[] { "dotnet", "flutter" })
        {
            using var harness = new CliHarness(CliHarness.ValidConfig(toolchain: toolchain));

            Assert.Equal("claude-default", ProjectResolver.Resolve(harness.Workspace, harness.Workspace).Defaults.Primary.Id.Value);
        }
    }

    [Fact]
    public void Tool_policy_comes_from_the_toolchain_plus_narrow_extras_and_the_baseline_denials_always_apply()
    {
        using var harness = new CliHarness(CliHarness.ValidConfig(toolchain: "flutter", extra: "\"allowCommands\": [\"dart format\"],"));

        var policy = ProjectResolver.Resolve(harness.Workspace, harness.Workspace).Settings.ToolPolicy;

        Assert.Contains("Bash(flutter analyze:*)", policy.AllowedTools);
        Assert.Contains("Bash(dart format:*)", policy.AllowedTools);
        Assert.DoesNotContain("Bash(dotnet test:*)", policy.AllowedTools);
        Assert.All(ClaudeCodeToolPolicy.BaselineDeniedTools, denied => Assert.Contains(denied, policy.DeniedTools));
        Assert.Contains("Bash(git commit:*)", policy.DeniedTools);
        Assert.DoesNotContain(policy.AllowedTools, tool => tool.Contains("git commit") || tool.Contains("git push"));
    }

    [Theory]
    [InlineData("flutter")]
    [InlineData("dotnet")]
    [InlineData("custom")]
    public void Every_toolchain_pre_approves_read_only_git_and_tells_the_agent_that_every_other_git_command_is_refused(string toolchain)
    {
        var project = Toolchain.Find(toolchain)!;

        Assert.All(ClaudeCodeToolPolicy.ReadOnlyGitTools, rule => Assert.Contains(rule, project.AllowedTools));
        Assert.Contains("Git is for inspection only", project.OperatingNotes);
        Assert.Contains("every other Git command, including `git -C <dir>` and `git --no-pager`, is refused.", project.OperatingNotes);
    }

    [Fact]
    public void A_project_cannot_pre_approve_a_prohibited_git_command()
    {
        var problems = Problems(Valid.Replace("""["dart format"]""", """["git commit", "git push"]"""));

        Assert.Contains(problems, p => p.Contains("git commit"));
        Assert.Contains(problems, p => p.Contains("git push"));
    }

    [Fact]
    public void The_shipped_example_is_valid_and_states_explicit_claude_settings_and_no_machine_specific_model()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgenticWorkflow.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        var config = ProjectConfigParser.Parse(File.ReadAllText(Path.Combine(directory.FullName, "examples", "agenticworkflow.json")));

        var claude = Assert.Single(config.DefinedProfiles, p => p.Id == config.Roles.Primary);
        Assert.Equal("claude-code", claude.Harness);
        Assert.NotNull(claude.Model);
        Assert.NotNull(claude.Reasoning);

        // Pi's model ids are the machine's own; the example uses Pi's native defaults and says so.
        var pi = Assert.Single(config.DefinedProfiles, p => p.Harness == "pi");
        Assert.Null(pi.Model);
        Assert.Null(pi.Reasoning);
        Assert.Contains("native default", pi.Description);
        Assert.Contains(config.Toolchain, Toolchain.All.Select(t => t.Id));
    }

    [Fact]
    public void A_custom_toolchain_has_no_built_in_commands_only_what_the_project_lists_and_read_only_git()
    {
        using var harness = new CliHarness(CliHarness.ValidConfig(toolchain: "custom", extra: "\"allowCommands\": [\"make verify\"], \"operatingNotes\": \"Run make verify once.\","));

        var project = ProjectResolver.Resolve(harness.Workspace, harness.Workspace);
        var policy = project.Settings.ToolPolicy;

        Assert.Equal("custom", project.Toolchain.Id);
        Assert.Equal([.. ClaudeCodeToolPolicy.ReadOnlyGitTools, "Bash(make verify:*)"], policy.AllowedTools);
        Assert.DoesNotContain(policy.AllowedTools, tool => tool.Contains("dotnet") || tool.Contains("flutter") || tool.Contains("dart"));
        Assert.Empty(project.Toolchain.AdditionalDeniedTools);
        Assert.All(ClaudeCodeToolPolicy.BaselineDeniedTools, denied => Assert.Contains(denied, policy.DeniedTools));
        Assert.DoesNotContain("dotnet", project.Toolchain.OperatingNotes, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("flutter", project.Toolchain.OperatingNotes, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("Run make verify once.", project.Settings.OperatingNotes, StringComparison.Ordinal);
    }

    [Fact]
    public void A_custom_toolchain_still_needs_a_stated_verification_list_and_bounded_commands()
    {
        var custom = Valid.Replace("\"flutter\"", "\"custom\"");
        var missing = Problems(WithoutVerification(custom, string.Empty));
        var interpreter = Problems(custom.Replace("""["dart format"]""", """["bash -c x"]"""));

        Assert.Contains(missing, p => p.Contains("verification"));
        Assert.Contains(interpreter, p => p.Contains("starts other programs") || p.Contains("must be words"));
    }

    [Fact]
    public void A_custom_toolchain_may_start_with_no_check_when_a_person_accepts_every_result()
    {
        var custom = WithoutVerification(Valid.Replace("\"flutter\"", "\"custom\""), "\"verification\": [],");
        var judged = custom.Replace("\"version\": 2,", "\"version\": 2, \"acceptance\": \"human\",");

        var config = ProjectConfigParser.Parse(judged);
        var unjudged = Problems(custom);

        Assert.Empty(config.Verification);
        Assert.Contains(unjudged, p => p.Contains("'acceptance' must be 'human'"));
    }

    [Theory]
    [InlineData("flutter")]
    [InlineData("dotnet")]
    public void A_toolchain_with_conventional_checks_still_needs_at_least_one(string toolchain)
    {
        var json = WithoutVerification(Valid.Replace("\"flutter\"", $"\"{toolchain}\""), "\"verification\": [],")
            .Replace("\"version\": 2,", "\"version\": 2, \"acceptance\": \"human\",");

        Assert.Contains(Problems(json), p => p.Contains("'verification' must list at least one check"));
    }

    private static string WithoutVerification(string json, string replacement)
        => System.Text.RegularExpressions.Regex.Replace(json, @"""verification"": \[.*?\],\s*(?=""scope"")", replacement, System.Text.RegularExpressions.RegexOptions.Singleline);

    [Theory]
    [InlineData("Custom")]
    [InlineData("CUSTOM")]
    [InlineData("customs")]
    [InlineData("unity")]
    [InlineData("")]
    public void The_toolchain_is_an_exact_known_word_never_free_text(string word)
    {
        var problems = Problems(Valid.Replace("\"flutter\"", $"\"{word}\""));

        Assert.NotEmpty(problems);
        Assert.Contains(problems, p => p.Contains("'custom'") || p.Contains("toolchain"));
    }

    [Fact]
    public void A_valid_custom_configuration_parses()
    {
        var config = ProjectConfigParser.Parse(Valid.Replace("\"flutter\"", "\"custom\""));

        Assert.Equal("custom", config.Toolchain);
    }

    [Fact]
    public void The_default_claude_tool_policy_is_what_it_was_before_the_cli_plus_the_refusal_of_the_workflow_s_own_command_line()
    {
        var policy = new ClaudeCodeToolPolicy();

        Assert.Equal(
            [
                "Bash(dotnet test:*)", "Bash(dotnet build:*)",
                "Bash(git grep:*)", "Bash(git diff:*)", "Bash(git status:*)", "Bash(git ls-files:*)", "Bash(git log:*)", "Bash(git show:*)", "Bash(git rev-parse:*)", "Bash(git blame:*)",
                "PowerShell(git grep:*)", "PowerShell(git diff:*)", "PowerShell(git status:*)", "PowerShell(git ls-files:*)", "PowerShell(git log:*)", "PowerShell(git show:*)",
                "PowerShell(git rev-parse:*)", "PowerShell(git blame:*)",
            ],
            policy.AllowedTools);
        Assert.Equal(70, policy.DeniedTools.Count);
        Assert.All(ClaudeCodeToolPolicy.WorkflowCliDeniedTools, rule => Assert.Contains(rule, policy.DeniedTools));
        Assert.Equal("Bash(git add:*)", policy.DeniedTools[0]);
        Assert.Equal("WebSearch", policy.DeniedTools[^1]);
    }

    [Theory]
    [InlineData("""["src/**", "src/**"]""", """["src/"]""", true)]
    [InlineData("""["src/a.txt"]""", """["src/**"]""", true)]
    [InlineData("""["src/**"]""", """["src/**"]""", true)]
    [InlineData("""["src/*.cs"]""", """[]""", true)]
    [InlineData("""["../outside"]""", """[]""", true)]
    [InlineData("""["/abs"]""", """[]""", true)]
    [InlineData("""["C:/abs"]""", """[]""", true)]
    [InlineData("""["src/**"]""", """["**"]""", true)]
    [InlineData("""["src/**"]""", """["src/locked.txt"]""", false)]
    [InlineData("""["**"]""", """[".git/**"]""", false)]
    public void Scope_patterns_are_translated_onto_the_existing_matcher_and_impossible_ones_fail(string writable, string protectedPaths, bool fails)
    {
        var json = CliHarness.ValidConfig().Replace("""{ "writable": ["src/**"], "protected": ["src/locked.txt"] }""", $$"""{ "writable": {{writable}}, "protected": {{protectedPaths}} }""");
        using var harness = new CliHarness(json);

        if (fails)
            Assert.Throws<ConfigurationException>(() => ProjectResolver.Resolve(harness.Workspace, harness.Workspace));
        else
            ProjectResolver.Resolve(harness.Workspace, harness.Workspace);
    }

    [Fact]
    public void Everywhere_means_no_allow_list_and_a_directory_pattern_means_a_prefix()
    {
        using var everywhere = new CliHarness(CliHarness.ValidConfig().Replace("\"src/**\"", "\"**\""));

        Assert.Empty(ProjectResolver.Resolve(everywhere.Workspace, everywhere.Workspace).Scope.AllowedPaths);
    }

    [Fact]
    public void A_missing_configuration_fails_clearly_and_is_never_created()
    {
        using var harness = new CliHarness();

        var e = Assert.Throws<ConfigurationException>(() => ProjectResolver.Resolve(harness.Workspace, harness.Workspace));

        Assert.Contains("No project configuration", e.Problems[0]);
        Assert.False(File.Exists(ProjectConfigLocation.Of(harness.Workspace)));
    }

    [Fact]
    public void A_missing_workspace_fails_clearly()
        => Assert.Contains("does not exist", Assert.Throws<ConfigurationException>(() => ProjectResolver.Resolve(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), Path.GetTempPath())).Problems[0]);
}
