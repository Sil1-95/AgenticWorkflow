using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Runtime.Herdr.Tests.Live;

/// <summary>
/// Live check of the task-tab rules against a real herdr-core in an isolated session, with a script standing in for the agent (no model calls). Run with
/// <c>AGENTICWORKFLOW_LIVE_HERDR=1 dotnet test --filter Category=Live</c>.
/// </summary>
[Trait("Category", "Live")]
public sealed class HerdrTaskTabLiveTests : IClassFixture<LiveHerdrFixture>
{
    private static readonly TimeSpan Bounded = TimeSpan.FromSeconds(60);
    private static readonly ProfileId Profile = new("scripted");

    /// <summary>Reports its status the way an agent does (OSC 7501), says what it was given in its environment, and "works" on every line typed into it.</summary>
    private const string Agent = """
        $e = [char]27
        function Report($state) { [Console]::Write("$e]7501;state=${state}:app=aw-live$e\") }
        [Console]::WriteLine("ENV=$env:AW_LIVE_ENV")
        [Console]::WriteLine("BLANKED=[$env:CLAUDECODE]")
        Report "idle"
        while ($null -ne ($line = [Console]::ReadLine())) {
            Report "working"
            Start-Sleep -Milliseconds 700
            [Console]::WriteLine("did: $line")
            Report "done"
        }
        """;

    private readonly LiveHerdrFixture _fixture;

    public HerdrTaskTabLiveTests(LiveHerdrFixture fixture)
    {
        _fixture = fixture;
    }

    [LiveFact]
    public async Task Looking_for_a_tasks_agents_never_starts_a_core()
    {
        var absent = _fixture.Session + "-absent";
        var client = new HcClient(new HcClientOptions { Session = absent, ScrubbedEnvironmentPrefixes = ["CLAUDE"] });

        try
        {
            Assert.Empty(await HerdrTaskTerminals.FindAsync(absent, Guid.NewGuid().ToString(), "hc", Bounded, CancellationToken.None));
            Assert.True(await HerdrTaskTerminals.StopBusyAsync(HerdrTaskTerminals.OwnedName("0a1b2c3d", absent), "hc", Bounded, CancellationToken.None));

            var unreachable = await Assert.ThrowsAsync<HerdrCommandException>(() => client.GetServerStatusAsync());
            Assert.Equal("unavailable", unreachable.Kind);
        }
        finally
        {
            try
            {
                await client.StopServerAsync();
            }
            catch (HerdrException)
            {
                // nothing was started, which is what is expected
            }
        }
    }

    [LiveFact]
    public async Task A_task_tabs_agents_are_labelled_kept_found_and_never_run_twice()
    {
        var workspace = Directory.CreateTempSubdirectory("aw-live-tab-").FullName;
        var script = Path.Combine(workspace, "agent.ps1");
        await File.WriteAllTextAsync(script, Agent);
        var task = Guid.NewGuid().ToString();

        HerdrAgentRuntime NewRuntime() => new(new HerdrAgentRuntimeOptions
        {
            Session = _fixture.Session,
            TaskTab = new HerdrTaskTab("live-space", "live-tab", task),
            TaskTabEnvironment = new Dictionary<string, string> { ["AW_LIVE_ENV"] = "handed-over", ["CLAUDECODE"] = string.Empty },
            Profiles =
            [
                new AgentLaunchProfile(Profile, ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script], "aw-live"),
                new AgentLaunchProfile(Profile, ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script], "aw-live", purpose: AgentSessionPurpose.Review),
            ],
            StartupTimeout = Bounded,
            StopCoreOnDispose = false,
        });

        async Task<IReadOnlyList<HerdrTerminal>> LiveOfTheTaskAsync()
        {
            var listed = await _fixture.Client.ListAsync(includeFinished: false, new Dictionary<string, string> { ["aw_run"] = task });
            var terminals = new List<HerdrTerminal>();

            foreach (var summary in listed)
                terminals.Add(_fixture.Track(await _fixture.Client.GetAsync(summary.Address)));

            return terminals;
        }

        try
        {
            // The Primary starts labelled for the tab, with the handed-over environment, and answers a prompt.
            await using var first = NewRuntime();
            var session = await first.StartSessionAsync(new AgentSessionRequest(Profile, workspace, "live task"));
            var primary = Assert.Single(await LiveOfTheTaskAsync());
            Assert.Equal("live-space", primary.Labels["herdr.space"]);
            Assert.Equal("live-tab", primary.Labels["herdr.tab"]);
            Assert.Equal("primary", primary.Labels["aw_role"]);
            Assert.NotNull(primary.ProcessId);

            var turn = await first.SendTurnAsync(session, "first prompt");
            Assert.Equal(AgentTurnOutcome.Done, await first.WaitForTurnAsync(session, turn, Bounded));
            var output = (await _fixture.Client.ReadAsync(primary.Address)).Text;
            Assert.Contains("ENV=handed-over", output);
            Assert.Contains("BLANKED=[]", output);
            Assert.Contains("did: first prompt", output);

            // At rest it stays when its session is over, and it can be found again from outside the runtime.
            await first.StopSessionAsync(session);
            Assert.Equal(primary.Address, Assert.Single(await LiveOfTheTaskAsync()).Address);
            var found = await HerdrTaskTerminals.FindAsync(_fixture.Session, task, "hc", Bounded, CancellationToken.None);
            Assert.Equal(primary.Address, Assert.Single(found).Terminal);

            // A reviewer gets a terminal of its own beside it.
            var review = await first.StartSessionAsync(new AgentSessionRequest(Profile, workspace, "live review") { Purpose = AgentSessionPurpose.Review });
            Assert.Equal(["primary", "reviewer"], (await LiveOfTheTaskAsync()).Select(t => t.Labels["aw_role"]).Order());
            await first.StopSessionAsync(review);

            // A later runtime (a restarted controller) replaces the resting Primary and leaves the reviewer.
            await using var second = NewRuntime();
            await second.StartSessionAsync(new AgentSessionRequest(Profile, workspace, "live task again"));
            var after = await LiveOfTheTaskAsync();
            Assert.Equal(2, after.Count);
            Assert.DoesNotContain(after, t => t.Address == primary.Address);

            // Ending what a dead controller left behind leaves agents at rest visible.
            var owned = HerdrTaskTerminals.OwnedName(second.Marker, _fixture.Session);
            Assert.True(await HerdrTaskTerminals.StopBusyAsync(owned, "hc", Bounded, CancellationToken.None));
            Assert.Equal(2, (await LiveOfTheTaskAsync()).Count);
        }
        finally
        {
            try
            {
                Directory.Delete(workspace, recursive: true);
            }
            catch (IOException)
            {
                // a terminal that is about to be removed may still hold the folder
            }
        }
    }
}
