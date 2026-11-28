using System.Text.Json;
using System.Text.Json.Nodes;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// <c>aw project config</c> and <c>aw project update</c> through the real CLI composition: the one way the product changes a project's configuration. It is validated
/// as <c>aw run</c> reads it, replaces the file whole and only while it is the file that was edited, changes no task, and no task under way takes it for its own work.
/// </summary>
public sealed class ProjectConfigCliTests
{
    private const string Config = """
        {
          "version": 2,
          "acceptance": "human",
          "profiles": {
            "claude-strong": { "harness": "claude-code", "model": "opus", "reasoning": "high", "description": "Owns tasks" },
            "claude-small": { "harness": "claude-code", "model": "sonnet" },
            "pi-small": { "harness": "pi", "model": "llama/small", "reasoning": "low" }
          },
          "roles": { "primary": "claude-strong", "worker": "pi-small" },
          "toolchain": "dotnet",
          "maxTurns": 3,
          "verification": [
            { "id": "symbol_present", "executable": "git", "arguments": ["grep", "--untracked", "-q", "-F", "AW_SCRIPTED_SYMBOL", "--", "src"], "description": "The symbol exists" }
          ],
          "scope": { "writable": ["src/**"], "protected": ["src/locked.txt"] },
          "allowCommands": ["dotnet format"],
          "operatingNotes": "Keep it small."
        }
        """;

    private static CliHarness NewHarness(string? config = Config)
    {
        var harness = new CliHarness(config);
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();
        harness.Factory.Runtime.Turn = (turn, workspace, _) =>
        {
            Implement(workspace, turn);

            return Task.FromResult(AgentTurnOutcome.Done);
        };

        return harness;
    }

