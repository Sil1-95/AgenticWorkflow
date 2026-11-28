using System.Text.Json;
using System.Text.Json.Nodes;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Configuration;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// Through the real CLI composition: where a project's configuration is found, and that no agent may change the product's control files as part of its work, whatever
/// the project's scope says, while a change a person makes through the product is never taken for a task's.
/// </summary>
public sealed class ProjectConfigProtectionCliTests
{
    private const string Config = ProjectControlFiles.ConfigPath;

    /// <summary>A file of the same name at the workspace root, which means nothing to the product.</summary>
    private const string RootFile = ProjectControlFiles.ConfigFileName;

    /// <summary>A configuration that protects nothing of its own accord and lets the agent write anywhere.</summary>
    private static readonly string Open = CliHarness.ValidConfig().Replace("\"src/**\"", "\"**\"").Replace("\"src/locked.txt\"", string.Empty);

    /// <summary>A harness whose agent writes the file the check looks for and, when <paramref name="alsoWrites"/> names one, creates or appends to that too.</summary>
    private static CliHarness NewHarness(string? config = null, string? alsoWrites = null)
    {
        var harness = new CliHarness(config);
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Runtime.Turn = (turn, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), $"{CliHarness.Symbol} {turn}\n");

            if (alsoWrites is not null)
            {
                var path = Path.Combine(workspace, alsoWrites.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, "\n");
            }

