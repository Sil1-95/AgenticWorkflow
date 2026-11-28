using System.Diagnostics;
using System.Text.RegularExpressions;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Runtime;

/// <summary>One role's binding as the run recorded it, in the form a runtime launches from: the profile and exactly the execution configuration recorded with it.</summary>
internal sealed record LaunchBinding(RoleId Role, ProfileId Profile, ExecutionConfiguration Execution);

/// <summary>
/// The bindings a run launches from, read from the run's own history, never from the project's configuration: a later change to a profile (or its removal) does not reach a run that
/// already recorded its bindings. A runtime factory is given these and nothing else about which agent to start.
/// </summary>
internal sealed class RunBindings
{
    private readonly IReadOnlyList<LaunchBinding> _bindings;

    public RunBindings(IReadOnlyList<LaunchBinding> bindings, ExecutionStrategy strategy = ExecutionStrategy.Adaptive)
    {
        _bindings = bindings;
        ExecutionStrategy = strategy;
    }

    public IReadOnlyList<LaunchBinding> All => _bindings;

    /// <summary>The task's own execution strategy: with the role of a binding, what its session may do.</summary>
    public ExecutionStrategy ExecutionStrategy { get; }

    public LaunchBinding? Find(RoleId role) => _bindings.FirstOrDefault(b => b.Role == role);

    /// <summary>The run's recorded bindings.</summary>
    public static RunBindings From(WorkflowTask task)
        => new(
            [
                .. task.RoleBindings.Values
                    .OrderBy(b => b.Role.Id.Value, StringComparer.Ordinal)
                    .Select(b => new LaunchBinding(b.Role.Id, b.Profile.Id, b.Execution)),
            ],
            task.ExecutionStrategy);
}

/// <summary>
/// What the installed Claude Code says it accepts, read from its own <c>--help</c>: whether it has a model option, the model names that option's description mentions, and which reasoning
/// ("effort") levels it lists. Nothing is assumed beyond what the program reports, so a build that lacks an option, or drops a level, refuses a profile that asks for it instead of passing
/// a flag it would not understand.
/// </summary>
internal sealed partial class ClaudeCliCapabilities(bool supportsModel, IReadOnlyList<string>? effortLevels, IReadOnlyList<string> modelAliases, bool canListModels)
{
    public bool SupportsModel { get; } = supportsModel;

    /// <summary>Whether the program has every option <see cref="ClaudeModelListing"/> needs to ask it for its models.</summary>
    public bool CanListModels { get; } = canListModels;

    /// <summary>The levels <c>--effort</c> accepts; null when the program has no such option.</summary>
    public IReadOnlyList<string>? EffortLevels { get; } = effortLevels;

    /// <summary>The model names the <c>--model</c> description quotes. Examples the program gives, not the list of models an account may use.</summary>
    public IReadOnlyList<string> ModelAliases { get; } = modelAliases;

    public static ClaudeCliCapabilities Parse(string help)
    {
        ArgumentNullException.ThrowIfNull(help);

        var model = ModelOption().Match(help);
        IReadOnlyList<string> aliases = model.Success ? [.. QuotedName().Matches(Section(help, model)).Select(name => name.Groups[1].Value).Distinct(StringComparer.Ordinal)] : [];
        IReadOnlyList<string>? levels = null;

        if (EffortOption().Match(help) is { Success: true } effort)
        {
            // The levels are the parenthesised list that follows the option's name.
            if (Levels().Match(Section(help, effort)) is { Success: true } list)
                levels = [.. list.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
        }

        return new ClaudeCliCapabilities(model.Success, levels, aliases, ClaudeModelListing.RequiredOptions.All(option => Offers(help, option)));
    }

    private static bool Offers(string help, string option)
        => Regex.IsMatch(help, $@"^\s+(?:-\w,\s+)?{Regex.Escape(option)}(?![\w-])", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>The text of one option: from its name to where the next option begins.</summary>
    private static string Section(string help, Match option)
    {
        var description = help[option.Index..];
        var next = NextOption().Match(description, option.Length);

        return next.Success ? description[..next.Index] : description;
    }

    /// <summary>Asks the program at <paramref name="executable"/> for its help, without a shell and with a time limit. Null when it could not be asked.</summary>
    public static ClaudeCliCapabilities? Probe(string executable, TimeSpan timeout)
    {
        try
        {
            var start = new ProcessStartInfo(executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),   // not the workspace: asking for help must load nothing of a project
            };
            start.ArgumentList.Add("--help");

            using var process = Process.Start(start);

            if (process is null)
                return null;

            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(timeout))
            {
                process.Kill(entireProcessTree: true);

                return null;
            }

            return process.ExitCode == 0 ? Parse(output.GetAwaiter().GetResult()) : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^\s+(?:-\w,\s+)?--model\b", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ModelOption();

    [GeneratedRegex(@"^\s+(?:-\w,\s+)?--effort\b", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex EffortOption();

    [GeneratedRegex(@"^\s+(?:-\w,\s+)?--[a-z]", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NextOption();

    [GeneratedRegex(@"\(([A-Za-z0-9_.\- ,]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex Levels();

    [GeneratedRegex(@"'([A-Za-z0-9][A-Za-z0-9._:\[\]-]*)'", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedName();
}
