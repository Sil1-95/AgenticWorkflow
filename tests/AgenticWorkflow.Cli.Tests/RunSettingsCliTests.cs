using System.Text.Json.Nodes;
using AgenticWorkflow.Application;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// Through the real CLI composition: a project's configuration holds the defaults a task is created from, and a task that exists works from the execution settings
/// recorded with it, whatever the configuration says later.
/// </summary>
public sealed class RunSettingsCliTests
{
    private sealed record Defaults(
        int MaxTurns = 3,
        string Toolchain = "dotnet",
        string Searched = CliHarness.Symbol,
        string Writable = "src/**",
        string Protected = "src/locked.txt",
        string Allowed = "dotnet format",
        string Notes = "Keep it small.",
        string Primary = "claude-strong",
        string Model = "opus",
        string Strategy = "adaptive")
    {
        public string Json => $$"""
            {
              "version": 2,
              "acceptance": "human",
              "profiles": {
                "claude-strong": { "harness": "claude-code", "model": "{{Model}}" },
                "claude-small": { "harness": "claude-code", "model": "sonnet" }
              },
              "roles": { "primary": "{{Primary}}" },
              "executionStrategy": "{{Strategy}}",
              "toolchain": "{{Toolchain}}",
              "maxTurns": {{MaxTurns}},
              "verification": [ { "id": "symbol_present", "executable": "git", "arguments": ["grep", "--untracked", "-q", "-F", "{{Searched}}", "--", "src"] } ],
              "scope": { "writable": ["{{Writable}}"], "protected": ["{{Protected}}"] },
              "allowCommands": ["{{Allowed}}"],
              "operatingNotes": "{{Notes}}"
            }
            """;
    }

    private static readonly Dictionary<string, Func<Defaults, Defaults>> Changes = new()
    {
        ["maximum turns"] = d => d with { MaxTurns = 9 },
        ["checks"] = d => d with { Searched = "NEVER_WRITTEN" },
        ["writable scope"] = d => d with { Writable = "docs/**" },
        ["protected scope"] = d => d with { Protected = "docs/**" },
        ["allowed commands"] = d => d with { Allowed = "dotnet new" },
        ["operating notes"] = d => d with { Notes = "Be thorough." },
        ["toolchain"] = d => d with { Toolchain = "flutter" },
    };

    private static CliHarness NewHarness()
    {
        var harness = new CliHarness(new Defaults().Json);
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();
        harness.Factory.Runtime.Turn = (turn, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), $"{CliHarness.Symbol} {turn}\n");

