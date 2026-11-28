using System.Text.Json;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>What <c>aw harnesses</c> offers a person to choose: only what each installed program says about itself, with its source stated and a failure stated as one.</summary>
public sealed class HarnessCatalogTests
{
    private const string PiHelp = """
        Options:
          --model <pattern>              Model pattern or ID
          --thinking <level>             Set thinking level: off, minimal, low, medium, high, xhigh, max
          --session <path|id>            Use a specific session file or partial UUID
          --session-id <id>              Use a specific session id
          --extension, -e <path>         Load an extension file
          --tools <allowlist>            Comma-separated allowlist of tool names
        """;

    private const string PiModels = """
        provider  model            context  max-out  thinking  images
        llama     Qwen3.8-27B      262144   32768    yes       no
        llama     Plain-NoReason   32768    4096     no        no
        """;

    private const string ClaudeHelp = """
        Options:
          --effort <level>                  Effort level for the current session (low, medium, high)
          --model <model>                   Model for the current session. Provide an alias for the latest model (e.g. 'sonnet' or 'opus') or a model's full name.
          --permission-mode <mode>          Permission mode
        """;

    private static HarnessCapabilities Pi(PiCliCapabilities? installed, string? launchProblem = null)
        => new PiCatalog(() => launchProblem, () => installed).Describe();

    private const string ListingOptions = """

          -p, --print                       Print response and exit
          --input-format <format>           Input format (only works with --print)
          --output-format <format>          Output format (only works with --print)
          --verbose                         Override the verbose setting
          --safe-mode                       Start with all customizations disabled
          --strict-mcp-config               Only use MCP servers from --mcp-config
          --no-session-persistence          Don't save sessions to disk
          --tools <tools...>                Built-in tools to make available
        """;

    private const string ClaudeAnswer =
        """{"type":"control_response","response":{"subtype":"success","request_id":"aw-models","response":{"models":[{"value":"default","displayName":"Default (recommended)","supportsEffort":true,"supportedEffortLevels":["low"]},{"value":"haiku","displayName":"Haiku","supportsEffort":true,"supportedEffortLevels":["low","medium","max"]},{"value":"claude-older-1","displayName":"Older"},{"displayName":"nameless"}]}}}""";

    private static HarnessCapabilities Claude(string? executable, string? help, IReadOnlyList<ClaudeModel>? offered = null)
        => new ClaudeCodeCatalog(executable, () => help is null ? null : ClaudeCliCapabilities.Parse(help), () => offered).Describe();

    [Fact]
    public void Pi_offers_exactly_the_models_it_lists_with_the_levels_each_accepts()
    {
        var pi = Pi(PiCliCapabilities.Parse(PiHelp, PiModels));

        Assert.True(pi.Available);
        Assert.Equal(ModelDiscovery.Listed, pi.ModelDiscovery);
        Assert.False(pi.CustomModelAllowed);
        Assert.Equal(["llama/Plain-NoReason", "llama/Qwen3.8-27B"], pi.Models.Select(m => m.Id));
        Assert.Equal(["off"], pi.Models[0].Reasoning);
        Assert.Equal(["off", "minimal", "low", "medium", "high", "xhigh", "max"], pi.Models[1].Reasoning);
        Assert.Empty(pi.Problems);
    }

    [Fact]
    public void A_pi_that_cannot_be_launched_or_asked_is_unavailable_and_says_why()
    {
        var unlaunchable = Pi(PiCliCapabilities.Parse(PiHelp, PiModels), "'pi' was not found on PATH");
        var silent = Pi(null);

        Assert.All([unlaunchable, silent], pi =>
        {
            Assert.False(pi.Available);
            Assert.Empty(pi.Models);
            Assert.Empty(pi.Reasoning);
            Assert.NotEmpty(pi.Problems);
        });
        Assert.Contains("not found on PATH", Assert.Single(unlaunchable.Problems));
    }

    [Fact]
    public void A_pi_whose_table_has_no_row_is_unavailable_and_says_what_to_do()
    {
        var pi = Pi(PiCliCapabilities.Parse(PiHelp, "provider  model  context  max-out  thinking  images\n"));

        AssertUnusableForLackOfAModel(pi);
    }