    private static void Implement(string workspace, int turn)
        => File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), $"{CliHarness.Symbol} {turn}\n");

    private static string ConfigPath(CliHarness harness) => ProjectConfigLocation.Of(harness.Workspace);

    private static async Task<(int Exit, JsonObject Reply)> LoadAsync(CliHarness harness)
    {
        var result = await harness.RunSeparatelyAsync("project", "config", "--workspace", harness.Workspace);

        return (result.Exit, JsonNode.Parse(result.Out)!.AsObject());
    }

    private static async Task<(int Exit, JsonObject Reply)> SendAsync(CliHarness harness, JsonObject request)
    {
        var file = Path.Combine(harness.Home, $"update-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, request.ToJsonString());

        var result = await harness.RunSeparatelyAsync("project", "update", "--workspace", harness.Workspace, "--request-file", file);

        Assert.False(File.Exists(file));

        return (result.Exit, JsonNode.Parse(result.Out)!.AsObject());
    }

    /// <summary>Loads the configuration, applies <paramref name="change"/> to it and saves it, as an editor does.</summary>
    internal static async Task<(int Exit, JsonObject Reply)> UpdateAsync(CliHarness harness, Action<JsonObject> change)
    {
        var (_, loaded) = await LoadAsync(harness);
        var config = loaded["config"]!.DeepClone().AsObject();
        change(config);

        return await SendAsync(harness, new JsonObject { ["expectedFingerprint"] = loaded["fingerprint"]!.GetValue<string>(), ["config"] = config });
    }

    private static string Problems(JsonObject reply) => string.Join("\n", reply["problems"]!.AsArray().Select(p => p!.GetValue<string>()));

    private static ProjectConfig Read(CliHarness harness) => ProjectConfigParser.Parse(File.ReadAllText(ConfigPath(harness)));

    private static async Task<WorkflowTask> TaskAsync(CliHarness harness, TaskId runId)
        => (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Task;

    private static void NothingWasLeftBehind(CliHarness harness)
        => Assert.Equal([ProjectControlFiles.ConfigFileName], Directory.GetFiles(Path.GetDirectoryName(ConfigPath(harness))!).Select(file => Path.GetFileName(file)!).ToArray());

    // ---- loading and saving ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_configuration_is_loaded_whole_with_the_fingerprint_of_the_file()
    {
        using var harness = NewHarness();

        var (exit, reply) = await LoadAsync(harness);

        Assert.Equal(0, exit);
        Assert.True(reply["ok"]!.GetValue<bool>());
        Assert.Equal(ProjectResolver.Resolve(harness.Workspace, harness.Workspace).ConfigSha256, reply["fingerprint"]!.GetValue<string>());
        var config = reply["config"]!;
        Assert.Equal(["claude-strong", "claude-small", "pi-small"], config["profiles"]!.AsArray().Select(p => p!["id"]!.GetValue<string>()).ToArray());
        Assert.Equal("high", config["profiles"]![0]!["reasoning"]!.GetValue<string>());
        Assert.Equal("pi-small", config["roles"]!["worker"]!.GetValue<string>());
        Assert.Null(config["roles"]!["reviewer"]);
        Assert.Equal("adaptive", config["executionStrategy"]!.GetValue<string>());
        Assert.Equal("The symbol exists", config["verification"]![0]!["description"]!.GetValue<string>());
        Assert.Equal("dotnet format", config["allowCommands"]![0]!.GetValue<string>());
        Assert.Equal("Keep it small.", config["operatingNotes"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "missing")]
    [InlineData("""{ "version": 2, "nonsense": true }""", "invalid")]
    public async Task A_project_without_a_readable_configuration_has_nothing_to_edit(string? config, string state)
    {
        using var harness = NewHarness(config);

        var (exit, reply) = await LoadAsync(harness);

        Assert.Equal(2, exit);
        Assert.Equal(state, reply["state"]!.GetValue<string>());
        Assert.NotEmpty(Problems(reply));
        Assert.Null(reply["config"]);
    }

    [Fact]
    public async Task Saving_what_was_loaded_changes_nothing_in_the_file()
    {
        using var harness = NewHarness();
        var before = File.ReadAllBytes(ConfigPath(harness));

        var (exit, reply) = await UpdateAsync(harness, _ => { });

        Assert.Equal(0, exit);
        Assert.False(reply["changed"]!.GetValue<bool>());
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(harness)));
    }

    [Fact]
    public async Task A_valid_update_replaces_the_file_and_the_next_load_shows_it()
    {
        using var harness = NewHarness();

        var (exit, reply) = await UpdateAsync(harness, config =>
        {
            config["roles"] = new JsonObject { ["primary"] = "claude-small", ["worker"] = "claude-small", ["reviewer"] = "pi-small", ["prover"] = "claude-strong" };
            config["executionStrategy"] = "delegate_execution";
            config["profiles"]!.AsArray().Add(new JsonObject { ["id"] = "claude-fast", ["harness"] = "claude-code", ["model"] = "haiku" });
        });

        Assert.Equal(0, exit);
        Assert.True(reply["ok"]!.GetValue<bool>());
        Assert.True(reply["changed"]!.GetValue<bool>());

        var written = Read(harness);
        Assert.Equal(new RoleDefaults("claude-small", "claude-small", "pi-small", "claude-strong"), written.Roles);
        Assert.Equal(ExecutionStrategy.DelegateExecution, written.ExecutionStrategy);
        Assert.Equal(["claude-strong", "claude-small", "pi-small", "claude-fast"], written.DefinedProfiles.Select(p => p.Id).ToArray());
        Assert.Equal(["dotnet format"], written.AllowCommands);
        Assert.Equal("Keep it small.", written.OperatingNotes);

        var (_, reloaded) = await LoadAsync(harness);
        Assert.Equal(reply["fingerprint"]!.GetValue<string>(), reloaded["fingerprint"]!.GetValue<string>());
        NothingWasLeftBehind(harness);

        // the next task uses the new defaults
        Assert.NotEqual(2, await harness.RunAsync("run", "task"));
        var task = await TaskAsync(harness, harness.PrintedRunId());
        Assert.Equal("claude-small", task.PrimaryBinding!.Profile.Id.Value);
        Assert.Equal(ExecutionStrategy.DelegateExecution, task.ExecutionStrategy);
    }

    [Theory]
    [InlineData("claude-strong", true)]
    [InlineData(null, false)]
    public async Task A_role_default_can_be_removed_but_the_Primary_s_cannot(string? primary, bool accepted)
    {
        using var harness = NewHarness();

        var (exit, _) = await UpdateAsync(harness, config => config["roles"] = new JsonObject { ["primary"] = primary });

        Assert.Equal(accepted ? 0 : 2, exit);
        Assert.Equal(accepted ? null : "pi-small", Read(harness).Roles.Worker);
    }

    [Fact]
    public async Task A_profile_can_be_edited_and_removed()
    {
        using var harness = NewHarness();

        var (exit, _) = await UpdateAsync(harness, config =>
        {
            var profiles = config["profiles"]!.AsArray();
            profiles[0]!["reasoning"] = "max";
            profiles.RemoveAt(1);
        });

        Assert.Equal(0, exit);
        Assert.Equal([("claude-strong", "max"), ("pi-small", "low")], Read(harness).DefinedProfiles.Select(p => (p.Id, p.Reasoning!)).ToArray());
    }

    [Fact]
    public async Task What_is_loaded_and_inspected_after_a_save_is_exactly_the_saved_profiles_and_no_other()
    {
        using var harness = NewHarness();

        var (exit, _) = await UpdateAsync(harness, config =>
        {
            var profiles = config["profiles"]!.AsArray();
            profiles[0]!["id"] = "claude-lead";
            profiles.RemoveAt(1);
            config["roles"] = new JsonObject { ["primary"] = "claude-lead" };
        });

        Assert.Equal(0, exit);
        string[] saved = ["claude-lead", "pi-small"];
        static string[] Ids(JsonNode profiles) => [.. profiles.AsArray().Select(p => p!["id"]!.GetValue<string>())];

        var (_, reloaded) = await LoadAsync(harness);
        Assert.Equal(saved, Ids(reloaded["config"]!["profiles"]!));

        var inspected = await harness.RunSeparatelyAsync("project", "inspect", "--workspace", harness.Workspace);
        Assert.Equal(saved, Ids(JsonNode.Parse(inspected.Out)!["profiles"]!));
    }

    [Fact]
    public async Task A_configuration_of_another_version_is_refused_and_never_rewritten()
    {
        var other = Config.Replace("\"version\": 2", "\"version\": 1");
        using var harness = NewHarness(other);
        var before = File.ReadAllBytes(ConfigPath(harness));

        var (exit, reply) = await LoadAsync(harness);

        Assert.Equal(2, exit);
        Assert.Equal("invalid", reply["state"]!.GetValue<string>());
        Assert.Contains("Configuration version 1 is not supported", Problems(reply));
        Assert.Null(reply["config"]);
        Assert.Equal(2, await harness.RunAsync("run", "task"));
        Assert.Empty(new RunStore(harness.Home).ListRunIds());
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(harness)));
        NothingWasLeftBehind(harness);
    }

    // ---- refusals ------------------------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string> RefusedChanges => new()
    {
        { """{ "roles": { "primary": "claude-strong", "worker": "ghost" } }""", "Worker profile 'ghost' is not defined" },
        { """{ "roles": { "primary": "claude-strong", "reviewer": "ghost" } }""", "Reviewer profile 'ghost' is not defined" },
        { """{ "profiles": [ { "id": "claude-strong", "harness": "not-a-harness" } ] }""", "harness" },
        { """{ "profiles": [ { "id": "claude-strong", "harness": "claude-code", "model": "--yolo please" } ] }""", "model" },
        { """{ "profiles": [ { "id": "claude-strong", "harness": "pi" }, { "id": "claude-strong", "harness": "pi" } ] }""", "used more than once" },
        { """{ "profiles": [] }""", "Primary profile 'claude-strong' is not defined" },
        { """{ "executionStrategy": "sometimes" }""", "executionStrategy" },
        { """{ "toolchain": "unity" }""", "unity" },
        { """{ "writable": ["src/*.cs"] }""", "wildcard" },
        { """{ "verification": [ { "id": "x", "executable": "powershell", "arguments": ["-c", "anything"] } ] }""", "starts other programs" },
        { """{ "verification": [] }""", "at least one check" },
        { """{ "allowCommands": ["git push"] }""", "Git access is fixed" },
        { """{ "args": ["--yolo"] }""", "args" },
    };

    [Theory]
    [MemberData(nameof(RefusedChanges))]
    public async Task An_update_the_product_could_not_run_is_refused_and_leaves_the_file_as_it_was(string change, string problem)
    {
        using var harness = NewHarness();
        var before = File.ReadAllBytes(ConfigPath(harness));

        var (exit, reply) = await UpdateAsync(harness, config =>
        {
            foreach (var (name, value) in JsonNode.Parse(change)!.AsObject())
                config[name] = value?.DeepClone();
        });

        Assert.Equal(2, exit);
        Assert.False(reply["ok"]!.GetValue<bool>());
        Assert.False(reply["conflict"]!.GetValue<bool>());
        Assert.Contains(problem, Problems(reply));
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(harness)));
        NothingWasLeftBehind(harness);
    }

    [Fact]
    public async Task A_check_written_by_hand_stays_while_it_is_left_as_it_was()
    {
        using var harness = NewHarness(Config.Replace("\"executable\": \"git\"", "\"executable\": \"bash\""));

        Assert.Equal(0, (await UpdateAsync(harness, config => config["maxTurns"] = 4)).Exit);
        Assert.Equal("bash", Assert.Single(Read(harness).Verification).Executable);

        var (exit, reply) = await UpdateAsync(harness, config => config["verification"]![0]!["arguments"] = new JsonArray("-c", "true"));
        Assert.Equal(2, exit);
        Assert.Contains("starts other programs", Problems(reply));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{ "expectedFingerprint": "abc" }""")]
    [InlineData("""{ "config": {} }""")]
    [InlineData("""{ "expectedFingerprint": "abc", "config": {}, "force": true }""")]
    public async Task An_update_names_what_it_edited_and_the_complete_configuration_and_nothing_else(string request)
    {
        using var harness = NewHarness();
        var before = File.ReadAllBytes(ConfigPath(harness));

        var (exit, reply) = await SendAsync(harness, JsonNode.Parse(request)!.AsObject());

        Assert.NotEqual(0, exit);
        Assert.False(reply["ok"]!.GetValue<bool>());
        Assert.Equal(before, File.ReadAllBytes(ConfigPath(harness)));
    }

    [Fact]
    public async Task A_configuration_changed_since_it_was_loaded_is_not_overwritten()
    {
        using var harness = NewHarness();
        var (_, loaded) = await LoadAsync(harness);
        var config = loaded["config"]!.DeepClone().AsObject();
        config["maxTurns"] = 7;
        File.WriteAllText(ConfigPath(harness), Config.Replace("\"maxTurns\": 3", "\"maxTurns\": 5"));
        var theirs = File.ReadAllBytes(ConfigPath(harness));

        var (exit, reply) = await SendAsync(harness, new JsonObject { ["expectedFingerprint"] = loaded["fingerprint"]!.GetValue<string>(), ["config"] = config });

        Assert.Equal(13, exit);
        Assert.True(reply["conflict"]!.GetValue<bool>());
        Assert.Contains("changed since it was loaded", Problems(reply));
        Assert.Equal(theirs, File.ReadAllBytes(ConfigPath(harness)));
        NothingWasLeftBehind(harness);
    }

    [Fact]
    public async Task A_save_that_cannot_replace_the_file_leaves_it_whole_and_nothing_beside_it()
    {
        // Windows refuses to replace a file another process holds without sharing its deletion; elsewhere nothing stops the replacement.
        if (!OperatingSystem.IsWindows())
            return;

        using var harness = NewHarness();
        var before = File.ReadAllBytes(ConfigPath(harness));

        using (new FileStream(ConfigPath(harness), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var (exit, reply) = await UpdateAsync(harness, config => config["maxTurns"] = 7);

            Assert.Equal(2, exit);
            Assert.Contains("was not changed", Problems(reply));
        }

        Assert.Equal(before, File.ReadAllBytes(ConfigPath(harness)));
        NothingWasLeftBehind(harness);
        Assert.Null(new ProjectConfigLedger(() => harness.Home).Find(harness.Workspace));
    }

    // ---- tasks under way -----------------------------------------------------------------------------------------------------------------

    private static void Redefault(JsonObject config)
    {
        config["roles"] = new JsonObject { ["primary"] = "claude-small" };
        config["executionStrategy"] = "primary_only";
        config["acceptance"] = "none";
        config["profiles"]!.AsArray().RemoveAt(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_task_waiting_for_a_decision_keeps_its_own_choices_and_is_decided_after_the_defaults_changed(bool committed)
    {
        using var harness = NewHarness();

        if (committed)
        {
            harness.Git("add", ProjectControlFiles.ConfigPath);
            harness.Git("commit", "-q", "-m", "config");
        }

        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        var before = await TaskAsync(harness, runId);

        var (exit, reply) = await UpdateAsync(harness, Redefault);
        Assert.Equal(0, exit);

        var unchanged = await TaskAsync(harness, runId);
        Assert.Equal(before, unchanged);
        Assert.Equal("claude-strong", unchanged.PrimaryBinding!.Profile.Id.Value);
        Assert.Equal("pi-small", unchanged.WorkerBinding!.Profile.Id.Value);
        Assert.Equal((ExecutionStrategy.Adaptive, AcceptanceRequirement.HumanRequired), (unchanged.ExecutionStrategy, unchanged.Acceptance));

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString()));
    }

    [Fact]
    public async Task A_task_is_continued_after_the_defaults_changed_and_sees_no_work_it_did_not_do()
    {
        using var harness = NewHarness();
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        var gate = harness.PrintedGateId();
        Assert.Equal(0, (await UpdateAsync(harness, Redefault)).Exit);
        Assert.Equal(0, (await UpdateAsync(harness, config => config["roles"] = new JsonObject { ["primary"] = "claude-small", ["worker"] = "claude-small" })).Exit);
        harness.ResetOutput();

        var exit = await harness.RunAsync("request-changes", runId.ToString(), "--gate", gate.ToString(), "--feedback", "again");

        Assert.Equal(17, exit);
        Assert.Equal(WorkflowState.AwaitingHuman, (await TaskAsync(harness, runId)).WorkflowState);
        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString()));
    }

    [Fact]
    public async Task A_configuration_saved_while_an_agent_works_is_not_that_agent_s_change()
    {
        using var harness = NewHarness();
        var saved = -1;
        harness.Factory.Runtime.Turn = async (turn, workspace, _) =>
        {
            Implement(workspace, turn);
            saved = (await UpdateAsync(harness, Redefault)).Exit;

            return AgentTurnOutcome.Done;
        };

        Assert.Equal(17, await harness.RunAsync("run", "task"));

        Assert.Equal(0, saved);
        Assert.DoesNotContain("protected path", harness.Out.ToString());
        Assert.Equal(0, await harness.RunAsync("accept", harness.PrintedRunId().ToString()));
    }

    [Fact]
    public async Task A_change_made_to_the_file_by_other_means_is_still_seen()
    {
        using var harness = NewHarness();
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        Assert.Equal(0, (await UpdateAsync(harness, Redefault)).Exit);
        File.AppendAllText(ConfigPath(harness), "\n");
        harness.ResetOutput();

        Assert.Equal(18, await harness.RunAsync("accept", runId.ToString()));
        Assert.Contains("changed", harness.Error.ToString());
    }

    [Fact]
    public async Task A_hand_edit_is_not_hidden_by_a_later_update()
    {
        using var harness = NewHarness();
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        File.AppendAllText(ConfigPath(harness), "\n");
        Assert.Equal(0, (await UpdateAsync(harness, config => config["roles"] = new JsonObject { ["primary"] = "claude-small" })).Exit);
        harness.ResetOutput();

        Assert.Equal(18, await harness.RunAsync("accept", runId.ToString()));
    }

    [Fact]
    public async Task A_task_continues_under_what_it_started_with_when_the_defaults_it_was_held_to_changed()
    {
        using var harness = NewHarness();
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        var gate = harness.PrintedGateId().ToString();
        var started = harness.Factory.Settings[^1];

        var (exit, _) = await UpdateAsync(harness, config =>
        {
            config["maxTurns"] = 4;
            config["writable"] = new JsonArray("docs/**");
        });

        Assert.Equal(0, exit);
        harness.ResetOutput();
        Assert.Equal(17, await harness.RunAsync("request-changes", runId.ToString(), "--gate", gate, "--feedback", "again"));
        var continued = harness.Factory.Settings[^1];
        Assert.Equal((started.MaxTurns, started.Scope.AllowedPaths.Single()), (continued.MaxTurns, continued.Scope.AllowedPaths.Single()));
        Assert.Equal((3, "src/"), (continued.MaxTurns, continued.Scope.AllowedPaths.Single()));
    }

    [Theory]
    [InlineData("config")]
    [InlineData("config", "--workspace")]
    [InlineData("update", "--workspace", ".")]
    [InlineData("update", "--workspace", ".", "--request-file", "relative.json")]
    public async Task The_operations_need_the_workspace_and_an_absolute_request_file(params string[] arguments)
    {
        using var harness = NewHarness();

        Assert.Equal(2, await harness.RunAsync(["project", .. arguments]));
    }
}
