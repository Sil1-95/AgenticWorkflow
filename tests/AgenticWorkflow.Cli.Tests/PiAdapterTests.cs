using System.Text.Json;
using AgenticWorkflow.Cli.Diagnostics;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;
using AgenticWorkflow.Runtime.Herdr.Pi;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// How the Pi adapter decides whether the installed Pi can honour a profile (from Pi's own help and model list, failing closed), and how Pi is found and launched without a shell. Pi
/// itself would only warn about a model or level it cannot use and carry on with another, so every refusal here is the only thing standing between a profile and a silent substitution.
/// </summary>
public sealed class PiAdapterTests : IDisposable
{
    private const string Help = """
        Options:
          --model <pattern>              Model pattern or ID (supports "provider/id" and optional ":<thinking>")
          --thinking <level>             Set thinking level: off, minimal, low, medium, high, xhigh, max
          --session <path|id>            Use a specific session file or partial UUID
          --session-id <id>              Use a specific session id
          --extension, -e <path>         Load an extension file
          --tools <allowlist>            Comma-separated allowlist of tool names
        """;

    private const string Models = """
        provider  model            context  max-out  thinking  images
        llama     Qwen3.8-27B      262144   32768    yes       no
        llama     Plain-NoReason   32768    4096     no        no
        anthropic claude-opus-4    200000   32000    yes       yes
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "aw-pi-cli-" + Guid.NewGuid().ToString("N")[..8]);

    public PiAdapterTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static ExecutionConfiguration Execution(string? model, string? reasoning) => new("pi", model, reasoning, "fp");

    private static HerdrAgentRuntimeFactory Factory(PiCliCapabilities? installed, bool program = true)
        => new(AppContext.BaseDirectory, new ExecutableLocator(_ => null), () => null, () => installed, () => program ? ["node", "cli.js"] : null);

    private static IReadOnlyList<string> Validate(PiCliCapabilities? installed, string? model, string? reasoning, bool program = true)
        => Factory(installed, program).ValidateExecution(new ProfileId("pi-main"), Execution(model, reasoning));

    // ---- what Pi says it accepts ------------------------------------------------------------------------------------------------

    [Fact]
    public void Pis_help_and_model_list_are_read_for_its_options_levels_and_models()
    {
        var installed = PiCliCapabilities.Parse(Help, Models);

        Assert.Empty(installed.MissingOptions);
        Assert.Equal(["off", "minimal", "low", "medium", "high", "xhigh", "max"], installed.ThinkingLevels);
        Assert.True(installed.Models["llama/Qwen3.8-27B"]);
        Assert.False(installed.Models["llama/Plain-NoReason"]);
        Assert.Equal(3, installed.Models.Count);
    }

    [Fact]
    public void A_pi_that_lacks_an_option_the_launch_depends_on_is_reported_by_name()
    {
        var installed = PiCliCapabilities.Parse(Help.Replace("--session-id <id>", "--sessionid <id>", StringComparison.Ordinal), Models);

        Assert.Equal(["--session-id"], installed.MissingOptions);
    }

    [Fact]
    public void A_help_text_with_no_thinking_line_lists_no_levels()
        => Assert.Null(PiCliCapabilities.Parse("Options:\n  --model <pattern>  Model\n", Models).ThinkingLevels);

    /// <summary>What Pi writes instead of a table when no provider is configured, as its 1.x releases print it.</summary>
    private const string NoModelsAnswer = """
        No models available. Use /login to log into a provider via OAuth or API key. See:
          C:\Users\someone\AppData\Roaming\npm\node_modules\pi\docs\providers.md
          C:\Users\someone\AppData\Roaming\npm\node_modules\pi\docs\models.md
        """;

    [Theory]
    [InlineData("")]
    [InlineData(NoModelsAnswer)]
    [InlineData("No models matching \"llama qwen coder 32768 yes no\"")]
    [InlineData("Warning: errors loading models.json: unexpected token at line 3 column 7")]
    [InlineData("No model selected.\n\nUse /login to log into a provider via OAuth or API key. See:\n\nThen use /model to select a model.")]
    [InlineData("Usage: pi --list-models [search]\n  -h, --help   Show this help and do nothing else yes no")]
    [InlineData("llama     Qwen3.8-27B      262144   32768    yes       no")]    // a row-shaped line with no table around it
    public void Prose_around_model_discovery_is_never_read_as_a_model(string listing)
        => Assert.Empty(PiCliCapabilities.Parse(Help, listing).Models);

    [Fact]
    public void Only_the_rows_of_the_model_table_are_models()
    {
        const string listing = """
            Warning: errors loading models.json: one provider was skipped yes no
            provider  model            context  max-out  thinking  images
            llama     Qwen3.8-27B      262.1K   32.8K    yes       no
            openai    gpt-large        1.0M     128K     no        yes
            llama     Too-Few          262144   32768    yes
            llama     Too Many Columns 262144   32768    yes       no
            llama     No-Size          unknown  32768    yes       no
            llama     No-Flag          262144   32768    maybe     no
            Use /login to log into a provider via OAuth or API key. See:
            """;

        var installed = PiCliCapabilities.Parse(Help, listing);

        Assert.Equal(["llama/Qwen3.8-27B", "openai/gpt-large"], installed.Models.Keys.Order(StringComparer.Ordinal));
        Assert.True(installed.Models["llama/Qwen3.8-27B"]);
        Assert.False(installed.Models["openai/gpt-large"]);
    }

    // ---- what is configured after a long-lived process started ------------------------------------------------------------------

    [Fact]
    public void Each_operation_of_a_living_factory_sees_the_models_pi_lists_by_then()
    {
        var listing = NoModelsAnswer;
        var asked = 0;
        var living = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(_ => null), () => null, () =>
        {
            asked++;

            return PiCliCapabilities.Parse(Help, listing);
        }, () => ["node", "cli.js"]);

        var before = living.ForOperation();
        Assert.False(Assert.Single(before.DescribeHarnesses(), h => h.Harness == "pi").Available);
        Assert.NotEmpty(before.ValidateExecution(new ProfileId("pi-main"), Execution("llama/Qwen3.8-27B", "low")));
        Assert.NotEmpty(before.ValidateExecution(new ProfileId("pi-main"), Execution(null, null)));
        Assert.Equal(1, asked);    // one operation asks once, however often it needs the answer

        listing = Models;    // the person logs in or configures a provider while the process lives
        var after = living.ForOperation();

        var pi = Assert.Single(after.DescribeHarnesses(), h => h.Harness == "pi");
        Assert.True(pi.Available);
        Assert.Contains(pi.Models, m => m.Id == "llama/Qwen3.8-27B");
        Assert.Empty(after.ValidateExecution(new ProfileId("pi-main"), Execution("llama/Qwen3.8-27B", "low")));
        Assert.Empty(after.ValidateExecution(new ProfileId("pi-main"), Execution(null, null)));
        Assert.Equal(2, asked);
    }

    // ---- validation --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_listed_model_and_a_listed_level_are_accepted_and_so_is_a_profile_that_chooses_neither()
    {
        var installed = PiCliCapabilities.Parse(Help, Models);

        Assert.Empty(Validate(installed, "llama/Qwen3.8-27B", "low"));
        Assert.Empty(Validate(installed, "anthropic/claude-opus-4", "xhigh"));
        Assert.Empty(Validate(installed, null, null));
        Assert.Empty(Validate(installed, "llama/Qwen3.8-27B", null));
        Assert.Empty(Validate(installed, null, "high"));
    }

    [Fact]
    public void A_model_that_is_not_provider_qualified_is_refused_with_the_form_it_needs()
        => Assert.Contains("provider/id", Assert.Single(Validate(PiCliCapabilities.Parse(Help, Models), "Qwen3.8-27B", null)));

    [Theory]
    [InlineData("llama/Nope")]
    [InlineData("other/Qwen3.8-27B")]
    [InlineData("llama/Qwen3.8-27B:high")]    // Pi's own shorthand would hide a reasoning choice inside the model; it is set separately
    public void A_model_the_installed_pi_does_not_list_is_refused_never_replaced(string model)
        => Assert.Contains(model, Assert.Single(Validate(PiCliCapabilities.Parse(Help, Models), model, null)));

    [Fact]
    public void A_level_the_installed_pi_does_not_list_is_refused_naming_it_and_the_levels_it_does()
    {
        var problem = Assert.Single(Validate(PiCliCapabilities.Parse(Help, Models), "llama/Qwen3.8-27B", "ultra"));

        Assert.Contains("'ultra'", problem);
        Assert.Contains("off, minimal, low", problem);
    }

    [Fact]
    public void A_model_without_reasoning_accepts_only_off()
    {
        var installed = PiCliCapabilities.Parse(Help, Models);

        Assert.Empty(Validate(installed, "llama/Plain-NoReason", "off"));
        Assert.Contains("does not support reasoning", Assert.Single(Validate(installed, "llama/Plain-NoReason", "high")));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("llama/Qwen3.8-27B", null)]
    [InlineData(null, "low")]
    public void A_pi_with_no_model_refuses_every_profile_for_that_one_reason(string? model, string? reasoning)
        => Assert.Equal(
            "Pi lists no model; configure a provider or log in with Pi, then refresh",
            Assert.Single(Validate(PiCliCapabilities.Parse(Help, NoModelsAnswer), model, reasoning)));

    [Fact]
    public void A_pi_that_cannot_be_asked_or_found_refuses_everything_even_a_profile_that_chooses_nothing()
    {
        Assert.NotEmpty(Validate(null, "llama/Qwen3.8-27B", "low"));
        Assert.NotEmpty(Validate(null, null, null));                                       // Pi must be launchable at all
        Assert.NotEmpty(Validate(PiCliCapabilities.Parse(Help, Models), null, null, program: false));
    }

    [Fact]
    public void A_pi_missing_a_required_option_is_refused_as_a_whole()
    {
        var installed = PiCliCapabilities.Parse("Options:\n  --model <pattern>  Model\n  --thinking <level>  Set thinking level: off, low\n", Models);

        Assert.Contains("--session", Assert.Single(Validate(installed, null, null)));
    }

    [Fact]
    public void A_pi_profile_is_never_judged_by_the_claude_program_and_a_claude_profile_never_by_pi()
    {
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(_ => null), () => null, () => PiCliCapabilities.Parse(Help, Models), () => ["node", "cli.js"]);

        Assert.Empty(factory.ValidateExecution(new ProfileId("p"), Execution("llama/Qwen3.8-27B", "low")));
        Assert.NotEmpty(factory.ValidateExecution(new ProfileId("p"), new ExecutionConfiguration("claude-code", "opus", null, "fp")));   // Claude could not be asked: fails closed, not answered by Pi
    }

    [Fact]
    public void A_task_whose_roles_run_on_pi_needs_nothing_of_claude_code()
    {
        var tools = Path.Combine(_root, "tools");
        Directory.CreateDirectory(tools);
        File.WriteAllText(Path.Combine(tools, "hc.exe"), string.Empty);
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, Path_(tools), () => null, () => PiCliCapabilities.Parse(Help, Models), () => ["node", "cli.js"]);

        var prerequisites = factory.CheckPrerequisites(["pi"]);

        Assert.All(prerequisites, p => Assert.True(p.IsMet, p.Problem));
        Assert.DoesNotContain(prerequisites, p => p.Name.Contains("claude", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(factory.ValidateExecution(new ProfileId("pi-main"), Execution("llama/Qwen3.8-27B", "low")));
    }

    // ---- finding Pi without a shell ----------------------------------------------------------------------------------------------

    private ExecutableLocator Path_(params string[] directories)
        => new(name => name == "PATH" ? string.Join(Path.PathSeparator, directories) : null);

    private string WriteShim(string directory, string lastLine, bool script = true)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "pi.cmd"), "@ECHO off\r\nSETLOCAL\r\nSET dp0=%~dp0\r\n" + lastLine + "\r\n");

        if (script)
        {
            var path = Path.Combine(directory, "node_modules", "@earendil-works", "pi-coding-agent", "dist", "bundle", "cli.js");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "// pi");

            return path;
        }

        return string.Empty;
    }

    private const string ShimLine = "endLocal & goto #_undefined_# 2>NUL || title %COMSPEC% & set PATHEXT=%PATHEXT:;.JS;=;% & \"%_prog%\"  \"%dp0%\\node_modules\\@earendil-works\\pi-coding-agent\\dist\\bundle\\cli.js\" %*";

    [Fact]
    public void A_missing_pi_is_a_stated_problem_not_a_guess()
    {
        Assert.Null(PiProgram.Resolve(Path_(_root), out var problem));
        Assert.Contains("not found", problem);
    }

    [Fact]
    public void A_command_shim_is_replaced_by_node_and_the_script_it_runs_so_no_argument_passes_through_a_shell()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var shims = Path.Combine(_root, "npm");
        var cli = WriteShim(shims, ShimLine);
        File.WriteAllText(Path.Combine(shims, "node.exe"), string.Empty);

        var program = PiProgram.Resolve(Path_(shims), out var problem);

        Assert.Null(problem);
        Assert.Equal([Path.Combine(shims, "node.exe"), cli], program);
    }

    [Fact]
    public void A_shim_whose_script_is_missing_or_unrecognisable_is_never_launched()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var missing = Path.Combine(_root, "missing");
        WriteShim(missing, ShimLine, script: false);
        Assert.Null(PiProgram.Resolve(Path_(missing), out var missingProblem));
        Assert.Contains("does not exist", missingProblem);

        var odd = Path.Combine(_root, "odd");
        WriteShim(odd, "pi-something-else %*", script: false);
        Assert.Null(PiProgram.Resolve(Path_(odd), out var oddProblem));
        Assert.Contains("without a shell", oddProblem);
    }

    [Fact]
    public void A_shim_with_no_node_anywhere_is_refused()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var shims = Path.Combine(_root, "nonode");
        WriteShim(shims, ShimLine);

        Assert.Null(PiProgram.Resolve(Path_(shims), out var problem));
        Assert.Contains("node", problem);
    }

    [Fact]
    public void A_node_that_is_itself_a_command_shim_is_refused_because_windows_would_run_it_through_a_shell()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var shims = WriteManaged("scriptnode", node: false);
        File.WriteAllText(Path.Combine(shims, "node.cmd"), "@ECHO off\r\n");

        Assert.Null(PiProgram.Resolve(Path_(shims), out var problem));
        Assert.Contains("node.cmd", problem);
        Assert.Contains("without a shell", problem);
    }

    // ---- Pi's managed Windows installer ------------------------------------------------------------------------------------------

    private const string ManagedShim = "@ECHO off\r\nnode \"%~dp0pi-launcher.js\" %*\r\n";

    private const string PowerShellShim = "#!/usr/bin/env pwsh\n$basedir=Split-Path $MyInvocation.MyCommand.Definition -Parent\n& node (Join-Path $basedir \"pi-launcher.js\") $args\nexit $LASTEXITCODE\n";

    private string WriteManaged(string name, string shim = ManagedShim, string? launcher = "// pi launcher", bool node = true)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, name, "agent", "bin")).FullName;
        File.WriteAllText(Path.Combine(directory, "pi.cmd"), shim);

        if (launcher is not null)
            File.WriteAllText(Path.Combine(directory, "pi-launcher.js"), launcher);

        if (node)
            File.WriteAllText(Path.Combine(directory, "node.exe"), string.Empty);

        return directory;
    }

    [Fact]
    public void The_managed_shim_is_replaced_by_node_and_the_launcher_beside_it()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var shims = WriteManaged("managed");

        var program = PiProgram.Resolve(Path_(shims), out var problem);

        Assert.Null(problem);
        Assert.Equal([Path.Combine(shims, "node.exe"), Path.Combine(shims, "pi-launcher.js")], program);
        Assert.All(program!, part => Assert.True(Path.IsPathFullyQualified(part)));
    }

    [Fact]
    public void The_managed_launcher_is_run_by_the_node_on_path_when_none_is_beside_it()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var shims = WriteManaged("pathnode", node: false);
        var nodeDirectory = Directory.CreateDirectory(Path.Combine(_root, "nodejs")).FullName;
        File.WriteAllText(Path.Combine(nodeDirectory, "node.exe"), string.Empty);

        var program = PiProgram.Resolve(Path_(shims, nodeDirectory), out _);

        Assert.Equal([Path.Combine(nodeDirectory, "node.exe"), Path.Combine(shims, "pi-launcher.js")], program);
    }

    [Theory]
    [InlineData("@echo off\nnode \"%~dp0pi-launcher.js\" %*\n")]
    [InlineData("@ECHO off\r\nnode \"%~dp0pi-launcher.js\" %*")]
    [InlineData("\r\n  @Echo   Off  \r\n\r\n\tnode\t \"%~dp0pi-launcher.js\"   %*  \r\n\r\n")]
    public void The_managed_shim_is_recognised_however_it_is_spaced(string shim)
    {
        if (!OperatingSystem.IsWindows())
            return;

        Assert.NotNull(PiProgram.Resolve(Path_(WriteManaged("spaced", shim)), out _));
    }

    [Theory]
    [InlineData("@ECHO off\r\nnode \"%~dp0pi-launcher.js\" %*\r\ncalc.exe\r\n")]
    [InlineData("@ECHO off\r\ncalc.exe\r\nnode \"%~dp0pi-launcher.js\" %*\r\n")]
    [InlineData("@ECHO off & calc.exe\r\nnode \"%~dp0pi-launcher.js\" %*\r\n")]
    [InlineData("@ECHO off\r\nnode \"%~dp0pi-launcher.js\" %* & calc.exe\r\n")]
    [InlineData("@ECHO off\r\nnode \"%~dp0pi-launcher.js\" %* | more\r\n")]
    [InlineData("@ECHO off\r\nnode \"%~dp0pi-launcher.js\" %* > out.txt\r\n")]
    [InlineData("@ECHO off\r\nnode --require \"%~dp0other.js\" \"%~dp0pi-launcher.js\" %*\r\n")]
    [InlineData("@ECHO off\r\nnode \"%~dp0pi-launcher.js\" --yolo %*\r\n")]
    [InlineData("@ECHO off\r\nnode \"%~dp0pi-launcher.js\"\r\n")]
    [InlineData("@ECHO off\r\nnode \"%~dp0other.js\" %*\r\n")]
    [InlineData("@ECHO off\r\nnode \"%~dp0..\\pi-launcher.js\" %*\r\n")]
    [InlineData("@ECHO off\r\nnode \"C:\\elsewhere\\pi-launcher.js\" %*\r\n")]
    [InlineData("@ECHO off\r\nnode \"pi-launcher.js\" %*\r\n")]
    [InlineData("@ECHO off\r\n\"%~dp0evil.exe\" \"%~dp0pi-launcher.js\" %*\r\n")]
    [InlineData("@ECHO off\r\nrem node \"%~dp0pi-launcher.js\" %*\r\nnode \"%~dp0other.js\" %*\r\n")]
    [InlineData("node \"%~dp0pi-launcher.js\" %*\r\n")]
    [InlineData("")]
    public void Any_other_command_shim_is_never_trusted_as_the_managed_one(string shim)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var shims = WriteManaged("changed", shim);
        File.WriteAllText(Path.Combine(shims, "other.js"), "// not the launcher");

        Assert.Null(PiProgram.Resolve(Path_(shims), out var problem));
        Assert.Contains("without a shell", problem);
    }

    [Fact]
    public void A_managed_shim_without_its_launcher_beside_it_is_never_launched()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var shims = WriteManaged("nolauncher", launcher: null);
        File.WriteAllText(Path.Combine(shims, "..", "pi-launcher.js"), "// in the wrong folder");

        Assert.Null(PiProgram.Resolve(Path_(shims), out var problem));
        Assert.Contains(Path.Combine(shims, "pi-launcher.js"), problem);
        Assert.Contains("does not exist", problem);
    }

    [Fact]
    public void Only_a_program_named_pi_is_considered_and_a_powershell_shim_never_is()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var shims = WriteManaged("names");
        File.WriteAllText(Path.Combine(shims, "pi.ps1"), PowerShellShim);

        Assert.Equal([Path.Combine(shims, "node.exe"), Path.Combine(shims, "pi-launcher.js")], PiProgram.Resolve(Path_(shims), out _));

        File.Move(Path.Combine(shims, "pi.cmd"), Path.Combine(shims, "pi-launcher.cmd"));

        Assert.Null(PiProgram.Resolve(Path_(shims), out var problem));
        Assert.Contains("not found", problem);
    }

    [Fact]
    public void A_new_and_a_resumed_session_start_node_with_the_launcher_ahead_of_their_own_arguments()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var program = PiProgram.Resolve(Path_(WriteManaged("sessions")), out _)!;
        var launch = PiLaunch.Profile(new ProfileId("pi-main"), program, new ClaudeEvidenceOptions { HookExecutable = "hook.exe" }, model: "llama/Qwen3.8-27B", reasoning: "low");
        var reference = launch.Conversation!.NewReference();

        Assert.Equal([.. program, "--session-id", reference, "--model", "llama/Qwen3.8-27B", "--thinking", "low"], launch.Conversation.ForNewConversation(launch.Argv, reference));
        Assert.Equal([.. program, "--session", reference, "--model", "llama/Qwen3.8-27B", "--thinking", "low"], launch.Conversation.ForResume(launch.Argv, reference));
    }

    // Stands in for the real launcher: answers the two capability questions and otherwise echoes the arguments it received.
    private static string EchoingLauncher => $$"""
        const args = process.argv.slice(2);
        if (args.join(" ") === "--help") console.log({{JsonSerializer.Serialize(Help)}});
        else if (args.join(" ") === "--offline --list-models") console.log({{JsonSerializer.Serialize(Models)}});
        else console.log(JSON.stringify(args));
        """;

    private static string? InstalledNode => new ExecutableLocator(Environment.GetEnvironmentVariable).Find("node");

    [WindowsNodeFact]
    public void Arguments_reach_the_managed_launcher_exactly_as_given()
    {
        string[] arguments = ["a b", "\"quoted\"", "x&whoami", "%PATH%", "!x!", "^|<>", @"C:\dir with space\", string.Empty];
        var shims = WriteManaged("forwarding", launcher: EchoingLauncher, node: false);
        var program = PiProgram.Resolve(Path_(shims, Path.GetDirectoryName(InstalledNode)!), out _)!;

        var echoed = new ProcessToolProbe().FirstLine([.. program, .. arguments], TimeSpan.FromSeconds(30));

        Assert.Equal(arguments, JsonSerializer.Deserialize<string[]>(echoed!));
    }

    [WindowsNodeFact]
    public void Model_and_reasoning_are_validated_by_asking_the_managed_launcher()
    {
        var shims = WriteManaged("validation", launcher: EchoingLauncher, node: false);
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, Path_(shims, Path.GetDirectoryName(InstalledNode)!));

        Assert.Empty(factory.ValidateExecution(new ProfileId("pi-main"), Execution("llama/Qwen3.8-27B", "low")));
        Assert.Contains("llama/Nope", Assert.Single(factory.ValidateExecution(new ProfileId("pi-main"), Execution("llama/Nope", null))));
        Assert.Contains("'ultra'", Assert.Single(factory.ValidateExecution(new ProfileId("pi-main"), Execution(null, "ultra"))));
    }
}

public sealed class WindowsNodeFactAttribute : FactAttribute
{
    public WindowsNodeFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || new ExecutableLocator(Environment.GetEnvironmentVariable).Find("node") is null)
            Skip = "Needs Windows and Node.js on PATH.";
    }
}
