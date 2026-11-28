using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AgenticWorkflow.Cli.Runtime;

/// <summary>
/// What the installed Pi says it accepts, read from its own <c>--help</c> and <c>--list-models</c>: the options AgenticWorkflow launches it with, the reasoning ("thinking") levels, and the
/// provider-qualified models it lists (and whether each supports reasoning). Nothing is assumed beyond what the program reports, and Pi itself would only warn about a model or level it
/// cannot use and carry on with another, so every value is checked here, before a launch.
/// </summary>
internal sealed partial class PiCliCapabilities
{
    /// <summary>The options a Pi launch from AgenticWorkflow depends on. A Pi without any of them cannot be driven faithfully and is refused as a whole.</summary>
    public static IReadOnlyList<string> RequiredOptions { get; } = ["--model", "--thinking", "--session", "--session-id", "--extension", "--tools"];

    private static readonly string[] ModelTableHeader = ["provider", "model", "context", "max-out", "thinking", "images"];

    public PiCliCapabilities(IReadOnlyList<string> missingOptions, IReadOnlyList<string>? thinkingLevels, IReadOnlyDictionary<string, bool> models)
    {
        MissingOptions = missingOptions;
        ThinkingLevels = thinkingLevels;
        Models = models;
    }

    /// <summary>Required options the program does not list; empty when it can be launched as AgenticWorkflow needs.</summary>
    public IReadOnlyList<string> MissingOptions { get; }

    /// <summary>The levels <c>--thinking</c> accepts; null when the program does not say.</summary>
    public IReadOnlyList<string>? ThinkingLevels { get; }

    /// <summary>Every model <c>pi --list-models</c> shows, as <c>provider/id</c>, and whether it supports reasoning.</summary>
    public IReadOnlyDictionary<string, bool> Models { get; }

    public static PiCliCapabilities Parse(string help, string listedModels)
    {
        ArgumentNullException.ThrowIfNull(help);
        ArgumentNullException.ThrowIfNull(listedModels);

        var missing = RequiredOptions.Where(option => !Regex.IsMatch(help, @"(^|[\s,])" + Regex.Escape(option) + @"(?=[\s<,]|$)", RegexOptions.Multiline | RegexOptions.CultureInvariant)).ToList();

        IReadOnlyList<string>? levels = null;

        if (ThinkingOption().Match(help) is { Success: true } thinking)
            levels = [.. thinking.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

        return new PiCliCapabilities(missing, levels, ModelsOf(listedModels));
    }

    /// <summary>
    /// The rows of the table <c>pi --list-models</c> prints under its header. Pi writes prose to the same stream instead of a table when it has no model to offer, so only a line with
    /// the table's own shape, after the table's header, is a model.
    /// </summary>
    private static Dictionary<string, bool> ModelsOf(string listedModels)
    {
        var models = new Dictionary<string, bool>(StringComparer.Ordinal);
        var rows = listedModels
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .SkipWhile(columns => !columns.SequenceEqual(ModelTableHeader, StringComparer.Ordinal))
            .Skip(1);

        foreach (var columns in rows)
        {
            if (columns is [var provider, var model, var context, var maxOutput, var thinking, var images]
                && TokenCount().IsMatch(context) && TokenCount().IsMatch(maxOutput) && IsYesOrNo(thinking) && IsYesOrNo(images))
            {
                models[$"{provider}/{model}"] = string.Equals(thinking, "yes", StringComparison.Ordinal);
            }
        }

        return models;
    }

    private static bool IsYesOrNo(string value) => value is "yes" or "no";

    /// <summary>Asks the Pi at <paramref name="program"/> for its help and its models, without a shell and with a time limit. Null when it could not be asked.</summary>
    public static PiCliCapabilities? Probe(IReadOnlyList<string> program, TimeSpan timeout)
    {
        var help = Run(program, ["--help"], timeout);
        var models = help is null ? null : Run(program, ["--offline", "--list-models"], timeout);

        return help is null || models is null ? null : Parse(help, models);
    }

    private static string? Run(IReadOnlyList<string> program, IEnumerable<string> arguments, TimeSpan timeout)
    {
        try
        {
            var start = new ProcessStartInfo(program[0])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8,   // what Node writes, whatever the console's code page
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),   // not the workspace: asking what Pi offers must load nothing of a project
            };

            foreach (var argument in program.Skip(1).Concat(arguments))
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start);

