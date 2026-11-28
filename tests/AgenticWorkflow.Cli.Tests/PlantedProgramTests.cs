using System.Diagnostics;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>The real <c>aw</c>, started in a folder that carries a program named like one it needs: Windows would search that folder first.</summary>
public sealed class PlantedProgramTests
{
    [WindowsFact]
    public async Task A_git_program_in_the_folder_aw_is_started_in_does_not_stand_in_for_git()
    {
        using var harness = new CliHarness(CliHarness.ValidConfig());
        var planted = Directory.CreateDirectory(Path.Combine(harness.Home, "downloaded")).FullName;

        // Any other program will do: started as git, it could not answer what Git answers.
        File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), Path.Combine(planted, "git.exe"));

        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = planted,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in new[] { Path.Combine(AppContext.BaseDirectory, "aw.dll"), "show", "--workspace", harness.Workspace })
            start.ArgumentList.Add(argument);

        start.Environment[CliEnvironment.HomeVariable] = harness.Home;
        start.Environment.Remove("NoDefaultCurrentDirectoryInExePath");   // as a person's own environment has it

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(120));

        Assert.True((await output).Contains("Git repository root, HEAD", StringComparison.Ordinal), await output + await error);
    }
}