            return Task.FromResult(AgentTurnOutcome.Done);
        };

        return harness;
    }

    private static async Task<JsonElement> InspectAsync(CliHarness harness)
    {
        var result = await harness.RunSeparatelyAsync("project", "inspect", "--workspace", harness.Workspace);

        return JsonDocument.Parse(result.Out).RootElement.Clone();
    }

    private static string InitRequest(CliHarness harness)
    {
        var path = Path.Combine(harness.Home, $"init-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            {
              "toolchain": "custom",
              "roles": { "primary": "claude-default" },
              "profiles": [ { "id": "claude-default", "harness": "claude-code" } ],
              "verification": [],
              "writable": ["**"],
              "acceptance": "human"
            }
            """);

        return path;
    }

    private static async Task AssertRefusedAsProtectedAsync(CliHarness harness, string changed)
    {
        var exit = await harness.RunAsync("run", "task");

        Assert.True(exit == 12, $"{exit}: {harness.Out}{harness.Error}");
        Assert.Contains("protected path changed", harness.Out.ToString());
        Assert.Contains(changed, harness.Out.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    // ---- where it is -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_project_s_configuration_is_found_used_and_protected_though_it_does_not_say_so()
    {
        using var harness = NewHarness(alsoWrites: Config);
        harness.Write(Config, Open);

        await AssertRefusedAsProtectedAsync(harness, Config);

        var settings = Assert.Single(harness.Factory.Settings);
        Assert.Equal(ProjectConfigLocation.Of(harness.Workspace), settings.ConfigPath);
        Assert.Equal(ProjectControlFiles.ProtectedPaths, settings.Scope.ProtectedPaths);
    }

    [Theory]
    [InlineData(RootFile)]
    [InlineData("settings/agenticworkflow.json")]
    [InlineData(".aw/project.json")]
    public async Task Only_the_file_in_the_product_s_folder_sets_a_project_up(string elsewhere)
    {
        using var harness = NewHarness();
        harness.Write(elsewhere, Open);

        Assert.Equal(2, await harness.RunAsync("run", "task"));
        Assert.Contains("No project configuration", harness.Error.ToString());
        Assert.Empty(harness.Factory.Runtime.StartRequests);

        harness.ResetOutput();
        Assert.Equal(2, await harness.RunAsync("show"));
        Assert.Contains("No project configuration", harness.Error.ToString());

        var inspection = await InspectAsync(harness);
        Assert.Equal(("missing", ProjectConfigLocation.Of(harness.Workspace)), (inspection.GetProperty("configState").GetString(), inspection.GetProperty("configPath").GetString()));

        var loaded = await harness.RunSeparatelyAsync("project", "config", "--workspace", harness.Workspace);
        Assert.Equal(2, loaded.Exit);
        Assert.Equal("missing", JsonDocument.Parse(loaded.Out).RootElement.GetProperty("state").GetString());
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{ \"version\": 99 }")]
    public async Task A_root_file_of_the_same_name_has_no_say_in_a_project_that_is_set_up(string content)
    {
        using var harness = NewHarness(Open);
        harness.Write(RootFile, content);

        var exit = await harness.RunAsync("run", "task");

        Assert.True(exit == 17, $"{exit}: {harness.Out}{harness.Error}");
        Assert.Equal(ProjectConfigLocation.Of(harness.Workspace), Assert.Single(harness.Factory.Settings).ConfigPath);
        var inspection = await InspectAsync(harness);
        Assert.Equal("ready", inspection.GetProperty("configState").GetString());
        Assert.Equal(content, File.ReadAllText(Path.Combine(harness.Workspace, RootFile)));
    }

    [Theory]
    [InlineData("run", "task")]
    [InlineData("show")]
    [InlineData("project", "inspect")]
    [InlineData("project", "config")]
    [InlineData("project", "init")]
    [InlineData("project", "update")]
    [InlineData("doctor")]
    [InlineData("status", "0197d2e1-5c3a-7b8e-9f10-2a3b4c5d6e7f")]
    [InlineData("continue", "0197d2e1-5c3a-7b8e-9f10-2a3b4c5d6e7f")]
    public async Task No_command_takes_a_configuration_file(params string[] command)
    {
        using var harness = NewHarness(Open);

        var exit = await harness.RunAsync([.. command, "--config", ProjectConfigLocation.Of(harness.Workspace)]);

        Assert.Equal(2, exit);
        Assert.Contains("Unknown option '--config'", harness.Error.ToString());
        Assert.Empty(harness.Factory.Runtime.StartRequests);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("run", "--help")]
    [InlineData("show", "--help")]
    [InlineData("project", "--help")]
    [InlineData("doctor", "--help")]
    [InlineData("ctl", "--help")]
    public async Task No_help_mentions_a_configuration_option(params string[] command)
    {
        using var harness = NewHarness();

        Assert.Equal(0, await harness.RunAsync(command));

        Assert.NotEmpty(harness.Out.ToString());
        Assert.DoesNotContain("--config", harness.Out.ToString());
    }

    [Fact]
    public async Task A_project_is_initialised_in_its_own_folder_which_the_next_inspection_reads()
    {
        using var harness = NewHarness();

        var result = await harness.RunSeparatelyAsync("project", "init", "--workspace", harness.Workspace, "--request-file", InitRequest(harness));

        Assert.True(result.Exit == 0, result.Out + result.Error);
        var path = ProjectConfigLocation.Of(harness.Workspace);
        Assert.Equal(path, JsonDocument.Parse(result.Out).RootElement.GetProperty("configPath").GetString());
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(Path.Combine(harness.Workspace, RootFile)));
        Assert.Equal([ProjectControlFiles.ConfigFileName], Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!).Select(Path.GetFileName));
        Assert.False(File.Exists(Path.Combine(harness.Workspace, ".gitignore")));

        var inspection = await InspectAsync(harness);
        Assert.Equal(("ready", path), (inspection.GetProperty("configState").GetString(), inspection.GetProperty("configPath").GetString()));
    }

    [Fact]
    public async Task A_project_that_has_a_configuration_is_not_initialised_again()
    {
        using var harness = NewHarness(Open);

        var result = await harness.RunSeparatelyAsync("project", "init", "--workspace", harness.Workspace, "--request-file", InitRequest(harness));

        Assert.Equal(2, result.Exit);
        Assert.Contains("already exists", result.Out);
        Assert.Equal(Open, File.ReadAllText(ProjectConfigLocation.Of(harness.Workspace)));
    }

    [Fact]
    public async Task A_root_file_of_the_same_name_does_not_stop_a_project_being_initialised_and_is_left_alone()
    {
        using var harness = NewHarness();
        harness.Write(RootFile, Open);

        var result = await harness.RunSeparatelyAsync("project", "init", "--workspace", harness.Workspace, "--request-file", InitRequest(harness));

        Assert.True(result.Exit == 0, result.Out + result.Error);
        Assert.True(File.Exists(ProjectConfigLocation.Of(harness.Workspace)));
        Assert.Equal(Open, File.ReadAllText(Path.Combine(harness.Workspace, RootFile)));
    }

    // ---- what is protected -------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Config)]
    [InlineData(".aw/notes.md")]
    [InlineData(".aw/deeper/state.json")]
    [InlineData(".AW/Other.json")]
    public async Task No_agent_creates_or_changes_the_product_s_control_files_though_the_project_lets_it_write_anywhere(string written)
    {
        using var harness = NewHarness(Open, alsoWrites: written);

        await AssertRefusedAsProtectedAsync(harness, written);
    }

    [Theory]
    [InlineData(RootFile)]
    [InlineData("AgenticWorkflow.JSON")]
    public async Task A_root_file_of_the_same_name_is_the_agent_s_to_write_like_any_other(string written)
    {
        using var harness = NewHarness(Open, alsoWrites: written);

        var exit = await harness.RunAsync("run", "task");

        Assert.True(exit == 17, $"{exit}: {harness.Out}{harness.Error}");
        Assert.DoesNotContain("protected path", harness.Out.ToString());
        Assert.DoesNotContain(RootFile, Assert.Single(harness.Factory.Settings).Scope.ProtectedPaths);
    }

    [Theory]
    [InlineData(".aw/notes.md")]
    [InlineData(Config)]
    public async Task A_writable_scope_that_names_them_does_not_open_them(string written)
    {
        var scope = CliHarness.ValidConfig().Replace("\"src/**\"", "\"src/**\", \".aw/**\"");
        using var harness = NewHarness(scope, alsoWrites: written);

        await AssertRefusedAsProtectedAsync(harness, written);
    }

    [Theory]
    [InlineData(Config)]
    [InlineData(".aw/notes.md")]
    public async Task An_agent_s_write_is_seen_though_Git_ignores_the_file(string written)
    {
        using var harness = NewHarness(Open, alsoWrites: written);
        harness.Write(".gitignore", ".aw/\n");

        await AssertRefusedAsProtectedAsync(harness, written);
    }

    [Fact]
    public async Task An_agent_cannot_remove_the_configuration_either()
    {
        using var harness = NewHarness(Open);
        var work = harness.Factory.Runtime.Turn;
        harness.Factory.Runtime.Turn = (turn, workspace, cancellationToken) =>
        {
            File.Delete(ProjectConfigLocation.Of(workspace));

            return work(turn, workspace, cancellationToken);
        };

        await AssertRefusedAsProtectedAsync(harness, Config);
    }

    [Fact]
    public async Task An_agent_cannot_put_a_file_where_the_product_s_folder_was()
    {
        using var harness = NewHarness(Open);
        var work = harness.Factory.Runtime.Turn;
        harness.Factory.Runtime.Turn = (turn, workspace, cancellationToken) =>
        {
            var folder = Path.Combine(workspace, ProjectControlFiles.ReservedDirectory);

            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);

            File.WriteAllText(folder, "{}");

            return work(turn, workspace, cancellationToken);
        };

        await AssertRefusedAsProtectedAsync(harness, ProjectControlFiles.ReservedDirectory);
    }

    [Fact]
    public void What_the_project_already_protects_is_not_listed_twice()
    {
        using var harness = NewHarness(CliHarness.ValidConfig().Replace("\"src/locked.txt\"", "\".aw/**\""));

        var project = ProjectResolver.Resolve(harness.Workspace, harness.Workspace);

        Assert.Equal(ProjectControlFiles.ProtectedPaths, project.Settings.Scope.ProtectedPaths);
    }

    [Fact]
    public void The_shipped_example_need_not_list_what_is_always_protected()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgenticWorkflow.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        using var harness = NewHarness(File.ReadAllText(Path.Combine(directory.FullName, "examples", ProjectControlFiles.ConfigFileName)));

        var project = ProjectResolver.Resolve(harness.Workspace, harness.Workspace);

        Assert.All(ProjectControlFiles.ProtectedPaths, path => Assert.Contains(path, project.Settings.Scope.ProtectedPaths));
        Assert.DoesNotContain(project.Config.Protected, path => path.Contains(ProjectControlFiles.ConfigFileName, StringComparison.OrdinalIgnoreCase));
    }

    // ---- a person's change while a task is under way -------------------------------------------------------------------------------------

    [Fact]
    public async Task A_change_saved_through_the_product_while_a_task_works_leaves_it_working_as_it_started()
    {
        using var harness = NewHarness(Open);
        var work = harness.Factory.Runtime.Turn;
        var saved = -1;
        harness.Factory.Runtime.Turn = async (turn, workspace, cancellationToken) =>
        {
            if (turn == 1)
                saved = (await ProjectConfigCliTests.UpdateAsync(harness, config => { config["maxTurns"] = 9; config["writable"] = new JsonArray("docs/**"); })).Exit;

            return await work(turn, workspace, cancellationToken);
        };

        Assert.Equal(17, await harness.RunAsync("run", "task"));

        Assert.Equal(0, saved);
        Assert.DoesNotContain("protected path", harness.Out.ToString());
        var runId = harness.PrintedRunId();
        var gate = harness.PrintedGateId();
        harness.ResetOutput();
        Assert.Equal(17, await harness.RunAsync("request-changes", runId.ToString(), "--gate", gate.ToString(), "--feedback", "again"));
        Assert.All(harness.Factory.Settings, settings => Assert.Equal((3, 0), (settings.MaxTurns, settings.Scope.AllowedPaths.Count)));
        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString()));

        harness.ResetOutput();
        await harness.RunAsync("run", "next task");
        var next = harness.Factory.Settings[^1];
        Assert.Equal((9, "docs/"), (next.MaxTurns, Assert.Single(next.Scope.AllowedPaths)));
    }
}
