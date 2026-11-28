using System.Diagnostics;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Execution.Local.Tests;

/// <summary>What runs is what was named: a repository's files and settings put no program of their own in the way of a check, or of observing the repository.</summary>
public sealed class RepositoryProgramTests : IDisposable
{
    private readonly TempRepo _repo = TempRepo.Create();
    private readonly string _outside = Directory.CreateTempSubdirectory("aw-outside-").FullName;

    public void Dispose()
    {
        _repo.Dispose();
        Directory.Delete(_outside, recursive: true);
    }

    private static string Forward(string path) => path.Replace('\\', '/');

    [Theory]
    [InlineData("git")]
    [InlineData("flutter.bat")]
    public void A_program_named_without_a_folder_is_searched_for_as_usual(string executable)
        => Assert.Equal(executable, LocalVerificationRunner.ResolveExecutable(executable, _outside));

    [Theory]
    [InlineData("tools/check.exe")]
    [InlineData("./check")]
    public void A_relative_path_means_a_program_of_the_folder_the_check_runs_in(string executable)
        => Assert.Equal(Path.GetFullPath(executable, _outside), LocalVerificationRunner.ResolveExecutable(executable, _outside));

    [Fact]
    public void A_full_path_is_left_as_it_is()
    {
        var full = Path.Combine(_outside, "check.exe");

        Assert.Equal(full, LocalVerificationRunner.ResolveExecutable(full, _repo.Root));
    }

    [Theory]
    [InlineData("tools/probe.cmd")]
    [InlineData(@"tools\probe.cmd")]
    public async Task A_check_runs_the_workspace_s_script_whatever_folder_this_process_is_in(string executable)
    {
        if (!OperatingSystem.IsWindows())
            return;

        _repo.Write("tools/probe.cmd", "@echo off\r\necho workspace-program\r\n");
        var check = new VerificationCheckSpec(new VerificationCheckId("probe"), "probe", executable, [], TimeSpan.FromSeconds(30));

        var result = await new LocalVerificationRunner().RunAsync(_repo.Root, check);

        Assert.Null(result.StartError);
        Assert.Contains("workspace-program", result.StdOutTail);
    }

    [Fact]
    public void A_check_gets_the_search_setting_this_process_was_started_with()
    {
        var inherited = Environment.GetEnvironmentVariable(ProgramSearch.Variable);

        ProgramSearch.ExcludeCurrentDirectory();

        Assert.NotNull(Environment.GetEnvironmentVariable(ProgramSearch.Variable));
        Assert.Equal(inherited, LocalVerificationRunner.Environment()[ProgramSearch.Variable]);
    }

    [Fact]
    public async Task Observing_a_repository_starts_no_file_system_monitor_it_names()
    {
        var marker = Path.Combine(_outside, "monitor-ran.txt");
        var monitor = Path.Combine(_outside, "monitor.sh");
        File.WriteAllText(monitor, $"#!/bin/sh\n: > '{Forward(marker)}'\n");

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(monitor, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        _repo.Git("config", "core.fsmonitor", Forward(monitor));

        // Git itself does start it, so its absence below means something.
        _repo.Git("status", "--porcelain");
        Assert.True(File.Exists(marker));
        File.Delete(marker);

        _repo.Write("src/Greeting.cs", "changed");
        await new GitImplementationStateProvider().CaptureAsync(_repo.Root);

        Assert.False(File.Exists(marker));
    }
}
