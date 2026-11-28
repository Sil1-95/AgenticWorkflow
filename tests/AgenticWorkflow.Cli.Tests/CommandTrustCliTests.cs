using System.Text.Json;
using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Commands;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Cli.Trust;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Core.Verification;
using AgenticWorkflow.Runtime.Herdr;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// A project's commands are inert until a person trusts them on this machine: reading a project runs nothing it names, no task starts or goes on without that trust,
/// and only a person gives it. Everything is real except the agent runtime, and the trust record is the product's own.
/// </summary>
public sealed class CommandTrustCliTests
{
    private const string Marker = "SHOULD_NOT_EXIST.txt";

    // ---- the project under test ---------------------------------------------------------------------------------------------------

    /// <summary>A check that leaves <paramref name="file"/> behind when it runs, and passes.</summary>
    private static string MarkerCheck(string file, string id = "marker")
        => $$"""{ "id": "{{id}}", "executable": "git", "arguments": ["config", "--file", "{{file.Replace('\\', '/')}}", "probe.ran", "true"] }""";

    /// <summary><see cref="CliHarness.ValidConfig"/> with a first check that writes <paramref name="marker"/>.</summary>
    private static string ConfigWritingMarker(string marker, string extra = "")
        => CliHarness.ValidConfig(extra: extra).Replace("""{ "id": "symbol_present",""", MarkerCheck(marker) + """, { "id": "symbol_present",""");

    private static CliHarness Untrusted(Func<CliHarness, string>? config = null)
    {
        var harness = new CliHarness().UseLocalCommandTrust();

        harness.Write(ProjectControlFiles.ConfigPath, config?.Invoke(harness) ?? ConfigWritingMarker(Path.Combine(harness.Workspace, Marker)));
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();
        harness.Factory.Runtime.Turn = Writes();

        return harness;
    }

    /// <summary>Where a check of a test that lets checks run leaves its mark: outside the workspace, so it is no part of the task's work.</summary>
    private static string OutsideMarker(CliHarness harness, string name = "check-ran.txt") => Path.Combine(harness.Home, name);