    [Fact]
    public void A_pi_that_answers_that_no_model_is_available_offers_nothing_to_choose_its_own_default_included()
    {
        var pi = Pi(PiCliCapabilities.Parse(PiHelp, "No models available. Use /login to log into a provider via OAuth or API key. See:\n  providers.md\n"));

        AssertUnusableForLackOfAModel(pi);
    }

    /// <summary>A client offers nothing of an unavailable harness, neither a model nor the harness's own default.</summary>
    private static void AssertUnusableForLackOfAModel(HarnessCapabilities pi)
    {
        Assert.False(pi.Available);
        Assert.Equal(ModelDiscovery.None, pi.ModelDiscovery);
        Assert.Empty(pi.Models);
        Assert.Empty(pi.Reasoning);
        Assert.Equal("Pi lists no model; configure a provider or log in with Pi, then refresh", Assert.Single(pi.Problems));
    }

    [Fact]
    public void Each_operation_of_a_living_factory_asks_claude_code_what_it_accepts_and_offers_by_then()
    {
        var help = "Options:\n  --model <model>   Model for the current session.\n  --effort <level>   Effort level (low, medium)\n" + ListingOptions;
        IReadOnlyList<ClaudeModel> offered = [new ClaudeModel("older", "Older", ["low"])];
        var bin = Directory.CreateTempSubdirectory("aw-claude-");

        try
        {
            File.WriteAllText(Path.Combine(bin.FullName, OperatingSystem.IsWindows() ? "claude.exe" : "claude"), string.Empty);
            var locator = new ExecutableLocator(name => name == "PATH" ? bin.FullName : null);
            var living = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, locator, () => ClaudeCliCapabilities.Parse(help), () => null, () => null, () => offered);
            var newer = new ExecutionConfiguration("claude-code", "newer", "high", "fp");

            var before = living.ForOperation();
            Assert.Equal(["older"], before.DescribeHarnesses()[0].Models.Select(m => m.Id));
            Assert.NotEmpty(before.ValidateExecution(new ProfileId("p"), newer));

            help = help.Replace("(low, medium)", "(low, medium, high)", StringComparison.Ordinal);    // the program is updated while the process lives
            offered = [new ClaudeModel("newer", "Newer", ["high"])];
            var after = living.ForOperation();

            Assert.Equal(["newer"], after.DescribeHarnesses()[0].Models.Select(m => m.Id));
            Assert.Empty(after.ValidateExecution(new ProfileId("p"), newer));
        }
        finally
        {
            bin.Delete(recursive: true);
        }
    }

    [Fact]
    public void Claude_code_offers_only_the_names_its_help_mentions_and_never_calls_them_a_list()
    {
        var claude = Claude("claude", ClaudeHelp);

        Assert.True(claude.Available);
        Assert.Equal(ModelDiscovery.Named, claude.ModelDiscovery);
        Assert.Equal(["sonnet", "opus"], claude.Models.Select(m => m.Id));
        Assert.True(claude.CustomModelAllowed);
        Assert.Equal(["low", "medium", "high"], claude.Reasoning);
        Assert.Contains("could not be read", claude.ModelNote);
        Assert.Contains("not every model", claude.ModelNote);
    }

    [Fact]
    public void Claude_codes_answer_is_read_as_the_models_it_offers()
    {
        Assert.True(ClaudeModelListing.TryReadAnswer(ClaudeAnswer, out var models));

        Assert.Equal(["haiku", "claude-older-1"], models!.Select(m => m.Id));
        Assert.Equal("Haiku", models![0].Name);
        Assert.Equal(["low", "medium", "max"], models[0].EffortLevels);
        Assert.Empty(models[1].EffortLevels);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("""{"type":"system","subtype":"init"}""")]
    [InlineData("""{"type":"control_response","response":{"request_id":"someone-else","response":{"models":[{"value":"x"}]}}}""")]
    public void Anything_but_the_answer_to_the_request_is_passed_over(string line)
        => Assert.False(ClaudeModelListing.TryReadAnswer(line, out _));

    [Theory]
    [InlineData("""{"type":"control_response","response":{"subtype":"error","request_id":"aw-models","error":"unsupported"}}""")]
    [InlineData("""{"type":"control_response","response":{"request_id":"aw-models","response":{"models":[]}}}""")]
    [InlineData("""{"type":"control_response","response":{"request_id":"aw-models","response":{"models":"all"}}}""")]
    public void An_answer_without_a_usable_list_gives_no_models(string line)
    {
        Assert.True(ClaudeModelListing.TryReadAnswer(line, out var models));
        Assert.Null(models);
    }

    [Fact]
    public void Claude_code_offers_the_models_it_reports_with_the_levels_it_accepts_for_each()
    {
        ClaudeModelListing.TryReadAnswer(ClaudeAnswer, out var offered);

        var claude = Claude("claude", ClaudeHelp + ListingOptions, offered);

        Assert.Equal(ModelDiscovery.Offered, claude.ModelDiscovery);
        Assert.Equal(["haiku", "claude-older-1"], claude.Models.Select(m => m.Id));
        Assert.Equal("Haiku", claude.Models[0].Name);
        Assert.Equal(["low", "medium"], claude.Models[0].Reasoning);
        Assert.Empty(claude.Models[1].Reasoning);
        Assert.True(claude.CustomModelAllowed);
        Assert.Contains("not verified", claude.ModelNote);
        Assert.Contains("may not be every model", claude.ModelNote);
    }

    [Fact]
    public void A_claude_code_whose_list_cannot_be_read_falls_back_to_the_names_in_its_help_and_says_so()
    {
        var claude = Claude("claude", ClaudeHelp + ListingOptions, offered: null);

        Assert.Equal(ModelDiscovery.Named, claude.ModelDiscovery);
        Assert.Equal(["sonnet", "opus"], claude.Models.Select(m => m.Id));
        Assert.True(claude.CustomModelAllowed);
        Assert.Contains("could not be read", claude.ModelNote);
    }

    [Theory]
    [InlineData("--safe-mode")]
    [InlineData("--no-session-persistence")]
    [InlineData("--tools")]
    public void A_claude_code_without_an_option_that_keeps_asking_harmless_is_not_asked(string missing)
    {
        var help = string.Join('\n', (ClaudeHelp + ListingOptions).Split('\n').Where(line => !line.Contains(missing, StringComparison.Ordinal)));
        var asked = false;

        var claude = new ClaudeCodeCatalog("claude", () => ClaudeCliCapabilities.Parse(help), () =>
        {
            asked = true;

            return null;
        }).Describe();

        Assert.False(asked);
        Assert.Equal(ModelDiscovery.Named, claude.ModelDiscovery);
    }

    [Fact]
    public void A_claude_code_that_is_missing_or_silent_offers_nothing_to_choose()
    {
        var missing = Claude(null, ClaudeHelp);
        var silent = Claude("claude", null);

        Assert.False(missing.Available);
        Assert.NotEmpty(missing.Problems);
        Assert.True(silent.Available);
        Assert.Equal(ModelDiscovery.None, silent.ModelDiscovery);
        Assert.Empty(silent.Models);
        Assert.False(silent.CustomModelAllowed);
        Assert.NotEmpty(silent.Problems);
    }

    [Fact]
    public async Task The_command_prints_one_json_document_and_starts_no_runtime()
    {
        using var harness = new CliHarness();
        harness.Factory.Catalogs = [Claude("claude", ClaudeHelp), Pi(null)];

        var exit = await harness.RunAsync("harnesses");

        Assert.Equal(0, exit);
        using var document = JsonDocument.Parse(harness.Out.ToString());
        var harnesses = document.RootElement.GetProperty("harnesses");
        Assert.Equal(2, harnesses.GetArrayLength());
        Assert.Equal("claude-code", harnesses[0].GetProperty("harness").GetString());
        Assert.Equal("named", harnesses[0].GetProperty("modelDiscovery").GetString());
        Assert.True(harnesses[0].GetProperty("customModelAllowed").GetBoolean());
        Assert.Equal("sonnet", harnesses[0].GetProperty("models")[0].GetProperty("id").GetString());
        Assert.False(harnesses[1].GetProperty("available").GetBoolean());
        Assert.Equal(0, harness.Factory.Created);
    }
}