            if (process is null)
                return null;

            // Pi reads standard input when it is not a terminal; it is closed at once so the probe can never wait on it.
            process.StandardInput.Close();

            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(timeout))
            {
                process.Kill(entireProcessTree: true);

                return null;
            }

            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"--thinking\s+<[^>]+>[^\r\n]*?:\s*([A-Za-z0-9_.\- ,]+)", RegexOptions.CultureInvariant)]
    private static partial Regex ThinkingOption();

    /// <summary>How the table writes a context or output size: <c>32768</c>, <c>200K</c>, <c>1.0M</c>.</summary>
    [GeneratedRegex(@"^\d+(\.\d+)?[KM]?$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenCount();
}

/// <summary>
/// Finds the program that runs Pi, without a shell. On Windows Pi is installed as a <c>.cmd</c> shim, which would put every argument through <c>cmd.exe</c> quoting; the shim is read, never run,
/// for the script it starts, and Pi is launched as <c>node &lt;that script&gt;</c> instead. Two shims are understood: npm's, and the one Pi's managed Windows installer writes beside its
/// <c>pi-launcher.js</c>. Anything that cannot be resolved that way is not launched at all.
/// </summary>
internal static partial class PiProgram
{
    private const string Executable = "pi";
    private const string NodeExecutable = "node";
    private const string ManagedLauncher = "pi-launcher.js";

    /// <summary>The executable and its leading arguments, or null (with <paramref name="problem"/>) when Pi cannot be launched directly.</summary>
    public static IReadOnlyList<string>? Resolve(ExecutableLocator locator, out string? problem)
    {
        problem = null;

        if (locator.Find(Executable) is not { } found)
        {
            problem = "'pi' was not found on PATH";

            return null;
        }

        if (!IsCommandScript(found))
            return [found];

        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(found))!;

            if (ScriptOf(File.ReadAllText(found)) is not { } relativeScript)
            {
                problem = $"'{found}' is a command shim in neither supported form (npm's, or the one Pi's managed Windows installer writes), so Pi cannot be launched without a shell";

                return null;
            }

            var script = Path.GetFullPath(Path.Combine(directory, relativeScript));

            if (!File.Exists(script))
            {
                problem = $"the script '{script}' that '{found}' runs does not exist";

                return null;
            }

            var bundledNode = Path.Combine(directory, "node.exe");
            var node = File.Exists(bundledNode) ? bundledNode : locator.Find(NodeExecutable);

            if (node is null)
            {
                problem = "'node' was not found on PATH, and Pi needs it";

                return null;
            }

            // Windows runs a command script through cmd.exe even when it is started directly.
            if (IsCommandScript(node))
            {
                problem = $"'{node}' is a command shim, so Pi cannot be launched without a shell; it needs 'node.exe'";

                return null;
            }

            return [Path.GetFullPath(node), script];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            problem = $"'{found}' could not be read: {e.Message}";

            return null;
        }
    }

    private static bool IsCommandScript(string path)
        => path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    // The script a supported shim starts, relative to the shim's own folder; null for any other shim.
    private static string? ScriptOf(string shim)
    {
        if (ManagedShim().IsMatch(shim))
            return ManagedLauncher;

        return NpmShimScript().Match(shim) is { Success: true } npm ? npm.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar) : null;
    }

    // The WHOLE of the managed installer's shim: echo off, then node running the launcher beside it with the arguments forwarded. Only spacing, blank lines and letter case may differ.
    [GeneratedRegex(@"\A\s*@echo[ \t]+off[ \t]*\r?\n\s*node[ \t]+""%~dp0pi-launcher\.js""[ \t]+%\*\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ManagedShim();

    // The npm shim's last line ends with: "%dp0%\node_modules\<package>\dist\bundle\cli.js" %*
    [GeneratedRegex(@"""%dp0%\\(node_modules\\[^""]+?\.m?js)""\s+%\*", RegexOptions.CultureInvariant)]
    private static partial Regex NpmShimScript();
}
