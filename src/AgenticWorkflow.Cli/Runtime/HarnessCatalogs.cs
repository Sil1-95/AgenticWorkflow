using AgenticWorkflow.Cli.Configuration;

namespace AgenticWorkflow.Cli.Runtime;

/// <summary>Where the model names a harness offers come from, so that a client never presents one source as another.</summary>
internal static class ModelDiscovery
{
    /// <summary>The installed program enumerated the models it can run; a name outside the list is refused.</summary>
    public const string Listed = "listed";

    /// <summary>The program cannot enumerate models: these are only the names its own help mentions. Another name may be typed, and is not verified.</summary>
    public const string Named = "named";

    /// <summary>The program reported the models it offers this installation. Another name may be typed, and is not verified.</summary>
    public const string Offered = "offered";

    /// <summary>No model name could be learned from the program.</summary>
    public const string None = "none";
}

/// <param name="Reasoning">The reasoning levels the harness accepts together with this model; empty when none can be chosen.</param>
/// <param name="Name">What the program calls the model, when it says something besides the id.</param>
internal sealed record HarnessModel(string Id, IReadOnlyList<string> Reasoning, string? Name = null);

/// <summary>
/// What one installed harness offers a person to choose, in the single shape every harness answers in, so that a client needs to know no harness. It only describes: whether a chosen
/// combination can be launched is still decided by <see cref="IAgentRuntimeFactory.ValidateExecution"/> when a role is bound. Leaving a model or a reasoning level unset is always a
/// choice of its own (the harness's own setting applies) and is never replaced by one of these.
/// </summary>
/// <param name="Available">False when this harness cannot be launched here at all; <see cref="Problems"/> says why.</param>
/// <param name="ModelDiscovery">One of the <see cref="Runtime.ModelDiscovery"/> values.</param>
/// <param name="CustomModelAllowed">Whether a model that is not in <see cref="Models"/> may be typed by hand.</param>
/// <param name="Reasoning">The levels that can be chosen without a listed model: with the harness's own model, or a hand-typed one.</param>
internal sealed record HarnessCapabilities(
    string Harness,
    string Name,
    bool Available,
    IReadOnlyList<string> Problems,
    string ModelDiscovery,
    string ModelNote,
    IReadOnlyList<HarnessModel> Models,
    bool CustomModelAllowed,
    IReadOnlyList<string> Reasoning)
{
    public static HarnessCapabilities Unavailable(string harness, string name, params IReadOnlyList<string> problems)
        => new(harness, name, false, problems, Runtime.ModelDiscovery.None, string.Empty, [], false, []);
}

/// <summary>The capability contract a harness implements to be offered for selection. A new harness adds one of these.</summary>
internal interface IHarnessCatalog
{
    HarnessCapabilities Describe();
}

/// <summary>
/// Claude Code, described from its own <c>--help</c> and, for the models, from what it reports at start-up (<see cref="ClaudeModelListing"/>). When it reports none, only the names its
/// help mentions are offered. Neither is claimed to be every model an account may use.
/// </summary>
internal sealed class ClaudeCodeCatalog(string? executable, Func<ClaudeCliCapabilities?> capabilities, Func<IReadOnlyList<ClaudeModel>?> offeredModels) : IHarnessCatalog
{
    private const string DisplayName = "Claude Code";
    private const string OfferedNote =
        "The models Claude Code offers this installation in its own model picker. That may not be every model your account can use; a model name you type is passed to it as written and is not verified.";
    private const string NamedNote =
        "Claude Code's model list could not be read. The names offered are only the ones its help mentions, not every model your account can use; a model name you type is passed to it as written and is not verified.";

    public HarnessCapabilities Describe()
    {
        if (executable is null)
            return HarnessCapabilities.Unavailable(Harnesses.ClaudeCode, DisplayName, "'claude' was not found on PATH");

        if (capabilities() is not { } installed)
        {
            return new HarnessCapabilities(
                Harnesses.ClaudeCode,
                DisplayName,
                true,
                ["'claude --help' did not answer, so no model or reasoning level can be chosen; Claude Code's own settings apply"],
                Runtime.ModelDiscovery.None,
                string.Empty,
                [],
                false,
                []);
        }

        var reasoning = installed.EffortLevels ?? [];
        var (discovery, note, models) = Models(installed, reasoning);

        return new HarnessCapabilities(Harnesses.ClaudeCode, DisplayName, true, [], discovery, note, models, installed.SupportsModel, reasoning);
    }

    private (string Discovery, string Note, IReadOnlyList<HarnessModel> Models) Models(ClaudeCliCapabilities installed, IReadOnlyList<string> reasoning)
    {
        if (!installed.SupportsModel)
            return (Runtime.ModelDiscovery.None, "The installed Claude Code has no model option.", []);

        if (installed.CanListModels && offeredModels() is { } offered)
        {
            // A level is offered for a model only when the program both reports it for that model and accepts it as an option.
            return (
                Runtime.ModelDiscovery.Offered,
                OfferedNote,
                [.. offered.Select(model => new HarnessModel(model.Id, [.. model.EffortLevels.Where(reasoning.Contains)], model.Name))]);
        }

        IReadOnlyList<HarnessModel> named = [.. installed.ModelAliases.Select(alias => new HarnessModel(alias, reasoning))];

        return (named.Count > 0 ? Runtime.ModelDiscovery.Named : Runtime.ModelDiscovery.None, NamedNote, named);
    }
}

/// <summary>Pi, described from its own <c>--help</c> and <c>--offline --list-models</c>, which enumerate exactly what it will be allowed to launch.</summary>
internal sealed class PiCatalog(Func<string?> launchProblem, Func<PiCliCapabilities?> capabilities) : IHarnessCatalog
{
    private const string DisplayName = "Pi";
    private const string NoReasoning = "off";
    private const string ListedNote = "The models the installed Pi lists. Only these can be chosen.";

    /// <summary>Why a Pi that lists no model cannot be used, a profile that leaves the model to Pi included: it would start and wait for a model that never comes.</summary>
    public const string NoModelProblem = "Pi lists no model; configure a provider or log in with Pi, then refresh";

    public HarnessCapabilities Describe()
    {
        if (launchProblem() is { } problem)
            return HarnessCapabilities.Unavailable(Harnesses.Pi, DisplayName, problem);

        if (capabilities() is not { } installed)
            return HarnessCapabilities.Unavailable(Harnesses.Pi, DisplayName, "the installed Pi did not answer 'pi --help' and 'pi --list-models'");

        if (installed.MissingOptions.Count > 0)
            return HarnessCapabilities.Unavailable(Harnesses.Pi, DisplayName, $"the installed Pi does not offer {string.Join(", ", installed.MissingOptions)}, which AgenticWorkflow needs to launch and resume it");

        if (installed.Models.Count == 0)
            return HarnessCapabilities.Unavailable(Harnesses.Pi, DisplayName, NoModelProblem);

        var levels = installed.ThinkingLevels ?? [];
        IReadOnlyList<string> withoutReasoning = [.. levels.Where(level => string.Equals(level, NoReasoning, StringComparison.Ordinal))];
        IReadOnlyList<HarnessModel> models = [.. installed.Models.OrderBy(model => model.Key, StringComparer.Ordinal).Select(model => new HarnessModel(model.Key, model.Value ? levels : withoutReasoning))];

        return new HarnessCapabilities(Harnesses.Pi, DisplayName, true, [], Runtime.ModelDiscovery.Listed, ListedNote, models, false, levels);
    }
}