            return Task.FromResult(AgentTurnOutcome.Done);
        };

        return harness;
    }

    private static void Configure(CliHarness harness, Defaults defaults)
        => File.WriteAllText(ProjectConfigLocation.Of(harness.Workspace), defaults.Json);

    private static string RunFile(CliHarness harness, TaskId runId, string name) => Path.Combine(new RunStore(harness.Home).RunDirectory(runId), name);

    private static string SettingsPath(CliHarness harness, TaskId runId) => RunFile(harness, runId, RunStore.SettingsFileName);

    /// <summary>Settings as bytes, so that two of them can be compared whole.</summary>
    private static byte[] Bytes(TaskId runId, RunSettings settings) => RunSettingsFile.Serialize(runId, settings);

    private static async Task<TaskSnapshot> LoadAsync(CliHarness harness, TaskId runId)
        => await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId);

    private static async Task<(TaskId RunId, GateId Gate)> AwaitingAsync(CliHarness harness)
    {
        harness.ResetOutput();
        Assert.Equal(17, await harness.RunAsync("run", "task"));

        return (harness.PrintedRunId(), harness.PrintedGateId());
    }

    private static async Task<GateId> RequestChangesAsync(CliHarness harness, TaskId runId, GateId gate)
    {
        harness.ResetOutput();
        var exit = await harness.RunAsync("request-changes", runId.ToString(), "--gate", gate.ToString(), "--feedback", "again");
        Assert.True(exit == 17, $"{exit}: {harness.Out}{harness.Error}");

        return harness.PrintedGateId();
    }

    // ---- recorded when the task is created ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_settings_are_recorded_before_any_agent_works_and_are_what_it_is_launched_with()
    {
        using var harness = NewHarness();
        var recordedWhenTheAgentStarted = 0;
        var work = harness.Factory.Runtime.Turn;
        harness.Factory.Runtime.Turn = (turn, workspace, cancellationToken) =>
        {
            recordedWhenTheAgentStarted = Directory.GetFiles(Path.Combine(harness.Home, "runs"), RunStore.SettingsFileName, SearchOption.AllDirectories).Length;

            return work(turn, workspace, cancellationToken);
        };

        var (runId, _) = await AwaitingAsync(harness);

        Assert.Equal(1, recordedWhenTheAgentStarted);
        var store = new RunStore(harness.Home);
        var metadata = store.ReadMetadata(runId).Metadata!;
        var content = File.ReadAllBytes(SettingsPath(harness, runId));
        Assert.Equal(RunMetadata.CurrentVersion, metadata.MetadataVersion);
        Assert.Equal(RunSettingsFile.Digest(content), metadata.SettingsSha256);
        Assert.Equal(content, Bytes(runId, store.ReadSettings(runId, metadata)));
        Assert.Equal(content, Bytes(runId, Assert.Single(harness.Factory.Settings)));

        var settings = harness.Factory.Settings[0];
        Assert.Equal(("dotnet", 3), (settings.Toolchain, settings.MaxTurns));
        Assert.Equal("symbol_present", Assert.Single(settings.Checks).Id.Value);
        Assert.Equal(["src/"], settings.Scope.AllowedPaths);
        Assert.Equal(["src/locked.txt", .. ProjectControlFiles.ProtectedPaths], settings.Scope.ProtectedPaths);
        Assert.Contains("Bash(dotnet format:*)", settings.AllowedTools);
        Assert.EndsWith("Keep it small.", settings.OperatingNotes);
        Assert.Equal(ProjectConfigLocation.Of(harness.Workspace), settings.ConfigPath);
    }

    [Fact]
    public async Task Settings_once_recorded_cannot_be_recorded_again()
    {
        using var harness = NewHarness();
        var (runId, _) = await AwaitingAsync(harness);
        var store = new RunStore(harness.Home);
        var before = File.ReadAllBytes(SettingsPath(harness, runId));
        var other = harness.Factory.Settings[0] with { MaxTurns = 9 };

        Assert.Throws<IOException>(() => store.Create(runId, store.ReadMetadata(runId).Metadata!, other));

        Assert.Equal(before, File.ReadAllBytes(SettingsPath(harness, runId)));
    }

    // ---- a started task keeps them --------------------------------------------------------------------------------------------------------

    public static TheoryData<string> ChangedDefaults => [.. Changes.Keys];

    [Theory]
    [MemberData(nameof(ChangedDefaults))]
    public async Task A_started_task_keeps_what_it_recorded_when_a_default_changes_and_the_next_task_gets_the_new_one(string changed)
    {
        using var harness = NewHarness();
        var (runId, gate) = await AwaitingAsync(harness);
        var started = Bytes(runId, harness.Factory.Settings[0]);
        Configure(harness, Changes[changed](new Defaults()));

        await RequestChangesAsync(harness, runId, gate);

        Assert.Equal(started, Bytes(runId, harness.Factory.Settings[^1]));
        Assert.Equal(started, File.ReadAllBytes(SettingsPath(harness, runId)));
        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString()));

        harness.ResetOutput();
        await harness.RunAsync("run", "next task");

        Assert.NotEqual(started, Bytes(runId, harness.Factory.Settings[^1]));
    }

    [Fact]
    public async Task Several_changes_over_a_task_s_life_leave_its_settings_as_they_were()
    {
        using var harness = NewHarness();
        var (runId, gate) = await AwaitingAsync(harness);
        var started = Bytes(runId, harness.Factory.Settings[0]);

        var defaults = new Defaults();

        foreach (var change in Changes.Values)
        {
            defaults = change(defaults);
            Configure(harness, defaults);
            gate = await RequestChangesAsync(harness, runId, gate);
        }

        Assert.All(harness.Factory.Settings, settings => Assert.Equal(started, Bytes(runId, settings)));
        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString()));
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("not JSON")]
    [InlineData("without its profiles")]
    public async Task A_started_task_needs_no_project_configuration_at_all(string fate)
    {
        using var harness = NewHarness();
        var (runId, gate) = await AwaitingAsync(harness);
        var started = Bytes(runId, harness.Factory.Settings[0]);
        var path = ProjectConfigLocation.Of(harness.Workspace);

        if (fate == "deleted")
            File.Delete(path);
        else
            File.WriteAllText(path, fate == "not JSON" ? "{ not json" : CliHarness.ValidConfig());

        await RequestChangesAsync(harness, runId, gate);

        Assert.Equal(started, Bytes(runId, harness.Factory.Settings[^1]));
        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString()));
    }

    /// <summary>A task brought to where <paramref name="command"/> continues it, and that command line.</summary>
    private static async Task<(TaskId RunId, string[] Continuation)> ContinuableAsync(CliHarness harness, string command)
    {
        TaskId runId;
        string[] continuation;

        if (command == "answer")
        {
            harness.Factory.Signals!.ByTurn[1] = new AgentClarificationSignal("Which symbol?", "Two are plausible.");
            Assert.Equal(19, await harness.RunAsync("run", "task"));
            runId = harness.PrintedRunId();
            continuation = ["answer", runId.ToString(), "--question", harness.PrintedQuestionId().ToString(), "--text", "The scripted one."];
        }
        else if (command == "approve")
        {
            var implement = harness.Factory.Runtime.Turn;
            harness.Factory.Runtime.Turn = (turn, workspace, cancellationToken) => turn == 1 ? Task.FromResult(AgentTurnOutcome.Done) : implement(turn, workspace, cancellationToken);
            harness.Factory.Signals!.WhatByTurn[1] = new AgentWhatSignal("Add the symbol.", "It is present.", "src/ only.", "No new files.", "No refactoring.", "A search finds it.", "The task names no file.");
            Assert.Equal(20, await harness.RunAsync("run", "task", "--require", "what"));
            runId = harness.PrintedRunId();
            continuation = ["approve", runId.ToString(), "--gate", harness.PrintedWhatId().ToString()];
        }
        else if (command == "request-changes")
        {
            var (awaiting, gate) = await AwaitingAsync(harness);
            runId = awaiting;
            continuation = ["request-changes", runId.ToString(), "--gate", gate.ToString(), "--feedback", "again"];
        }
        else
        {
            var (awaiting, gate) = await AwaitingAsync(harness);
            runId = awaiting;
            harness.Factory.Conversations!.ResumeFailure = new AgentRuntimeException("the core is unreachable");
            Assert.Equal(14, await harness.RunAsync("request-changes", runId.ToString(), "--gate", gate.ToString(), "--feedback", "again"));
            harness.Factory.Conversations.ResumeFailure = null;
            continuation = ["continue", runId.ToString()];
        }

        return (runId, continuation);
    }

    [Theory]
    [InlineData("answer")]
    [InlineData("approve")]
    [InlineData("request-changes")]
    [InlineData("continue")]
    public async Task Every_way_of_continuing_a_task_uses_its_recorded_settings(string command)
    {
        using var harness = NewHarness();
        var (runId, continuation) = await ContinuableAsync(harness, command);
        var started = Bytes(runId, harness.Factory.Settings[0]);
        var (updated, _) = await ProjectConfigCliTests.UpdateAsync(harness, config =>
        {
            config["maxTurns"] = 9;
            config["writable"] = new JsonArray("docs/**");
            config["allowCommands"] = new JsonArray("dotnet new");
            config["operatingNotes"] = "Be thorough.";
        });
        Assert.Equal(0, updated);
        harness.ResetOutput();

        var exit = await harness.RunAsync(continuation);

        Assert.True(exit == 17, $"{exit}: {harness.Out}{harness.Error}");
        Assert.True(harness.Factory.Settings.Count > 1);
        Assert.All(harness.Factory.Settings, settings => Assert.Equal(started, Bytes(runId, settings)));
    }

    [Fact]
    public async Task Role_defaults_profile_definitions_and_the_default_strategy_change_no_started_task()
    {
        using var harness = NewHarness();
        var (runId, gate) = await AwaitingAsync(harness);
        var started = (await LoadAsync(harness, runId)).Task;
        Configure(harness, new Defaults(Primary: "claude-small", Model: "haiku", Strategy: "primary_only"));

        await RequestChangesAsync(harness, runId, gate);

        var continued = (await LoadAsync(harness, runId)).Task;
        Assert.Equal(started.PrimaryBinding, continued.PrimaryBinding);
        Assert.Equal(ExecutionStrategy.Adaptive, continued.ExecutionStrategy);
        var launched = harness.Factory.Launches[^1].Find(Application.Direct.DirectPathRoles.PrimaryRoleId)!;
        Assert.Equal((new ProfileId("claude-strong"), "opus"), (launched.Profile, launched.Execution.Model));
        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString()));

        var (next, _) = await AwaitingAsync(harness);
        var task = (await LoadAsync(harness, next)).Task;
        Assert.Equal("claude-small", task.PrimaryBinding!.Profile.Id.Value);
        Assert.Equal(ExecutionStrategy.PrimaryOnly, task.ExecutionStrategy);
    }

    // ---- a run without a record -----------------------------------------------------------------------------------------------------------

    /// <summary>Leaves the run without recorded settings: as a record that never held any, as an earlier version wrote it, or with no record at all.</summary>
    private static void RemoveRecord(CliHarness harness, TaskId runId, string shape)
    {
        var metadataPath = RunFile(harness, runId, RunStore.MetadataFileName);
        File.Delete(SettingsPath(harness, runId));

        if (shape == "no metadata")
        {
            File.Delete(metadataPath);

            return;
        }

        var metadata = JsonNode.Parse(File.ReadAllText(metadataPath))!.AsObject();
        Assert.True(metadata.Remove("settingsSha256"));

        if (shape == "metadata of an earlier version")
            metadata["metadataVersion"] = 1;

        File.WriteAllText(metadataPath, metadata.ToJsonString());
    }

    /// <summary>The run's files that a refusal must leave as they are, as text of their names and sizes beside the metadata's own text.</summary>
    private static string RunRecord(CliHarness harness, TaskId runId)
    {
        var metadataPath = RunFile(harness, runId, RunStore.MetadataFileName);
        var names = Directory.GetFiles(new RunStore(harness.Home).RunDirectory(runId)).Select(Path.GetFileName).Where(n => !n!.StartsWith("workflow.db-", StringComparison.Ordinal)).Order(StringComparer.Ordinal);

        return string.Join(",", names) + "\n" + (File.Exists(metadataPath) ? File.ReadAllText(metadataPath) : string.Empty);
    }

    public static TheoryData<string, string> ContinuationsWithoutARecord
    {
        get
        {
            var data = new TheoryData<string, string>();

            foreach (var command in new[] { "answer", "approve", "request-changes", "continue" })
            {
                foreach (var shape in new[] { "no recorded settings", "metadata of an earlier version", "no metadata" })
                    data.Add(command, shape);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ContinuationsWithoutARecord))]
    public async Task A_run_without_recorded_settings_is_not_continued_though_the_configuration_it_started_from_is_still_there(string command, string shape)
    {
        using var harness = NewHarness();
        var (runId, continuation) = await ContinuableAsync(harness, command);
        RemoveRecord(harness, runId, shape);
        var record = RunRecord(harness, runId);
        var sequence = (await LoadAsync(harness, runId)).Task.LastSequence;
        var hosts = harness.Factory.Created;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            harness.ResetOutput();

            Assert.Equal(4, await harness.RunAsync(continuation));

            Assert.Contains($"The run '{runId}' cannot be continued", harness.Error.ToString());
            Assert.Contains("configuration is not used in their place", harness.Error.ToString());
        }

        Assert.Equal(record, RunRecord(harness, runId));
        Assert.Equal(sequence, (await LoadAsync(harness, runId)).Task.LastSequence);
        Assert.Equal(hosts, harness.Factory.Created);
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Equal(16, await harness.RunAsync("abort", runId.ToString()));
        Assert.Equal(WorkflowState.Cancelled, (await LoadAsync(harness, runId)).Task.WorkflowState);
    }

    [Fact]
    public async Task A_run_whose_metadata_this_version_does_not_read_cannot_be_accepted_either()
    {
        using var harness = NewHarness();
        var (runId, _) = await AwaitingAsync(harness);
        RemoveRecord(harness, runId, "metadata of an earlier version");
        var sequence = (await LoadAsync(harness, runId)).Task.LastSequence;
        harness.ResetOutput();

        Assert.NotEqual(0, await harness.RunAsync("accept", runId.ToString()));

        Assert.Contains("unsupported version", harness.Error.ToString());
        var task = (await LoadAsync(harness, runId)).Task;
        Assert.Equal((sequence, WorkflowState.AwaitingHuman), (task.LastSequence, task.WorkflowState));
    }

    // ---- a record that cannot be trusted ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("deleted")]
    [InlineData("not JSON")]
    [InlineData("edited")]
    [InlineData("digest removed")]
    [InlineData("out of range, with a matching digest")]
    [InlineData("an unknown member, with a matching digest")]
    [InlineData("a missing member, with a matching digest")]
    [InlineData("another run's, with a matching digest")]
    public async Task A_record_that_cannot_be_trusted_stops_the_task_and_nothing_takes_its_place(string damage)
    {
        using var harness = NewHarness();
        var (runId, gate) = await AwaitingAsync(harness);
        var path = SettingsPath(harness, runId);
        var metadataPath = RunFile(harness, runId, "metadata.json");
        var settings = JsonNode.Parse(File.ReadAllText(path))!.AsObject();

        void Rewrite(bool matching)
        {
            File.WriteAllText(path, settings.ToJsonString());

            if (!matching)
                return;

            var metadata = JsonNode.Parse(File.ReadAllText(metadataPath))!.AsObject();
            metadata["settingsSha256"] = RunSettingsFile.Digest(File.ReadAllBytes(path));
            File.WriteAllText(metadataPath, metadata.ToJsonString());
        }

        switch (damage)
        {
            case "deleted":
                File.Delete(path);
                break;
            case "not JSON":
                File.WriteAllText(path, "{");
                break;
            case "edited":
                settings["maxTurns"] = 9;
                Rewrite(matching: false);
                break;
            case "digest removed":
                var metadata = JsonNode.Parse(File.ReadAllText(metadataPath))!.AsObject();
                Assert.True(metadata.Remove("settingsSha256"));
                File.WriteAllText(metadataPath, metadata.ToJsonString());
                break;
            case "out of range, with a matching digest":
                settings["maxTurns"] = 99;
                Rewrite(matching: true);
                break;
            case "an unknown member, with a matching digest":
                settings["allowEverything"] = true;
                Rewrite(matching: true);
                break;
            case "a missing member, with a matching digest":
                Assert.True(settings.Remove("protected"));
                Rewrite(matching: true);
                break;
            default:
                settings["runId"] = Guid.NewGuid().ToString();
                Rewrite(matching: true);
                break;
        }

        var sequence = (await LoadAsync(harness, runId)).Task.LastSequence;
        var hosts = harness.Factory.Created;
        harness.ResetOutput();

        var exit = await harness.RunAsync("request-changes", runId.ToString(), "--gate", gate.ToString(), "--feedback", "again");

        Assert.Equal(4, exit);
        Assert.Contains("configuration is not used in their place", harness.Error.ToString());
        Assert.Equal(sequence, (await LoadAsync(harness, runId)).Task.LastSequence);
        Assert.Equal(hosts, harness.Factory.Created);
    }
}
