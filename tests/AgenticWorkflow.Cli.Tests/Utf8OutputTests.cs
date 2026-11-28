using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// What AgenticWorkflow writes for another program is UTF-8, whatever the console's code page: the real executable, started under a Western OEM code page, is read
/// byte by byte from a pipe, from a file and through the controller, as the cockpit reads it, and what it is sent on standard input is read the same way.
/// </summary>
public sealed class Utf8OutputTests : IDisposable
{
    /// <summary>An arrow, accented French, a euro sign, and characters outside the basic plane (surrogate pairs in .NET).</summary>
    private const string Text = "Étape 1 → vérifiée à côté : « déjà » 5 € 😀 𝔘";

    private const string Objective = "Exposer le symbole → " + Text;
    private const string Reason = "Déjà exposé → " + Text;
    private const string Evidence = "Trouvé dans « src » → " + Text;
    private const string Model = "modèle-évolué→😀";   // no model may be written so; what refuses it has to name it as written

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "aw-utf8-" + Guid.NewGuid().ToString("N")[..8]);

    public Utf8OutputTests() => Directory.CreateDirectory(_scratch);

    public void Dispose() => ControllerTestSupport.Delete(_scratch);

    /// <summary>A run that waits for acceptance, with non-ASCII text everywhere a person or an agent supplies text.</summary>
    private static async Task<(CliHarness Harness, TaskId RunId)> RunWithUnicodeAsync()
    {
        var harness = new CliHarness(CliHarness.ValidConfig());
        File.WriteAllText(Path.Combine(harness.Workspace, "src", "Existing.txt"), CliHarness.Symbol + "\n");
        harness.Factory.Signals = new ScriptedSignals();
        harness.Factory.Signals.NoChangeByTurn[1] = new AgentNoChangeSignal(NoChangeCategory.AlreadySatisfied, Reason, Evidence);

        var exit = await harness.RunAsync("run", Objective);
        Assert.True(exit == 17, $"exit {exit}: {harness.Out} {harness.Error}");

        return (harness, harness.PrintedRunId());
    }

    private static void AssertCarriesEveryText(byte[] bytes)
    {
        Assert.NotEqual(0xEF, bytes[0]);   // no byte order mark

        using var document = JsonDocument.Parse(StrictUtf8.GetString(bytes));
        var strings = Strings(document.RootElement).ToList();

        Assert.Contains(strings, s => s.Contains(Objective, StringComparison.Ordinal));
        Assert.Contains(strings, s => s.Contains(Reason, StringComparison.Ordinal));
        Assert.Contains(strings, s => s.Contains(Evidence, StringComparison.Ordinal));
        Assert.DoesNotContain(strings, s => s.Contains('�'));
    }

    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property => Strings(property.Value)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        _ => [],
    };

    [Fact]
    public void A_redirected_output_is_written_as_UTF8_without_a_byte_order_mark()
    {
        using var stream = new MemoryStream();

        StandardStreams.Utf8Writer(stream).Write(Text);

        Assert.Equal(StrictUtf8.GetBytes(Text), stream.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_redirected_input_is_read_as_UTF8_with_or_without_a_byte_order_mark(bool marked)
    {
        byte[] bytes = marked ? [.. Encoding.UTF8.GetPreamble(), .. StrictUtf8.GetBytes(Text)] : StrictUtf8.GetBytes(Text);

        Assert.Equal(Text, StandardStreams.Utf8Reader(new MemoryStream(bytes)).ReadToEnd());
    }

    [Fact]
    public async Task The_status_document_serializes_every_character()
    {
        var (harness, runId) = await RunWithUnicodeAsync();
        using var _ = harness;
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));

        AssertCarriesEveryText(StrictUtf8.GetBytes(harness.Out.ToString()));
    }

    [Fact]
    public async Task The_real_executable_writes_status_as_UTF8_to_a_pipe_and_to_a_file_under_a_Western_code_page()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var (harness, runId) = await RunWithUnicodeAsync();
        using var _ = harness;

        var piped = UnderCodePage850(harness.Home, $"status {runId} --json");
        AssertCarriesEveryText(piped);

        var file = Path.Combine(_scratch, "status.json");
        Assert.Empty(UnderCodePage850(harness.Home, $"status {runId} --json > \"{file}\""));
        AssertCarriesEveryText(await File.ReadAllBytesAsync(file));

        // The text report is for reading, and it too keeps every character when it is piped.
        var report = StrictUtf8.GetString(UnderCodePage850(harness.Home, $"status {runId}"));
        Assert.Contains(Reason, report);
        Assert.Contains(Evidence, report);
    }

    [Fact]
    public async Task The_project_configuration_names_a_non_ASCII_model_and_folder_exactly()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var folder = Path.Combine(_scratch, "projet-é→😀");
        Directory.CreateDirectory(Path.Combine(folder, ".aw"));
        var profiles = $$"""{ "claude-default": { "harness": "claude-code", "model": "{{Model}}" } }""";
        await File.WriteAllTextAsync(Path.Combine(folder, ".aw", "agenticworkflow.json"), CliHarness.ValidConfig(profiles: profiles), StrictUtf8);

        using var document = JsonDocument.Parse(StrictUtf8.GetString(UnderCodePage850(_scratch, $"project config --workspace \"{folder}\"")));
        var strings = Strings(document.RootElement).ToList();

        Assert.Contains(strings, s => s.Contains(Model, StringComparison.Ordinal));
        Assert.Contains(strings, s => s.Contains(folder, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_controller_hands_the_cockpit_the_same_UTF8_task_and_reads_its_request_as_UTF8()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var (harness, runId) = await RunWithUnicodeAsync();
        using var _ = harness;

        try
        {
            AssertCarriesEveryText(UnderCodePage850(harness.Home, $"ctl task {runId}"));

            // A request on standard input is refused naming the folder it named: it comes back only if it was read, forwarded and printed as it was sent.
            var folder = Path.Combine(_scratch, "projet-é→😀");
            Directory.CreateDirectory(folder);
            var request = ControllerWire.Encode<ControllerRequest>(new StartTaskRequest { Objective = Objective, WorkingDirectory = folder });

            var reply = UnderCodePage850(harness.Home, "ctl send", request);

            using var document = JsonDocument.Parse(StrictUtf8.GetString(reply));
            Assert.Contains(Strings(document.RootElement), s => s.Contains(folder, StringComparison.Ordinal));
        }
        finally
        {
            UnderCodePage850(harness.Home, "ctl stop");
        }
    }

    /// <summary>
    /// The bytes <c>aw</c> writes to standard output when run by a command prompt that has its own hidden console set to code page 850, as an English or French
    /// Windows console is by default. The test's own console, and every other one, is left alone.
    /// </summary>
    private static byte[] UnderCodePage850(string home, string arguments, byte[]? input = null)
    {
        var aw = Path.Combine(AppContext.BaseDirectory, "aw.exe");
        var start = new ProcessStartInfo("cmd.exe")
        {
            Arguments = $"/d /s /c \"chcp 850 >nul && \"{aw}\" {arguments}\"",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        start.Environment[CliEnvironment.HomeVariable] = home;

        using var process = Process.Start(start)!;
        var output = new MemoryStream();
        var copying = process.StandardOutput.BaseStream.CopyToAsync(output);
        var error = process.StandardError.ReadToEndAsync();

        if (input is not null)
            process.StandardInput.BaseStream.Write(input);

        process.StandardInput.Close();

        if (!Task.WhenAll(copying, error).Wait(Patience) || !process.WaitForExit(Patience))
        {
            process.Kill(entireProcessTree: true);

            throw new TimeoutException($"'aw {arguments}' did not end.");
        }

        return output.ToArray();
    }
}
