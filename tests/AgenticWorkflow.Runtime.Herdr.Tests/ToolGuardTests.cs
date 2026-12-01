using System.Text.Json;
using AgenticWorkflow.Application.Evidence;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

namespace AgenticWorkflow.Runtime.Herdr.Tests;

/// <summary>
/// The harness side of "the contract comes first", of "an agent never runs the workflow's own command line or a prohibited command" and of the explicit no-change conclusion, offline:
/// what the pre-tool guard lets through and what it refuses before it runs, the lock itself, the settings that make the harness ask, and the
/// <c>report_no_change</c> tool and its record. No Claude, no Herdr, no model.
/// </summary>
public sealed class ToolGuardTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aw-guard-tests-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _workspace;
    private readonly string _hookExe;

    private static readonly VerificationCheckSpec Tests = new(new Core.Verification.VerificationCheckId("tests"), "tests pass", "dotnet", ["test"], TimeSpan.FromMinutes(1));

    public ToolGuardTests()
    {
        _workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(_workspace);
        _hookExe = Path.Combine(_root, "hook.exe");
        File.WriteAllText(_hookExe, string.Empty);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ClaudeEvidenceChannel Channel(bool guard = true, bool noChange = true, bool proveRequest = true)
        => ClaudeEvidenceChannel.TryCreate(
               new ClaudeEvidenceOptions { HookExecutable = _hookExe, EvidenceRoot = Path.Combine(_root, "evidence"), OfferNoChange = noChange, OfferProveRequest = proveRequest, Guarded = guard },
               _workspace,
               [Tests],
               sessionId: null,
               new ChannelOffers(ProveRequest: proveRequest, NoChange: noChange, Guard: guard),
               out var failure)
           ?? throw new InvalidOperationException(failure);

    private string Ask(ClaudeEvidenceChannel channel, string tool, object? input = null, string? cwd = null)
        => AskRaw(channel, JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["session_id"] = channel.SessionId,
            ["hook_event_name"] = "PreToolUse",
            ["tool_name"] = tool,
            ["tool_input"] = input ?? new { },
            ["cwd"] = cwd ?? _workspace,
        }));

    private static string AskRaw(ClaudeEvidenceChannel channel, string payload) => AskAt(channel.Directory, payload);

    private static string AskAt(string directory, string payload, IReadOnlyList<string>? alsoProhibited = null)
    {
        var output = new StringWriter();
        Assert.Equal(0, ToolGuardHook.RunAsync(directory, new StringReader(payload), output, alsoProhibited).GetAwaiter().GetResult());
        return output.ToString().Trim();
    }

    private static string ReasonOf(string answer)
    {
        using var document = JsonDocument.Parse(answer);
        var decision = document.RootElement.GetProperty("hookSpecificOutput");

        Assert.Equal("PreToolUse", decision.GetProperty("hookEventName").GetString());
        Assert.Equal("deny", decision.GetProperty("permissionDecision").GetString());

        return decision.GetProperty("permissionDecisionReason").GetString()!;
    }

    private static void AssertRefused(string answer) => Assert.Contains("request_prove", ReasonOf(answer));

    private static void AssertRefusedAsAPersonsOperation(string answer)
    {
        var reason = ReasonOf(answer);

        Assert.Contains("a person's", reason);
        Assert.Contains("Use your AgenticWorkflow tools", reason);
    }

    // ---- the lock ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Write")]
    [InlineData("Edit")]
    [InlineData("MultiEdit")]
    [InlineData("NotebookEdit")]
    [InlineData("Task")]
    [InlineData("Agent")]
    [InlineData("write")]
    [InlineData("edit")]
    [InlineData("mcp__other__write_file")]
    [InlineData("SomeToolOfTomorrow")]
    public void A_locked_session_is_refused_every_tool_that_is_not_known_to_change_nothing(string tool)
    {
        using var channel = Channel();
        channel.SetWriteAuthority(WriteAuthority.None);

        AssertRefused(Ask(channel, tool, new { file_path = Path.Combine(_workspace, "a.cs"), content = "x" }));
    }

    [Theory]
    [InlineData("Read")]
    [InlineData("Glob")]
    [InlineData("Grep")]
    [InlineData("read")]
    [InlineData("grep")]
    [InlineData("find")]
    [InlineData("ls")]
    [InlineData("mcp__aw__request_prove")]
    [InlineData("mcp__aw__ask_human")]
    public void A_locked_session_may_read_search_and_use_the_workflow_tools_and_the_hook_grants_nothing(string tool)
    {
        using var channel = Channel();
        channel.SetWriteAuthority(WriteAuthority.None);

        // nothing printed: the call goes on to the harness's ordinary permission handling, which this hook never overrides
        Assert.Empty(Ask(channel, tool));
    }

    [Fact]
    public void Without_the_lock_nothing_is_refused_and_unlocking_restores_that()
    {
        using var channel = Channel();

        Assert.Empty(Ask(channel, "Write"));

        channel.SetWriteAuthority(WriteAuthority.None);
        AssertRefused(Ask(channel, "Write"));

        channel.SetWriteAuthority(WriteAuthority.Implementation);
        Assert.Empty(Ask(channel, "Write"));
        Assert.Empty(Ask(channel, "Bash", new { command = "rm -rf src" }));
    }

    [Fact]
    public void The_lock_lives_in_the_session_channel_outside_the_workspace()
    {
        using var channel = Channel();

        channel.SetWriteAuthority(WriteAuthority.None);

        Assert.Single(Directory.EnumerateFiles(channel.Directory, "implementation.lock"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_workspace));
    }

    [Theory]
    [InlineData("Bash", "git status")]
    [InlineData("Bash", "git diff -- src/Greeting.cs")]
    [InlineData("PowerShell", "Get-Content src/Greeting.cs")]
    [InlineData("bash", "rg -n GetMeal src")]
    [InlineData("Bash", "dotnet test")]
    public void A_locked_session_may_inspect_with_one_plain_command_or_run_a_configured_check(string tool, string command)
    {
        using var channel = Channel();
        channel.SetWriteAuthority(WriteAuthority.None);

        Assert.Empty(Ask(channel, tool, new { command }));
    }

    [Theory]
    [InlineData("Bash", "rm -rf src")]
    [InlineData("Bash", "echo x > src/Greeting.cs")]
    [InlineData("Bash", "ls && rm -rf src")]
    [InlineData("Bash", "pwd; touch a")]
    [InlineData("Bash", "cat a | tee b")]
    [InlineData("Bash", "cat $(touch a)")]
    [InlineData("Bash", "ls\ntouch a")]
    [InlineData("Bash", "rg --pre ./run.sh x")]
    [InlineData("Bash", "dotnet build")]
    [InlineData("Bash", "dotnet test --logger trx")]
    [InlineData("PowerShell", "Set-Content a x")]
    [InlineData("PowerShell", "Remove-Item src -Recurse")]
    [InlineData("Bash", "sed -i s/a/b/ src/Greeting.cs")]
    [InlineData("Bash", "")]
    public void A_locked_session_is_refused_any_command_that_is_not_recognised_as_harmless(string tool, string command)
    {
        using var channel = Channel();
        channel.SetWriteAuthority(WriteAuthority.None);

        AssertRefused(Ask(channel, tool, new { command }));
    }

    [Fact]
    public void A_configured_check_is_allowed_only_in_its_own_directory()
    {
        using var channel = Channel();
        channel.SetWriteAuthority(WriteAuthority.None);

        AssertRefused(Ask(channel, "Bash", new { command = "dotnet test" }, cwd: _root));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"tool_name\":7}")]
    [InlineData("{\"tool_name\":\"Bash\"}")]
    [InlineData("{\"tool_name\":\"Bash\",\"tool_input\":{\"command\":7}}")]
    public void Whatever_cannot_be_judged_while_locked_is_refused(string payload)
    {
        using var channel = Channel();
        channel.SetWriteAuthority(WriteAuthority.None);

        AssertRefused(AskRaw(channel, payload));
    }

    [Fact]
    public void A_locked_shell_command_whose_channel_configuration_is_unreadable_is_refused()
    {
        using var channel = Channel();
        channel.SetWriteAuthority(WriteAuthority.None);
        File.WriteAllText(Path.Combine(channel.Directory, ClaudeEvidenceFormat.ConfigFile), "{ broken");

        AssertRefused(Ask(channel, "Bash", new { command = "git status" }));
    }

    [Fact]
    public void A_guarded_session_asks_before_every_tool_and_an_unguarded_one_before_the_shell_only()
    {
        using var guarded = Channel();
        using var settings = JsonDocument.Parse(File.ReadAllText(guarded.SettingsPath));
        var hook = Assert.Single(settings.RootElement.GetProperty("hooks").GetProperty("PreToolUse").EnumerateArray());

        Assert.False(hook.TryGetProperty("matcher", out _));
        Assert.True(guarded.IsGuarded);

        using var plain = Channel(guard: false);
        using var other = JsonDocument.Parse(File.ReadAllText(plain.SettingsPath));
        var asked = Assert.Single(other.RootElement.GetProperty("hooks").GetProperty("PreToolUse").EnumerateArray());

        Assert.Equal("Bash|PowerShell|Monitor", asked.GetProperty("matcher").GetString());
        Assert.False(plain.IsGuarded);
        Assert.ThrowsAny<Exception>(() => plain.SetWriteAuthority(WriteAuthority.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_guard_that_fails_to_answer_refuses_the_tool_and_every_session_the_workflow_depends_on_marks_its_start(bool guard)
    {
        using var channel = Channel(guard);
        using var settings = JsonDocument.Parse(File.ReadAllText(channel.SettingsPath));
        var hooks = settings.RootElement.GetProperty("hooks");
        var before = hooks.GetProperty("PreToolUse")[0].GetProperty("hooks")[0];

        Assert.EndsWith(" --guard", before.GetProperty("command").GetString(), StringComparison.Ordinal);
        Assert.Equal("block", before.GetProperty("onFailure").GetString());
        Assert.Equal(60, before.GetProperty("timeout").GetInt32());
        Assert.EndsWith(" --started", hooks.GetProperty("SessionStart")[0].GetProperty("hooks")[0].GetProperty("command").GetString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(channel.Directory, HooksStartedHook.MarkerFile)));

        Assert.Equal(0, HooksStartedHook.Run(channel.Directory));

        Assert.True(File.Exists(Path.Combine(channel.Directory, HooksStartedHook.MarkerFile)));
    }

    // ---- the workflow's own command line ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("aw")]
    [InlineData("aw accept 1 --gate 2")]
    [InlineData("aw a-command-added-later")]
    [InlineData("AW accept 1")]
    [InlineData("aw.exe accept 1")]
    [InlineData("Aw.EXE ctl send --request-file C:/r.json")]
    [InlineData("aw.cmd accept 1")]
    [InlineData("./bin/aw accept 1")]
    [InlineData("C:/Users/someone/AppData/Local/Programs/AgenticWorkflow/bin/aw.exe accept 1")]
    [InlineData(@"C:\tools\aw.exe accept 1")]
    [InlineData("\"C:/Program Files/AgenticWorkflow/aw.exe\" accept 1")]
    [InlineData("a\"w\" accept 1")]
    [InlineData("FOO=1 aw accept 1")]
    [InlineData("env FOO=1 aw accept 1")]
    [InlineData("timeout --preserve-status 5s aw accept 1")]
    [InlineData("nohup aw accept 1 &")]
    [InlineData("xargs aw abort")]
    [InlineData("cd src && aw accept 1")]
    [InlineData("git status; aw accept 1")]
    [InlineData("echo 1 | aw ctl send")]
    [InlineData("echo $(aw accept 1)")]
    [InlineData("echo \"result: $(aw accept 1)\"")]
    [InlineData("echo `aw accept 1`")]
    [InlineData("if true; then aw accept 1; fi")]
    [InlineData("cmd /c aw accept 1")]
    [InlineData("cmd.exe /C \"aw accept 1\"")]
    [InlineData("cmd //c aw accept 1")]
    [InlineData("cmd /d /s /c \"aw.exe accept 1\"")]
    [InlineData("cmd /c\"aw accept 1\"")]
    [InlineData("cmd /c cd x ^& aw accept 1")]
    [InlineData("& aw accept 1")]
    [InlineData(@"& 'C:\Program Files\AgenticWorkflow\bin\aw.exe' accept 1")]
    [InlineData("& \"$env:LOCALAPPDATA\\Programs\\AgenticWorkflow\\bin\\aw.exe\" accept 1")]
    [InlineData(". aw accept 1")]
    [InlineData("Start-Process aw -ArgumentList 'accept','1'")]
    [InlineData("Start-Process -FilePath \"C:\\x\\aw.exe\" -ArgumentList accept")]
    [InlineData("Start-Process -NoNewWindow -Wait aw.exe accept")]
    [InlineData("Start-Process cmd -ArgumentList '/c aw accept 1'")]
    [InlineData("Start-Process powershell -ArgumentList '-Command','aw accept 1'")]
    [InlineData("saps aw")]
    [InlineData("start \"\" aw accept 1")]
    [InlineData("powershell -Command \"aw accept 1\"")]
    [InlineData("powershell.exe -NoProfile -ExecutionPolicy Bypass -c \"& 'C:/x/aw.exe' accept 1\"")]
    [InlineData("powershell -NoProfile -Command aw accept 1")]
    [InlineData("powershell \"aw accept 1\"")]
    [InlineData("pwsh -c 'aw accept 1'")]
    [InlineData("pwsh -Command \"Set-Location x; aw accept 1\"")]
    [InlineData("pwsh -Command { aw accept 1 }")]
    [InlineData("bash -c \"aw accept 1\"")]
    [InlineData("bash -lc 'cd x && aw accept 1'")]
    [InlineData("sh -c 'aw accept 1'")]
    [InlineData("bash -c \"powershell -Command 'aw accept 1'\"")]
    [InlineData("wsl aw accept 1")]
    [InlineData("Invoke-Expression 'aw accept 1'")]
    [InlineData("iex \"aw accept 1\"")]
    [InlineData("Invoke-Command -ScriptBlock { aw accept 1 }")]
    [InlineData("eval 'aw accept 1'")]
    [InlineData("dotnet C:/x/aw.dll accept 1")]
    [InlineData("dotnet exec \"C:/Program Files/AgenticWorkflow/bin/aw.dll\" accept 1")]
    public void No_session_may_run_the_workflow_s_own_command_line_in_any_ordinary_form(string command)
    {
        using var channel = Channel(guard: false);

        Assert.All(["Bash", "PowerShell", "Monitor", "bash", "powershell"], tool => AssertRefusedAsAPersonsOperation(Ask(channel, tool, new { command })));

        // A locked session is told the same, not about its lock: unlocking would not allow it.
        using var locked = Channel();
        locked.SetWriteAuthority(WriteAuthority.None);
        AssertRefusedAsAPersonsOperation(Ask(locked, "Bash", new { command }));
    }

    [Theory]
    [InlineData("git grep -n aw")]
    [InlineData("grep -n \"aw accept\" README.md")]
    [InlineData("grep -rn 'x; aw accept' docs")]
    [InlineData("echo 'aw accept is only text here'")]
    [InlineData("git grep -n \"aw: fix aw accept\"")]
    [InlineData("cat docs/aw.md")]
    [InlineData("cat .aw/agenticworkflow.json")]
    [InlineData("ls .aw")]
    [InlineData("cd aw")]
    [InlineData("awk '{print $1}' a.txt")]
    [InlineData("raw --help")]
    [InlineData("which aw")]
    [InlineData("Get-Command aw")]
    [InlineData("dotnet test tests/aw.Tests")]
    [InlineData("dotnet run --project tools/aw")]
    [InlineData("dotnet build src/Aw/Aw.csproj")]
    [InlineData("make aw")]
    [InlineData("cmd /c dir aw")]
    [InlineData("powershell -Command \"Get-Content aw.txt\"")]
    [InlineData("powershell -File build.ps1 aw")]
    [InlineData("bash -c 'ls aw'")]
    [InlineData("bash build.sh aw")]
    [InlineData("Start-Process notepad README.md")]
    [InlineData("timeout 30 dotnet test")]
    public void A_command_that_only_mentions_the_name_runs_as_usual(string command)
    {
        using var channel = Channel(guard: false);

        Assert.All(["Bash", "PowerShell", "bash", "powershell"], tool => Assert.Empty(Ask(channel, tool, new { command })));
    }

    [Fact]
    public void The_command_line_stays_refused_for_an_agent_left_at_rest_whose_channel_is_gone()
    {
        var gone = Path.Combine(_root, "disposed-channel");
        var call = JsonSerializer.Serialize(new { tool_name = "Bash", tool_input = new { command = "aw accept 1" } });
        var harmless = JsonSerializer.Serialize(new { tool_name = "Bash", tool_input = new { command = "git status" } });

        AssertRefusedAsAPersonsOperation(AskAt(gone, call));
        Assert.Empty(AskAt(gone, harmless));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void A_call_that_cannot_be_read_is_refused_even_without_a_lock(string payload)
    {
        using var channel = Channel(guard: false);

        Assert.Contains("could not be checked", ReasonOf(AskRaw(channel, payload)));
    }

    [Fact]
    public void A_locked_session_is_refused_a_monitor_even_for_a_harmless_command_because_it_runs_on()
    {
        using var channel = Channel();
        channel.SetWriteAuthority(WriteAuthority.None);

        AssertRefused(Ask(channel, "Monitor", new { command = "git status" }));
    }

    // ---- the prohibited commands --------------------------------------------------------------------------------------------------

    private static void AssertProhibited(string answer, string operation)
    {
        var reason = ReasonOf(answer);

        Assert.Contains($"'{operation}' is not allowed in an AgenticWorkflow-managed agent session", reason);
        Assert.DoesNotContain("request_prove", reason);       // unlocking would not allow it
        Assert.DoesNotContain("a person", reason);            // and it is not something to ask a person for
    }

    [Theory]
    [InlineData("git push", "git push")]
    [InlineData("git add -A", "git add")]
    [InlineData("git commit -am x", "git commit")]
    [InlineData("git checkout -- .", "git checkout")]
    [InlineData("GIT.EXE Push", "git push")]
    [InlineData("\"C:/Program Files/Git/cmd/git.exe\" push", "git push")]
    [InlineData("./tools/git fetch", "git fetch")]
    [InlineData("FOO=1 git reset --hard", "git reset")]
    [InlineData("sudo git push", "git push")]
    [InlineData("timeout 30 git fetch", "git fetch")]
    [InlineData("cd src && git push", "git push")]
    [InlineData("git status; git remote add o x", "git remote")]
    [InlineData("(git stash)", "git stash")]
    [InlineData("echo \"$(git config user.name x)\"", "git config")]
    [InlineData("cmd /c git commit -m x", "git commit")]
    [InlineData("cmd.exe /d /c \"git push\"", "git push")]
    [InlineData("powershell -Command \"git reset --hard\"", "git reset")]
    [InlineData("powershell -NoProfile -Command git push", "git push")]
    [InlineData("pwsh -Command \"git checkout main\"", "git checkout")]
    [InlineData("pwsh -c 'git switch main'", "git switch")]
    [InlineData("bash -c \"git push\"", "git push")]
    [InlineData("sh -c 'cd x && git rebase main'", "git rebase")]
    [InlineData("bash -lc 'git merge x'", "git merge")]
    [InlineData("wsl git pull", "git pull")]
    [InlineData("wsl -d Ubuntu git push", "git push")]
    [InlineData("wsl -e git clone x", "git clone")]
    [InlineData("Start-Process git -ArgumentList 'push'", "git push")]
    [InlineData("Start-Process -FilePath git -ArgumentList 'push','origin'", "git push")]
    [InlineData("Start-Process -ArgumentList 'push' -FilePath git", "git push")]
    [InlineData("Start-Process -NoNewWindow -Wait git push", "git push")]
    [InlineData("Start-Process cmd -ArgumentList '/c git push'", "git push")]
    [InlineData("start \"\" git push", "git push")]
    [InlineData("& 'C:/x/git.exe' push", "git push")]
    [InlineData("iex 'git push'", "git push")]
    [InlineData("Invoke-Expression \"git branch -D x\"", "git branch")]
    [InlineData("Invoke-Command -ScriptBlock { git restore . }", "git restore")]
    [InlineData("eval 'git clean -fdx'", "git clean")]
    [InlineData("curl http://example.invalid", "curl")]
    [InlineData("curl.exe -s http://example.invalid", "curl")]
    [InlineData("echo hi | wget http://example.invalid", "wget")]
    [InlineData("cmd /c curl http://example.invalid", "curl")]
    [InlineData("powershell -Command \"curl http://example.invalid\"", "curl")]
    [InlineData("bash -c 'wget http://example.invalid'", "wget")]
    [InlineData("dotnet nuget push x.nupkg", "dotnet nuget")]
    [InlineData("dotnet publish", "dotnet publish")]
    [InlineData("cmd /c dotnet pack", "dotnet pack")]
    [InlineData("pwsh -Command \"dotnet publish -c Release\"", "dotnet publish")]
    [InlineData("bash -c \"dotnet nuget add source x\"", "dotnet nuget")]
    [InlineData("Invoke-WebRequest http://example.invalid", "Invoke-WebRequest")]
    [InlineData("iwr http://example.invalid -OutFile a", "iwr")]
    [InlineData("powershell -Command \"Invoke-RestMethod http://example.invalid\"", "Invoke-RestMethod")]
    [InlineData("irm http://example.invalid", "irm")]
    public void A_prohibited_command_is_refused_in_every_ordinary_shell_form_locked_or_not(string command, string operation)
    {
        using var channel = Channel(guard: false);

        Assert.All(["Bash", "PowerShell", "Monitor", "bash", "powershell"], tool => AssertProhibited(Ask(channel, tool, new { command }), operation));

        using var locked = Channel();
        locked.SetWriteAuthority(WriteAuthority.None);
        AssertProhibited(Ask(locked, "PowerShell", new { command }), operation);
    }

    [Theory]
    [InlineData("git diff -- commit.txt")]
    [InlineData("git show HEAD:push")]
    [InlineData("git grep -n push")]
    [InlineData("git grep -n \"git commit\"")]
    [InlineData("dotnet build -c Release")]
    [InlineData("dotnet test")]
    [InlineData("dotnet --info")]
    [InlineData("echo 'git commit is only text here'")]
    [InlineData("grep -rn \"git push\" docs")]
    [InlineData("Write-Output \"run git push later\"")]
    [InlineData("powershell -Command \"Write-Output 'git push'\"")]
    [InlineData("bash -c \"echo git push\"")]
    [InlineData("Select-String -Pattern 'git push' -Path notes.txt")]
    [InlineData("cat curl.txt")]
    [InlineData("ls publish")]
    public void Git_inspection_ordinary_work_and_text_that_mentions_a_prohibited_command_run_as_usual(string command)
    {
        using var channel = Channel(guard: false);

        Assert.All(["Bash", "PowerShell", "bash", "powershell"], tool => Assert.Empty(Ask(channel, tool, new { command })));
    }

    [Theory]
    [InlineData("flutter pub get")]
    [InlineData("cmd /c flutter --verbose pub add x")]
    [InlineData("powershell -Command \"dart pub get\"")]
    public void What_a_session_is_launched_refusing_besides_is_refused_the_same_way(string command)
    {
        var call = JsonSerializer.Serialize(new { tool_name = "PowerShell", tool_input = new { command } });
        var gone = Path.Combine(_root, "disposed-channel");

        Assert.Contains("is not allowed in an AgenticWorkflow-managed agent session", ReasonOf(AskAt(gone, call, ["flutter pub", "dart pub"])));
        Assert.Empty(AskAt(gone, call));
    }

    [Fact]
    public void The_workflow_s_own_command_line_is_named_first_when_a_line_also_runs_a_prohibited_command()
    {
        using var channel = Channel(guard: false);

        AssertRefusedAsAPersonsOperation(Ask(channel, "Bash", new { command = "git push && aw accept 1" }));
    }

    [Fact]
    public void A_prohibited_command_stays_refused_for_an_agent_left_at_rest_whose_channel_is_gone()
        => AssertProhibited(AskAt(Path.Combine(_root, "disposed-channel"), JsonSerializer.Serialize(new { tool_name = "Bash", tool_input = new { command = "git push" } })), "git push");

    [Fact]
    public void The_guard_hook_is_told_what_the_session_refuses_besides_on_its_command_line()
    {
        var options = new ClaudeEvidenceOptions { HookExecutable = _hookExe, EvidenceRoot = Path.Combine(_root, "evidence"), OfferReview = true };
        using var channel = ClaudeEvidenceChannel.TryCreate(options, _workspace, [], sessionId: null, new ChannelOffers(Review: true) { AlsoProhibited = ["flutter pub", "dart pub"] }, out var failure)
            ?? throw new InvalidOperationException(failure);
        using var settings = JsonDocument.Parse(File.ReadAllText(channel.SettingsPath));

        var command = settings.RootElement.GetProperty("hooks").GetProperty("PreToolUse")[0].GetProperty("hooks")[0].GetProperty("command").GetString();

        Assert.EndsWith(" --guard \"flutter pub\" \"dart pub\"", command, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("flutter pub\" && echo \"")]
    [InlineData("flutter $(pub)")]
    public void Nothing_but_plain_words_is_ever_put_on_the_guard_s_command_line(string prohibited)
    {
        var options = new ClaudeEvidenceOptions { HookExecutable = _hookExe, EvidenceRoot = Path.Combine(_root, "evidence"), OfferReview = true };

        Assert.Null(ClaudeEvidenceChannel.TryCreate(options, _workspace, [], sessionId: null, new ChannelOffers(Review: true) { AlsoProhibited = [prohibited] }, out var failure));
        Assert.Contains("plain words", failure);
    }

    // ---- Git: the supported inspection forms, and everything else of Git ------------------------------------------------------------

    [Theory]
    [InlineData("git status")]
    [InlineData("git status --short")]
    [InlineData("git status --porcelain")]
    [InlineData("git diff")]
    [InlineData("git diff --stat")]
    [InlineData("git diff --name-only HEAD~1 -- src")]
    [InlineData("git diff --cached --check")]
    [InlineData("git log")]
    [InlineData("git log -n 5")]
    [InlineData("git log --oneline -20 -- src")]
    [InlineData("git show")]
    [InlineData("git show --stat HEAD")]
    [InlineData("git show HEAD:a.txt")]
    [InlineData("git grep Foo")]
    [InlineData("git grep -n Foo")]
    [InlineData("git grep -n -i \"two words\" -- src")]
    [InlineData("git ls-files")]
    [InlineData("git ls-files --others --exclude-standard")]
    [InlineData("git rev-parse HEAD")]
    [InlineData("git rev-parse --abbrev-ref HEAD")]
    [InlineData("git blame a.txt")]
    public void A_supported_git_inspection_runs_in_every_shell_and_in_a_locked_session(string command)
    {
        using var channel = Channel(guard: false);

        Assert.All(["Bash", "PowerShell", "Monitor", "bash", "powershell"], tool => Assert.Empty(Ask(channel, tool, new { command })));

        using var locked = Channel();
        locked.SetWriteAuthority(WriteAuthority.None);
        Assert.Empty(Ask(locked, "Bash", new { command }));
    }

    [Theory]
    [InlineData("grep -rn \"git -C\" docs")]
    [InlineData("echo 'git describe is only text here'")]
    [InlineData("echo 'git status' > notes.txt && cat notes.txt | head -1")]
    public void Text_about_git_is_not_git_and_composing_other_commands_is_the_harness_s_affair(string command)
    {
        using var channel = Channel(guard: false);

        Assert.All(["Bash", "PowerShell", "bash", "powershell"], tool => Assert.Empty(Ask(channel, tool, new { command })));
    }

    [Theory]
    // other subcommands, and Git's own options
    [InlineData("git")]
    [InlineData("git --version")]
    [InlineData("git describe")]
    [InlineData("git worktree list")]
    [InlineData("git -c core.pager=touch log")]
    [InlineData("git -C . status")]
    [InlineData("git --no-pager log")]
    [InlineData("git --config-env=core.pager=X log")]
    [InlineData("git -C . push")]
    [InlineData("git -c user.name=x commit -m x")]
    // options and words that are not listed
    [InlineData("git diff --some-unsupported-option")]
    [InlineData("git diff --output=patch.txt")]
    [InlineData("git log --graph")]
    [InlineData("git log -n")]
    [InlineData("git log -n all")]
    [InlineData("git status -5")]
    [InlineData("git diff \\\n  --some-unsupported-option")]
    [InlineData("git diff `\r\n  --some-unsupported-option")]
    // something before git, or git written another way
    [InlineData("GIT_EXTERNAL_DIFF=touch git diff")]
    [InlineData("env GIT_DIR=x git status")]
    [InlineData("sudo git status")]
    [InlineData("timeout 30 git status")]
    [InlineData("git.exe status")]
    [InlineData("GIT status")]
    [InlineData("./tools/git status")]
    [InlineData("\"C:/Program Files/Git/cmd/git.exe\" status")]
    // handed to another program to run
    [InlineData("cmd /c git status")]
    [InlineData("powershell -Command \"git log\"")]
    [InlineData("bash -c 'git show HEAD'")]
    [InlineData("wsl git status")]
    [InlineData("Start-Process git -ArgumentList 'log'")]
    [InlineData("echo \"$(git rev-parse HEAD)\"")]
    // part of a larger shell expression: redirected, piped, chained or substituted
    [InlineData("git diff > result.txt")]
    [InlineData("git diff >> result.txt")]
    [InlineData("git grep -n Foo < patterns.txt")]
    [InlineData("git status 2>&1")]
    [InlineData("git log | more")]
    [InlineData("echo x | git grep -n Foo")]
    [InlineData("git status && something")]
    [InlineData("git status || something")]
    [InlineData("git status; something")]
    [InlineData("git status\nsomething")]
    [InlineData("git status &")]
    [InlineData("cd src && git status")]
    [InlineData("git status && git diff")]
    [InlineData("git diff $(cat revision.txt)")]
    [InlineData("git diff `cat revision.txt`")]
    [InlineData("git grep -n -F Foo <(cat paths.txt)")]
    [InlineData("git diff $BASE")]
    [InlineData("git diff HEAD@{1}")]
    [InlineData("git grep \"Foo$\"")]
    [InlineData("(git status)")]
    public void Any_other_git_command_is_refused_before_a_prompt_for_every_shell_locked_or_not(string command)
    {
        using var channel = Channel(guard: false);

        Assert.All(["Bash", "PowerShell", "Monitor", "bash", "powershell"], tool => AssertUnsupportedGit(Ask(channel, tool, new { command })));

        using var locked = Channel();
        locked.SetWriteAuthority(WriteAuthority.None);
        AssertUnsupportedGit(Ask(locked, "Bash", new { command }));

        // It holds for an agent left at rest in its terminal too, whose channel is gone.
        AssertUnsupportedGit(AskAt(Path.Combine(_root, "disposed-channel"), JsonSerializer.Serialize(new { tool_name = "Bash", tool_input = new { command } })));
    }

    private static void AssertUnsupportedGit(string answer)
    {
        var reason = ReasonOf(answer);

        Assert.Contains("this form of Git is not supported", reason);
        Assert.Contains("No approval allows it", reason);
        Assert.Contains("git status", reason);                // what to use instead
        Assert.DoesNotContain("request_prove", reason);       // unlocking would not allow it
    }

    // ---- the no-change conclusion -------------------------------------------------------------------------------------------------

    private static Dictionary<string, object?> Conclusion(string category = "already_satisfied", string evidence = "Searched src/: no GetMeal().")
        => new() { ["category"] = category, ["rationale"] = "The rename is already in place.", ["evidence"] = evidence };

    private static JsonDocument Call(Dictionary<string, object?> arguments, ClaudeClarificationServer.ExecutionCalls calls, ClaudeClarificationServer.Tools tools = ClaudeClarificationServer.Tools.NoChange)
    {
        var request = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 4,
            ["method"] = "tools/call",
            ["params"] = new Dictionary<string, object?> { ["name"] = AgentNoChangeSignal.ToolName, ["arguments"] = arguments },
        });
        bool raised = false, proposed = false, how = false, reported = false;

        return JsonDocument.Parse(ClaudeClarificationServer.Handle(request, tools, ref raised, ref proposed, ref how, ref reported, execution: calls)!.ToJsonString());
    }

    private static bool IsError(JsonDocument reply) => reply.RootElement.GetProperty("result").GetProperty("isError").GetBoolean();

    [Fact]
    public void The_conclusion_tool_has_a_closed_schema_with_the_two_categories()
    {
        bool raised = false, proposed = false;
        using var list = JsonDocument.Parse(ClaudeClarificationServer.Handle("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", ClaudeClarificationServer.Tools.NoChange, ref raised, ref proposed)!.ToJsonString());

        var tool = Assert.Single(list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray());
        var schema = tool.GetProperty("inputSchema");

        Assert.Equal(AgentNoChangeSignal.ToolName, tool.GetProperty("name").GetString());
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["category", "rationale", "evidence"], schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(
            ["already_satisfied", "no_project_change_required"],
            schema.GetProperty("properties").GetProperty("category").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Fact]
    public void A_well_formed_conclusion_is_accepted_once_in_a_turn()
    {
        var calls = new ClaudeClarificationServer.ExecutionCalls();

        using var first = Call(Conclusion(), calls);
        using var second = Call(Conclusion(), calls);

        Assert.False(IsError(first));
        Assert.True(IsError(second));
    }

    [Theory]
    [InlineData("done", "Seen.")]
    [InlineData("already_satisfied", "  ")]
    public void A_malformed_conclusion_is_refused_and_does_not_latch(string category, string evidence)
    {
        var calls = new ClaudeClarificationServer.ExecutionCalls();

        using var refused = Call(Conclusion(category, evidence), calls);
        using var accepted = Call(Conclusion(), calls);

        Assert.True(IsError(refused));
        Assert.False(IsError(accepted));
    }

    [Fact]
    public void A_session_that_was_not_given_the_tool_cannot_call_it()
    {
        using var reply = Call(Conclusion(), new ClaudeClarificationServer.ExecutionCalls(), ClaudeClarificationServer.Tools.Handback);

        Assert.True(IsError(reply));
    }

    private sealed class NoState : IImplementationStateProvider
    {
        public Task<ImplementationState> CaptureAsync(string workspacePath, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("a conclusion must never capture the workspace");
    }

    private static async Task<string> Observe(ClaudeEvidenceChannel channel, string tool, Dictionary<string, object?> input, string? session = null)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["session_id"] = session ?? channel.SessionId,
            ["hook_event_name"] = "PostToolUse",
            ["prompt_id"] = "p1",
            ["tool_name"] = tool,
            ["tool_use_id"] = "toolu_" + Guid.NewGuid().ToString("N")[..8],
            ["tool_input"] = input,
        });
        var output = new StringWriter();

        await ClaudeHookHandler.RunAsync([channel.Directory], new StringReader(payload), new NoState(), stdout: output);

        return output.ToString();
    }

    [Fact]
    public async Task The_hook_records_the_structured_conclusion_for_its_own_session_and_stops_the_turn()
    {
        using var channel = Channel();

        var answer = await Observe(channel, ClaudeEvidenceFormat.NoChangeToolFullName, Conclusion("no_project_change_required"));

        Assert.Contains("\"continue\":false", answer, StringComparison.Ordinal);
        var signal = Assert.Single(channel.CollectNoChangeReports(0, null));
        Assert.Equal(NoChangeCategory.NoProjectChangeRequired, signal.Category);
        Assert.Equal("Searched src/: no GetMeal().", signal.Evidence);
    }

    [Fact]
    public async Task A_conclusion_attributed_to_another_session_is_not_collected()
    {
        using var channel = Channel();

        await Observe(channel, ClaudeEvidenceFormat.NoChangeToolFullName, Conclusion(), session: Guid.NewGuid().ToString());

        Assert.Empty(channel.CollectNoChangeReports(0, null));
    }

    [Fact]
    public async Task Submitting_the_contract_ends_the_turn_only_while_the_session_is_locked()
    {
        using var channel = Channel();
        var contract = new Dictionary<string, object?>
        {
            ["rationale"] = "The edge matters.",
            ["claims"] = new[]
            {
                new Dictionary<string, object?> { ["id"] = "c1", ["statement"] = "Empty yields empty.", ["acceptance_criterion"] = "[] and exit 0.", ["evidence"] = new[] { "verification:tests" } },
            },
        };

        Assert.Empty(await Observe(channel, ClaudeEvidenceFormat.ProveRequestToolFullName, contract));

        channel.SetWriteAuthority(WriteAuthority.None);
        Assert.Contains("\"continue\":false", await Observe(channel, ClaudeEvidenceFormat.ProveRequestToolFullName, contract), StringComparison.Ordinal);
    }
}
