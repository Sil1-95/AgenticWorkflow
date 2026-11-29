using System.Diagnostics;
using System.Text.Json;
using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Controller;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// A project's task list: the tasks whose recorded workspace is that project, however either path is written, filtered before the limit. Without a project the list
/// is every task of the state root, as before.
/// </summary>
public sealed class ProjectTaskListCliTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("aw-projects-").FullName;
    private readonly CliHarness _harness = new(CliHarness.ValidConfig());

    private int _runs;

    public void Dispose()
    {
        _harness.Dispose();

        // a junction is removed as a link, so what it points at is deleted once
        foreach (var directory in Directory.EnumerateDirectories(_root).Where(d => new DirectoryInfo(d).LinkTarget is not null))
            Directory.Delete(directory);

        Directory.Delete(_root, recursive: true);
    }

    private string Project(params string[] segments) => Directory.CreateDirectory(Path.Combine([_root, .. segments])).FullName;

    /// <summary>A run of <paramref name="workspace"/> as far as the listing needs one: its metadata.</summary>
    private string Run(string workspace)
    {
        var id = new TaskId(Guid.NewGuid());
        var created = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(++_runs);
        var settings = ProjectResolver.Resolve(_harness.Workspace, _harness.Workspace).Settings with { Workspace = workspace, Specification = SpecificationLayout.ForTask(id) };
        new RunStore(_harness.Home).Create(id, new RunMetadata(RunMetadata.CurrentVersion, id.ToString(), workspace, created, ProjectConfigLocation.Of(workspace), "0"), settings);

        return id.Value.ToString("D");
    }

    private async Task<string> ListAsync(string? workspace, int limit = 20)
    {
        var listing = await new RunTaskCatalog(_harness.Services(), new RunStore(_harness.Home)).ListAsync(limit, workspace, CancellationToken.None);

        return Listing(listing.Total, [.. listing.Tasks.Select(t => t.TaskId.ToString("D"))]);
    }

    /// <summary>A listing as one value: how many tasks there are in all and the ones listed, in order.</summary>
    private static string Listing(int total, params string[] tasks) => $"{total}: {string.Join(", ", tasks)}";

    [Fact]
    public async Task Each_project_lists_its_own_tasks_and_no_project_lists_them_all()
    {
        var a = Project("a");
        var b = Project("b");
        var first = Run(a);
        var second = Run(b);
        var third = Run(a);

        Assert.Equal(Listing(2, third, first), await ListAsync(a));
        Assert.Equal(Listing(1, second), await ListAsync(b));
        Assert.Equal(Listing(3, third, second, first), await ListAsync(null));
    }

    [Fact]
    public async Task Folders_that_share_a_name_are_different_projects()
    {
        var one = Project("one", "app");
        var two = Project("two", "app");
        var mine = Run(one);
        Run(two);

        Assert.Equal(Listing(1, mine), await ListAsync(one));
    }

    [Fact]
    public async Task A_folder_within_a_project_or_one_whose_path_begins_alike_is_not_that_project()
    {
        var app = Project("app");
        Run(Project("app", "nested"));
        Run(Project("app-two"));

        Assert.Equal(Listing(0), await ListAsync(app));
    }

    [Fact]
    public async Task A_project_is_the_same_however_its_path_is_written()
    {
        var app = Project("Mixed", "App");
        var mine = Run(app);
        var spellings = new List<string> { app + Path.DirectorySeparatorChar, Path.Combine(app, "..", "App") };

        if (OperatingSystem.IsWindows())
            spellings.AddRange([app.ToUpperInvariant(), app.ToLowerInvariant(), app.Replace('\\', '/')]);

        foreach (var spelling in spellings)
            Assert.Equal(Listing(1, mine), await ListAsync(spelling));
    }

    [Fact]
    public async Task A_link_to_a_project_is_that_project()
    {
        var real = Project("real");
        var link = Path.Combine(_root, "link");

        if (OperatingSystem.IsWindows())
        {
            using var process = Process.Start(new ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, real]) { RedirectStandardOutput = true })!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, real);
        }

        var viaReal = Run(real);
        var viaLink = Run(link);

        Assert.Equal(Listing(2, viaLink, viaReal), await ListAsync(link));
        Assert.Equal(Listing(2, viaLink, viaReal), await ListAsync(real));
    }

    [Fact]
    public async Task The_limit_is_of_the_project_s_own_tasks()
    {
        var a = Project("a");
        var b = Project("b");
        var older = Run(a);
        var newer = Run(a);

        for (var i = 0; i < 5; i++)
            Run(b);

        Assert.Equal(Listing(2, newer, older), await ListAsync(a, limit: 2));
        Assert.Equal(Listing(2, newer), await ListAsync(a, limit: 1));
    }

    [Fact]
    public async Task A_project_without_tasks_lists_nothing_and_never_everyone_s()
    {
        Run(Project("busy"));

        Assert.Equal(Listing(0), await ListAsync(Project("quiet")));
        Assert.Equal(Listing(0), await ListAsync(Path.Combine(_root, "gone")));
    }

    [Fact]
    public async Task A_run_that_does_not_say_where_it_belongs_is_only_in_the_list_of_everything()
    {
        var app = Project("app");
        var known = Run(app);
        var unknown = Run(app);
        File.Delete(Path.Combine(new RunStore(_harness.Home).RunDirectory(new TaskId(Guid.Parse(unknown))), RunStore.MetadataFileName));

        Assert.Equal(Listing(1, known), await ListAsync(app));
        Assert.Equal(Listing(2, known, unknown), await ListAsync(null));   // undated, so last
    }

    [Fact]
    public async Task Ctl_tasks_lists_one_project_s_tasks_with_a_path_relative_to_the_caller()
    {
        _harness.Factory.Runtime.Turn = (_, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), CliHarness.Symbol + "\n");

            return Task.FromResult(AgentTurnOutcome.Done);
        };
        await _harness.RunAsync("run", "task");
        var mine = _harness.PrintedRunId().Value.ToString("D");
        var elsewhere = Run(Project("elsewhere"));
        await using var launcher = new InProcessControllerLauncher(_harness);
        _harness.ControllerLauncher = launcher;

        async Task<string[]> TasksAsync(params string[] options)
        {
            var result = await _harness.RunSeparatelyAsync(["ctl", "tasks", .. options]);
            Assert.Equal(0, result.Exit);

            return [.. JsonDocument.Parse(result.Out).RootElement.GetProperty("tasks").EnumerateArray().Select(t => t.GetProperty("taskId").GetString()!)];
        }

        Assert.Equal([mine], await TasksAsync("--workspace", "."));
        Assert.Equal([elsewhere], await TasksAsync("--workspace", Path.Combine(_root, "elsewhere")));
        Assert.Equal(2, (await TasksAsync()).Length);
    }

    [Theory]
    [InlineData("health", "--workspace", ".")]
    [InlineData("tasks", "--workspace", " ")]
    public async Task Only_a_task_list_takes_a_project(params string[] arguments)
        => Assert.Equal(2, await _harness.RunAsync(["ctl", .. arguments]));
}