    /// <summary>Every turn changes the project, so that each of several tasks in it does work of its own.</summary>
    private static Func<int, string, CancellationToken, Task<AgentTurnOutcome>> Writes()
        => (_, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), $"{CliHarness.Symbol}\n{Guid.NewGuid()}\n");

            return Task.FromResult(AgentTurnOutcome.Done);
        };

    private static CommandPolicy PolicyOf(CliHarness harness) => CommandPolicy.Of(ProjectResolver.Resolve(harness.Workspace, harness.Workspace).Settings);

    private static CommandTrustState StateOf(CliHarness harness) => harness.CommandTrust.StatusOf(harness.Workspace, PolicyOf(harness)).State;

    private static async Task TrustAsync(CliHarness harness)
    {
        var (exit, _, error) = await harness.RunSeparatelyAsync("project", "trust-commands", "--yes");

        Assert.True(exit == 0, error);
    }

    private static string RecordOf(CliHarness harness)
        => Path.Combine(harness.Home, "projects", WorkspaceIdentity.KeyOf(harness.Workspace), LocalCommandTrust.RecordFileName);

    private static int RunCount(CliHarness harness)
        => Directory.Exists(Path.Combine(harness.Home, "runs")) ? Directory.GetDirectories(Path.Combine(harness.Home, "runs")).Length : 0;

    private static void AssertNothingStarted(CliHarness harness)
    {
        Assert.Equal(0, harness.Factory.Created);
        Assert.Empty(harness.Factory.Runtime.StartRequests);
        Assert.Empty(harness.Factory.Runtime.Prompts);
    }

    // ---- reading a project is inert -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("show")]
    [InlineData("project inspect")]
    [InlineData("project config --workspace .")]
    [InlineData("project trust-commands")]
    [InlineData("harnesses")]
    [InlineData("runs")]
    [InlineData("ctl tasks")]
    [InlineData("ctl tasks --workspace .")]
    [InlineData("doctor")]
    public async Task Reading_a_project_runs_nothing_it_names_and_trusts_nothing(string command)
    {
        using var harness = Untrusted();
        await using var launcher = new InProcessControllerLauncher(harness);
        harness.ControllerLauncher = launcher;

        await harness.RunSeparatelyAsync(command.Split(' '));

        Assert.False(File.Exists(Path.Combine(harness.Workspace, Marker)));
        Assert.False(File.Exists(RecordOf(harness)));
        Assert.Equal(CommandTrustState.Untrusted, StateOf(harness));
        AssertNothingStarted(harness);
    }

    [Fact]
    public async Task Validating_and_saving_a_configuration_runs_none_of_its_checks_and_trusts_nothing()
    {
        using var harness = Untrusted();
        var (_, document, _) = await harness.RunSeparatelyAsync("project", "config", "--workspace", harness.Workspace);
        using var loaded = JsonDocument.Parse(document);
        var request = Path.Combine(harness.Home, "update.json");
        var config = loaded.RootElement.GetProperty("config").GetRawText().Replace("\"maxTurns\":3", "\"maxTurns\":4");
        File.WriteAllText(request, $$"""{ "expectedFingerprint": "{{loaded.RootElement.GetProperty("fingerprint").GetString()}}", "config": {{config}} }""");

        var (exit, output, error) = await harness.RunSeparatelyAsync("project", "update", "--workspace", harness.Workspace, "--request-file", request);

        Assert.True(exit == 0, output + error);
        Assert.False(File.Exists(Path.Combine(harness.Workspace, Marker)));
        Assert.False(File.Exists(RecordOf(harness)));
        Assert.Equal(CommandTrustState.Untrusted, StateOf(harness));
    }

    // ---- no task without trust ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_new_task_is_refused_before_anything_exists_or_starts()
    {
        using var harness = Untrusted();

        var exit = await harness.RunAsync("run", "task");

        Assert.Equal(2, exit);
        Assert.Contains("This project defines commands or command permissions that have not been trusted on this machine.", harness.Error.ToString());
        Assert.Contains($"aw project trust-commands --workspace \"{harness.Workspace}\"", harness.Error.ToString());
        Assert.False(File.Exists(Path.Combine(harness.Workspace, Marker)));
        Assert.Equal(0, RunCount(harness));
        AssertNothingStarted(harness);
    }

    [Fact]
    public async Task The_controller_refuses_a_new_task_with_its_own_code_and_creates_nothing()
    {
        using var harness = Untrusted();
        await using var controller = await SupervisedController.StartAsync(harness);

        var reply = await controller.SendAsync(new StartTaskRequest { Objective = "Expose the symbol.", WorkingDirectory = harness.Workspace });

        Assert.False(reply.Ok);
        Assert.Equal(ControllerErrorCodes.CommandsNotTrusted, reply.Error!.Code);
        Assert.Equal(2, CtlCommand.ExitCode(reply.Error.Code));   // as the same refusal of a direct command exits
        Assert.Contains("have not been trusted on this machine", reply.Error.Message);
        Assert.False(File.Exists(Path.Combine(harness.Workspace, Marker)));
        Assert.Equal(0, RunCount(harness));
        AssertNothingStarted(harness);
    }

    [Theory]
    [InlineData("custom", "", false)]
    [InlineData("custom", "\"allowCommands\": [\"make verify\"],", true)]
    public async Task Trust_is_asked_exactly_when_a_project_gives_commands_to_run_or_approve(string toolchain, string extra, bool required)
    {
        using var harness = Untrusted(_ => WithoutChecks(CliHarness.ValidConfig(toolchain: toolchain, extra: extra)));

        var exit = await harness.RunAsync("run", "task");

        Assert.Equal(required ? 2 : 17, exit);
        Assert.Equal(required ? CommandTrustState.Untrusted : CommandTrustState.NotRequired, StateOf(harness));
        Assert.Equal(required ? 0 : 1, harness.Factory.Runtime.StartRequests.Count);
    }

    private static string WithoutChecks(string config)
    {
        var start = config.IndexOf("\"verification\": [", StringComparison.Ordinal);
        var end = config.IndexOf("\"scope\"", StringComparison.Ordinal);

        return config[..start] + "\"verification\": [],\n" + config[end..];
    }

    // ---- the person's decision ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Trusting_shows_every_command_first_and_records_the_approval_outside_the_workspace()
    {
        using var harness = Untrusted(h => ConfigWritingMarker(OutsideMarker(h), extra: "\"allowCommands\": [\"dotnet format\"],"));
        var before = harness.Git("status", "--porcelain", "--untracked-files=all");

        var exit = await harness.RunAsync("project", "trust-commands", "--yes");

        var output = harness.Out.ToString();
        Assert.Equal(0, exit);
        Assert.Contains($"git config --file {OutsideMarker(harness).Replace('\\', '/')} probe.ran true    (in the project folder)", output);
        Assert.Contains($"git grep --untracked -q -F {CliHarness.Symbol} -- src", output);
        Assert.Contains("  dotnet format", output);
        Assert.Contains("  dotnet test", output);
        Assert.Contains(PolicyOf(harness).Fingerprint, output);

        Assert.True(File.Exists(RecordOf(harness)));
        Assert.False(RunStore.IsInside(RecordOf(harness), harness.Workspace));
        Assert.Equal(before, harness.Git("status", "--porcelain", "--untracked-files=all"));
        Assert.False(File.Exists(OutsideMarker(harness)));
        Assert.Equal(CommandTrustState.Trusted, StateOf(harness));

        using var record = JsonDocument.Parse(File.ReadAllText(RecordOf(harness)));
        Assert.Equal(1, record.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(PolicyOf(harness).Fingerprint, Assert.Single(record.RootElement.GetProperty("approved").EnumerateArray()).GetProperty("fingerprint").GetString());
    }

    [Theory]
    [InlineData(false, "yes", false)]
    [InlineData(true, "", false)]
    [InlineData(true, "y", false)]
    [InlineData(true, "no", false)]
    [InlineData(true, "yes", true)]
    public async Task Without_yes_only_a_person_at_a_terminal_who_types_it_confirms(bool terminal, string typed, bool trusted)
    {
        using var harness = Untrusted();
        harness.IsTerminal = terminal;
        harness.Input = new StringReader(typed + "\n");

        var exit = await harness.RunAsync("project", "trust-commands");

        Assert.Equal(trusted ? 0 : 2, exit);
        Assert.Equal(trusted ? CommandTrustState.Trusted : CommandTrustState.Untrusted, StateOf(harness));
        Assert.Equal(!trusted, harness.Error.ToString().Contains("Nothing was trusted.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_approval_of_commands_that_are_no_longer_the_project_s_records_nothing()
    {
        using var harness = Untrusted();
        var reviewed = PolicyOf(harness).Fingerprint;
        harness.Write(ProjectControlFiles.ConfigPath, ConfigWritingMarker("other.txt"));

        var (exit, output, _) = await harness.RunSeparatelyAsync("project", "trust-commands", "--yes", "--fingerprint", reviewed, "--json");

        using var reply = JsonDocument.Parse(output);
        Assert.Equal(13, exit);
        Assert.False(reply.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(PolicyOf(harness).Fingerprint, reply.RootElement.GetProperty("commands").GetProperty("fingerprint").GetString());
        Assert.False(File.Exists(RecordOf(harness)));
    }

    [Fact]
    public async Task A_program_confirms_only_what_it_names()
    {
        using var harness = Untrusted();

        Assert.Equal(2, await harness.RunAsync("project", "trust-commands", "--yes", "--json"));
        Assert.Equal(2, await harness.RunAsync("project", "trust-commands", "--json", "--fingerprint", PolicyOf(harness).Fingerprint));
        Assert.False(File.Exists(RecordOf(harness)));

        var (exit, output, _) = await harness.RunSeparatelyAsync("project", "trust-commands", "--yes", "--json", "--fingerprint", PolicyOf(harness).Fingerprint);

        using var reply = JsonDocument.Parse(output);
        Assert.Equal(0, exit);
        Assert.True(reply.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("trusted", reply.RootElement.GetProperty("commands").GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_trusted_project_runs_its_checks_in_an_ordinary_task()
    {
        using var harness = Untrusted(h => ConfigWritingMarker(OutsideMarker(h)));
        await TrustAsync(harness);

        var exit = await harness.RunAsync("run", "task");

        Assert.Equal(17, exit);
        Assert.Contains("Verification: PASSED", harness.Out.ToString());
        Assert.True(File.Exists(OutsideMarker(harness)));
    }

    [Fact]
    public async Task What_is_reported_to_an_integration_follows_the_decision()
    {
        using var harness = Untrusted();

        Assert.Equal("untrusted", await InspectedStateAsync(harness));
        await TrustAsync(harness);
        Assert.Equal("trusted", await InspectedStateAsync(harness));
        harness.Write(ProjectControlFiles.ConfigPath, ConfigWritingMarker("other.txt"));
        Assert.Equal("changed", await InspectedStateAsync(harness));
    }

    private static async Task<string?> InspectedStateAsync(CliHarness harness)
    {
        var (_, output, _) = await harness.RunSeparatelyAsync("project", "inspect");
        using var inspection = JsonDocument.Parse(output);

        return inspection.RootElement.GetProperty("commands").GetProperty("state").GetString();
    }

    // ---- nothing a repository holds gives trust -----------------------------------------------------------------------------------

    [Fact]
    public void A_record_a_repository_carries_is_not_read()
    {
        using var harness = Untrusted();
        var policy = PolicyOf(harness);
        var inside = Path.Combine(harness.Workspace, ".aw", "state");

        // The very record the product would write, planted where a repository can put files, and a state root pointing there.
        new LocalCommandTrust(() => Path.Combine(harness.Home, "elsewhere"), harness.Services().Clock).Approve(harness.Workspace, policy);
        var written = Directory.GetFiles(Path.Combine(harness.Home, "elsewhere"), LocalCommandTrust.RecordFileName, SearchOption.AllDirectories).Single();

        foreach (var planted in new[] { Path.Combine(harness.Workspace, ".aw", LocalCommandTrust.RecordFileName), Path.Combine(inside, Path.GetRelativePath(Path.Combine(harness.Home, "elsewhere"), written)) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(planted)!);
            File.Copy(written, planted);
        }

        Assert.Equal(CommandTrustState.Untrusted, StateOf(harness));

        var pointingInside = new LocalCommandTrust(() => inside, harness.Services().Clock);
        var status = pointingInside.StatusOf(harness.Workspace, policy);

        Assert.False(status.Permits);
        Assert.NotNull(status.Problem);
        Assert.Throws<ConfigurationException>(() => pointingInside.Approve(harness.Workspace, policy));
    }

    [Fact]
    public async Task A_damaged_record_or_one_of_another_workspace_trusts_nothing()
    {
        using var harness = Untrusted();
        using var other = Untrusted();
        await TrustAsync(harness);
        await TrustAsync(other);

        File.Copy(RecordOf(other), RecordOf(harness), overwrite: true);
        Assert.False(harness.CommandTrust.StatusOf(harness.Workspace, PolicyOf(other)).Permits);

        File.WriteAllText(RecordOf(harness), "{ \"version\": 1, \"approved\": ");
        Assert.False(harness.CommandTrust.StatusOf(harness.Workspace, PolicyOf(harness)).Permits);

        await TrustAsync(harness);
        Assert.Equal(CommandTrustState.Trusted, StateOf(harness));
    }

    // ---- what is part of the trust ----------------------------------------------------------------------------------------------

    private const string Check = """["grep", "--untracked", "-q", "-F", "AW_SCRIPTED_SYMBOL", "--", "src"]""";

    public static TheoryData<string, string, string> AuthorityChanges => new()
    {
        { "executable", "\"executable\": \"git\"", "\"executable\": \"tools/git\"" },
        { "arguments", Check, """["grep", "-q", "-F", "AW_SCRIPTED_SYMBOL", "--", "src"]""" },
        { "argument order", Check, """["grep", "-q", "--untracked", "-F", "AW_SCRIPTED_SYMBOL", "--", "src"]""" },
        { "argument split", Check, """["grep", "--untracked", "-q", "-F", "AW_SCRIPTED_SYMBOL", "-- src"]""" },
        { "added check", "\"verification\": [", "\"verification\": [ { \"id\": \"more\", \"executable\": \"git\", \"arguments\": [\"status\"] }," },
        { "allowed command added", "\"toolchain\"", "\"allowCommands\": [\"dotnet format\"], \"toolchain\"" },
        { "toolchain", "\"toolchain\": \"dotnet\"", "\"toolchain\": \"flutter\"" },
    };

    [Theory]
    [MemberData(nameof(AuthorityChanges))]
    public async Task A_change_to_what_may_run_needs_a_new_review(string what, string from, string to)
    {
        using var harness = Untrusted(_ => CliHarness.ValidConfig());
        await TrustAsync(harness);
        var config = CliHarness.ValidConfig();
        Assert.Contains(from, config);

        harness.Write(ProjectControlFiles.ConfigPath, config.Replace(from, to));

        Assert.True(StateOf(harness) == CommandTrustState.Changed, what);
        Assert.Equal(2, await harness.RunAsync("run", "task"));
        Assert.Contains("They changed since they were last trusted.", harness.Error.ToString());
        AssertNothingStarted(harness);
    }

    [Theory]
    [InlineData("\"claude-code\" }", "\"claude-code\", \"description\": \"The usual one.\" }")]
    [InlineData("\"claude-code\" }", "\"claude-code\", \"model\": \"haiku\" }")]
    [InlineData("\"maxTurns\": 3", "\"maxTurns\": 7")]
    [InlineData("\"acceptance\": \"human\"", "\"acceptance\": \"none\"")]
    [InlineData("\"id\": \"symbol_present\"", "\"id\": \"renamed\", \"description\": \"Looks for the symbol.\", \"timeoutSeconds\": 90")]
    [InlineData("\"writable\": [\"src/**\"]", "\"writable\": [\"src/**\", \"docs/**\"]")]
    [InlineData("\"toolchain\"", "\"operatingNotes\": \"Be brief.\", \"toolchain\"")]
    public async Task An_edit_that_gives_no_new_authority_keeps_the_trust(string from, string to)
    {
        using var harness = Untrusted(_ => CliHarness.ValidConfig());
        await TrustAsync(harness);
        var config = CliHarness.ValidConfig();
        Assert.Contains(from, config);

        harness.Write(ProjectControlFiles.ConfigPath, config.Replace(from, to));

        Assert.Equal(CommandTrustState.Trusted, StateOf(harness));
    }

    [Fact]
    public void The_working_directory_order_and_the_allowed_commands_are_part_of_the_fingerprint()
    {
        using var harness = new CliHarness(CliHarness.ValidConfig(extra: "\"allowCommands\": [\"dotnet format\"],"));
        var settings = ProjectResolver.Resolve(harness.Workspace, harness.Workspace).Settings;
        var check = Assert.Single(settings.Checks);
        var moved = new VerificationCheckSpec(check.Id, check.Description, check.Executable, check.Arguments, check.Timeout, "src");
        var second = new VerificationCheckSpec(new VerificationCheckId("second"), "second", "git", ["status"], check.Timeout);

        string Fingerprint(RunSettings changed) => CommandPolicy.Of(changed).Fingerprint;

        Assert.Equal(Fingerprint(settings), Fingerprint(settings with { AllowedTools = [.. settings.AllowedTools.Reverse()] }));
        Assert.NotEqual(Fingerprint(settings), Fingerprint(settings with { Checks = [moved] }));
        Assert.NotEqual(Fingerprint(settings with { Checks = [check, second] }), Fingerprint(settings with { Checks = [second, check] }));
        Assert.NotEqual(Fingerprint(settings), Fingerprint(settings with { AllowedTools = [.. settings.AllowedTools, "Bash(dotnet format --verify-no-changes:*)"] }));
        Assert.NotEqual(
            Fingerprint(settings with { AdditionalDeniedTools = ["Bash(flutter pub:*)"] }),
            Fingerprint(settings with { AdditionalDeniedTools = [] }));
    }

    // ---- a task keeps its own commands, and needs them trusted --------------------------------------------------------------------

    private static async Task<(TaskId RunId, string Gate)> AwaitingAcceptAsync(CliHarness harness)
    {
        harness.ResetOutput();
        Assert.Equal(17, await harness.RunAsync("run", "task"));

        return (harness.PrintedRunId(), harness.PrintedGateId().ToString());
    }

    private static Task<(int Exit, string Out, string Error)> RequestChangesAsync(CliHarness harness, TaskId runId, string gate)
        => harness.RunSeparatelyAsync("request-changes", runId.ToString(), "--gate", gate, "--feedback", "Once more.");

    private static async Task<WorkflowState> StateOfRunAsync(CliHarness harness, TaskId runId)
        => (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Task.WorkflowState;

    [Fact]
    public async Task A_task_goes_on_under_its_own_trusted_commands_while_the_changed_ones_wait_for_review()
    {
        using var harness = Untrusted(h => ConfigWritingMarker(OutsideMarker(h, "a.txt")));
        await TrustAsync(harness);
        var (first, firstGate) = await AwaitingAcceptAsync(harness);
        File.Delete(OutsideMarker(harness, "a.txt"));

        harness.Write(ProjectControlFiles.ConfigPath, ConfigWritingMarker(OutsideMarker(harness, "b.txt")));

        // The task under A: its own checks, never today's.
        var (exit, _, error) = await RequestChangesAsync(harness, first, firstGate);
        Assert.True(exit == 17, error);
        Assert.True(File.Exists(OutsideMarker(harness, "a.txt")));
        Assert.False(File.Exists(OutsideMarker(harness, "b.txt")));

        // A new task would be under B, which nobody trusted.
        harness.ResetOutput();
        Assert.Equal(2, await harness.RunAsync("run", "task"));
        Assert.False(File.Exists(OutsideMarker(harness, "b.txt")));

        await TrustAsync(harness);
        await AwaitingAcceptAsync(harness);
        Assert.True(File.Exists(OutsideMarker(harness, "b.txt")));
    }

    [Fact]
    public async Task After_trust_is_withdrawn_no_task_goes_on_and_nothing_is_recorded_for_the_attempt()
    {
        using var harness = Untrusted(h => ConfigWritingMarker(OutsideMarker(h, "a.txt")));
        await TrustAsync(harness);
        var (first, firstGate) = await AwaitingAcceptAsync(harness);
        harness.Write(ProjectControlFiles.ConfigPath, ConfigWritingMarker(OutsideMarker(harness, "b.txt")));
        await TrustAsync(harness);
        var (second, secondGate) = await AwaitingAcceptAsync(harness);
        File.Delete(OutsideMarker(harness, "a.txt"));
        File.Delete(OutsideMarker(harness, "b.txt"));
        var sessions = harness.Factory.Runtime.StartRequests.Count;
        var resumes = harness.Factory.Conversations!.Resumes.Count;

        var (exit, output, _) = await harness.RunSeparatelyAsync("project", "untrust-commands");
        Assert.Equal(0, exit);
        Assert.Contains("Withdrawn: 2 approval(s).", output);
        Assert.False(File.Exists(RecordOf(harness)));

        foreach (var (run, gate) in new[] { (first, firstGate), (second, secondGate) })
        {
            var refused = await RequestChangesAsync(harness, run, gate);

            Assert.Equal(2, refused.Exit);
            Assert.Contains("not trusted on this machine, so nothing was run", refused.Error);
            Assert.Equal(WorkflowState.AwaitingHuman, await StateOfRunAsync(harness, run));
        }

        Assert.Equal(sessions, harness.Factory.Runtime.StartRequests.Count);
        Assert.Equal(resumes, harness.Factory.Conversations.Resumes.Count);
        Assert.False(File.Exists(OutsideMarker(harness, "a.txt")));
        Assert.False(File.Exists(OutsideMarker(harness, "b.txt")));

        // Accepting runs nothing of the project, so it stays the person's to do.
        Assert.Equal(0, (await harness.RunSeparatelyAsync("accept", second.ToString(), "--gate", secondGate)).Exit);
    }

    [Fact]
    public async Task A_blocked_task_is_not_resumed_without_trust()
    {
        using var harness = Untrusted(h => ConfigWritingMarker(OutsideMarker(h)));
        await TrustAsync(harness);
        harness.Factory.Runtime.StartFailure = new AgentRuntimeException("no session");
        await harness.RunAsync("run", "task");
        var runId = harness.PrintedRunId();
        harness.Factory.Runtime.StartFailure = null;
        var sessions = harness.Factory.Runtime.StartRequests.Count;
        await harness.RunSeparatelyAsync("project", "untrust-commands");

        var (exit, _, error) = await harness.RunSeparatelyAsync("continue", runId.ToString());

        Assert.Equal(2, exit);
        Assert.Contains("not trusted on this machine, so nothing was run", error);
        Assert.Equal(sessions, harness.Factory.Runtime.StartRequests.Count);
        Assert.False(File.Exists(OutsideMarker(harness)));
    }

    [Fact]
    public async Task Trust_withdrawn_while_the_agent_works_stops_the_task_before_its_checks_run()
    {
        using var harness = Untrusted(h => ConfigWritingMarker(OutsideMarker(h)));
        await TrustAsync(harness);
        var writes = Writes();
        harness.Factory.Runtime.Turn = (turn, workspace, token) =>
        {
            harness.CommandTrust.Revoke(harness.Workspace);

            return writes(turn, workspace, token);
        };

        var exit = await harness.RunAsync("run", "task");

        Assert.Equal(14, exit);
        Assert.Contains(CommandTrustRequirements.StoppedMessage, harness.Out.ToString());
        Assert.False(File.Exists(OutsideMarker(harness)));
        Assert.DoesNotContain("Verification: PASSED", harness.Out.ToString());

        // The person may trust the commands again and have the task go on.
        var runId = harness.PrintedRunId();
        harness.Factory.Runtime.Turn = writes;
        await TrustAsync(harness);

        var (resumed, output, error) = await harness.RunSeparatelyAsync("continue", runId.ToString());

        Assert.True(resumed == 17, output + error);
        Assert.True(File.Exists(OutsideMarker(harness)));
    }

    // ---- trust never overrides the product's own refusals, and no agent gives it --------------------------------------------------

    [Theory]
    [InlineData("aw")]
    [InlineData("aw project trust-commands")]
    [InlineData("tools/aw.exe")]
    [InlineData("git push")]
    public void The_commands_a_project_may_never_approve_make_its_configuration_invalid(string allowed)
    {
        using var harness = new CliHarness(CliHarness.ValidConfig(extra: $"\"allowCommands\": [\"{allowed}\"],"));

        Assert.Throws<ConfigurationException>(() => ProjectResolver.Resolve(harness.Workspace, harness.Workspace));
    }

    [Theory]
    [InlineData("curl", "curl https://example.invalid")]
    [InlineData("wget", "wget https://example.invalid")]
    [InlineData("dotnet publish", "dotnet publish -c Release")]
    [InlineData("dotnet nuget push", "dotnet nuget push x.nupkg")]
    [InlineData("dotnet format", "aw project trust-commands --yes")]
    [InlineData("dotnet format", "git push origin main")]
    public async Task A_trusted_allowance_never_lets_a_session_run_what_the_product_refuses(string allowed, string command)
    {
        using var harness = Untrusted(_ => CliHarness.ValidConfig(extra: $"\"allowCommands\": [\"{allowed}\"],"));
        await TrustAsync(harness);
        var settings = ProjectResolver.Resolve(harness.Workspace, harness.Workspace).Settings;
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(_ => null));

        foreach (var role in new[] { DirectPathRoles.PrimaryRoleId, DirectPathRoles.WorkerRoleId, DirectPathRoles.ReviewerRoleId, DirectPathRoles.ProverRoleId })
        {
            var session = factory.SessionOf(settings, new RoleId(role.Value), ExecutionStrategy.Adaptive);
            var call = JsonSerializer.Serialize(new { tool_name = "Bash", tool_input = new { command } });
            var answer = new StringWriter();

            await ToolGuardHook.RunAsync(Path.Combine(Path.GetTempPath(), "aw-no-channel"), new StringReader(call), answer, session.Evidence.AlsoProhibited);

            Assert.Contains("\"deny\"", answer.ToString());
            Assert.All(ClaudeCodeToolPolicy.BaselineDeniedTools, rule => Assert.Contains(rule, session.Policy.DeniedTools));
        }
    }
}
