using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace AgenticWorkflow.Packaging.Tests;

/// <summary>The outcome of running a program: its exit code and everything it printed.</summary>
public sealed record Outcome(int ExitCode, string Output)
{
    public override string ToString() => $"exit {ExitCode}:\n{Output}";
}

/// <summary>
/// The real release, built once for all tests by the real <c>scripts/package.ps1</c> and extracted once into a pristine folder. Tests never install from that folder directly when they
/// change anything: they take a copy (<see cref="CopyPackage"/>).
/// </summary>
public sealed class ReleaseFixture : IDisposable
{
    /// <summary>How long a program may run. Generous on purpose: the longest one is a cold release build.</summary>
    private static readonly TimeSpan RunLimit = TimeSpan.FromMinutes(5);

    /// <summary>How long a program's output may stay open after it exited. It normally closes at once; it stays open only while a process the program left behind holds it.</summary>
    private static readonly TimeSpan OutputLimit = TimeSpan.FromMinutes(1);

    private readonly string _work = Directory.CreateTempSubdirectory("aw-release-").FullName;

    public ReleaseFixture()
    {
        // xunit does not dispose a fixture whose constructor threw, so a failed build cleans up here.
        try
        {
            RepositoryRoot = FindRepositoryRoot();
            Version = ReadVersion(RepositoryRoot);

            OutputDirectory = Path.Combine(_work, "out");
            var build = BuildRelease(OutputDirectory);

            if (build.ExitCode != 0)
                throw new InvalidOperationException($"scripts/package.ps1 failed:\n{build.Output}");

            ZipPath = Path.Combine(OutputDirectory, $"AgenticWorkflow-{Version}-win-x64.zip");
            ExtractedRoot = Path.Combine(_work, "extracted");
            ZipFile.ExtractToDirectory(ZipPath, ExtractedRoot);
            PackageRoot = Directory.GetDirectories(ExtractedRoot).Single();

            FakeAw = Path.Combine(_work, "fake-aw", "aw.exe");
            BuildFakeAw(FakeAw);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public string RepositoryRoot { get; }

    public string Version { get; }

    public string OutputDirectory { get; }

    public string ZipPath { get; }

    public string ExtractedRoot { get; }

    /// <summary>The extracted release, as a person would find it after unzipping. Read only: copy it before changing anything.</summary>
    public string PackageRoot { get; }

    /// <summary>A stand-in for <c>aw.exe</c> that reports version 0.0.1 and answers <c>ctl stop</c> as a controller that supervises two running tasks.</summary>
    public string FakeAw { get; }

    /// <summary>
    /// Runs the real <c>scripts/package.ps1</c>, under the conditions in which a build process it leaves running is sure to be noticed however the tests were started: this
    /// run's output is handed on to build processes (<c>dotnet test</c> asks MSBuild for that; other test runners may not), and the build cannot borrow a node that is
    /// already idle on this machine. Both settings reach only the processes of this build.
    /// </summary>
    public Outcome BuildRelease(string outputDirectory)
        => Run("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(RepositoryRoot, "scripts", "package.ps1"), "-OutputDirectory", outputDirectory], new Dictionary<string, string?>
        {
            ["MSBUILDENSURESTDOUTFORTASKPROCESSES"] = "1",
            ["MSBUILDNODEHANDSHAKESALT"] = Guid.NewGuid().ToString("N"),
        });

    public string CopyPackage(string destinationParent)
    {
        var target = Path.Combine(destinationParent, Path.GetFileName(PackageRoot));
        CopyDirectory(PackageRoot, target);

        return target;
    }

    public static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);

        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));

        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)), overwrite: true);
    }

    public void Dispose()
    {
        // The per-test keys are gone by now; the shared parent is removed too when nothing else is using it.
        using (var parent = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\AgenticWorkflowTests"))
        {
            if (parent is { SubKeyCount: 0, ValueCount: 0 })
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\AgenticWorkflowTests", throwOnMissingSubKey: false);
        }

        try
        {
            Directory.Delete(_work, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Runs a program without a shell; the environment is the test process's, minus the variables that would point at the real machine's state, plus what the caller sets.
    /// Never waits without a bound: a program that does not exit, or that leaves a process holding its output, ends in a <see cref="TimeoutException"/> saying which and what
    /// it had printed.
    /// </summary>
    public static Outcome Run(string program, IEnumerable<string> arguments, IReadOnlyDictionary<string, string?>? environment = null, string? workingDirectory = null,
        TimeSpan? runLimit = null, TimeSpan? outputLimit = null)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (workingDirectory is not null)
            start.WorkingDirectory = workingDirectory;

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        start.Environment.Remove("HERDR_APP_HOME");
        start.Environment.Remove("AGENTICWORKFLOW_HOME");

        foreach (var (name, value) in environment ?? new Dictionary<string, string?>())
        {
            if (value is null)
                start.Environment.Remove(name);
            else
                start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        process.StandardInput.Close();

        var output = new StringBuilder();
        var error = new StringBuilder();
        var drained = Task.WhenAll(CopyAsync(process.StandardOutput, output), CopyAsync(process.StandardError, error));
        var exitWait = runLimit ?? RunLimit;
        var outputWait = outputLimit ?? OutputLimit;

        if (!process.WaitForExit(exitWait))
        {
            process.Kill(entireProcessTree: true);
            throw Stalled($"did not exit within {exitWait}");
        }

        // WaitForExit with a limit waits for the process only; the output ends when the last process holding it is gone.
        if (!drained.Wait(outputWait))
            throw Stalled($"exited with code {process.ExitCode}, but its output was still open {outputWait} later: a process it started is still running and holds it (a reusable MSBuild node or a build server, for example)");

        return new Outcome(process.ExitCode, Text(output) + Text(error));

        TimeoutException Stalled(string what)
            => new($"{program} {what}.\nArguments: {string.Join(' ', start.ArgumentList)}\nOutput so far:\n{Text(output)}{Text(error)}");
    }

    private static async Task CopyAsync(StreamReader source, StringBuilder target)
    {
        var buffer = new char[4096];
        int read;

        while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            lock (target)
                target.Append(buffer, 0, read);
        }
    }

    private static string Text(StringBuilder captured)
    {
        lock (captured)
            return captured.ToString();
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AgenticWorkflow.sln")))
                return directory.FullName;
        }

        throw new InvalidOperationException("The repository root (AgenticWorkflow.sln) was not found above the test output.");
    }

    private static string ReadVersion(string repositoryRoot)
        => XDocument.Load(Path.Combine(repositoryRoot, "Directory.Build.props")).Descendants("Version").Single().Value;

    private static void BuildFakeAw(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        const string source = """
            using System;
            public static class Fake
            {
                public static int Main(string[] args)
                {
                    var line = string.Join(" ", args);
                    if (line == "--version") { Console.WriteLine("aw 0.0.1"); return 0; }
                    if (line == "ctl stop") { Console.WriteLine("{ \"kind\": \"shutdown\", \"accepted\": false, \"activeRuns\": 2 }"); return 0; }
                    return 1;
                }
            }
            """;

        var script = Path.Combine(Path.GetDirectoryName(path)!, "build.ps1");
        File.WriteAllText(script, $"$ErrorActionPreference='Stop'\nAdd-Type -TypeDefinition @'\n{source}\n'@ -OutputType ConsoleApplication -OutputAssembly '{path}'\n");

        var build = Run("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script]);

        if (build.ExitCode != 0 || !File.Exists(path))
            throw new InvalidOperationException($"The stand-in aw.exe could not be built:\n{build.Output}");
    }
}

/// <summary>One release build shared by every test class, and the classes run one after another: they all install into isolated roots, but they share the build and the machine's single registry.</summary>
[CollectionDefinition(Name)]
public sealed class ReleaseCollection : ICollectionFixture<ReleaseFixture>
{
    public const string Name = "Release";
}
