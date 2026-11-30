using System.Diagnostics;
using System.Text.Json;
using AgenticWorkflow.Application.Evidence;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

namespace AgenticWorkflow.Runtime.Herdr.Tests;

/// <summary>
/// The pre-tool guard of a session locked to specification authoring, offline: the file tools of either harness may write the active change's artifacts, and every
/// other write the lock refuses stays refused.
/// </summary>
public sealed class ToolGuardAuthoringTests : IDisposable
{
    private const string Proposal = "openspec/changes/add-login/proposal.md";

    private static readonly WriteAuthority Authoring = WriteAuthority.SpecificationAuthoring(new SpecificationLayout(activeChange: "add-login"));

    private readonly string _root = Path.Combine(Path.GetTempPath(), "aw-authoring-tests-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _workspace;
    private readonly string _hookExe;
    private readonly ClaudeEvidenceChannel _channel;
    private readonly List<string> _links = [];

    public ToolGuardAuthoringTests()
    {
        _workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(_workspace);
        _hookExe = Path.Combine(_root, "hook.exe");
        File.WriteAllText(_hookExe, string.Empty);

        _channel = ClaudeEvidenceChannel.TryCreate(
                       new ClaudeEvidenceOptions { HookExecutable = _hookExe, EvidenceRoot = Path.Combine(_root, "evidence"), OfferProveRequest = true, Guarded = true },
                       _workspace,
                       Array.Empty<VerificationCheckSpec>(),
                       sessionId: null,
                       new ChannelOffers(ProveRequest: true, Guard: true),
                       out var failure)
                   ?? throw new InvalidOperationException(failure);

        _channel.SetWriteAuthority(Authoring);
    }

    public void Dispose()
    {
        _channel.Dispose();

        // A link is removed by itself first, so that nothing is deleted through it.
        foreach (var link in _links.Where(Directory.Exists))
            Directory.Delete(link);

        Directory.Delete(_root, recursive: true);
    }

    private string Ask(string tool, object input, string? cwd = null)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["session_id"] = _channel.SessionId,
            ["hook_event_name"] = "PreToolUse",
            ["tool_name"] = tool,
            ["tool_input"] = input,
            ["cwd"] = cwd ?? _workspace,
        });

        var output = new StringWriter();
        Assert.Equal(0, ToolGuardHook.RunAsync(_channel.Directory, new StringReader(payload), output).GetAwaiter().GetResult());
        return output.ToString().Trim();
    }

    private string Write(string path, string? cwd = null) => Ask("Write", new { file_path = path, content = "x" }, cwd);

    private string Absolute(string relative) => Path.Combine(_workspace, relative.Replace('/', Path.DirectorySeparatorChar));

    private static string ReasonOf(string answer)
    {
        using var document = JsonDocument.Parse(answer);
        return document.RootElement.GetProperty("hookSpecificOutput").GetProperty("permissionDecisionReason").GetString()!;
    }

    [Theory]
    [InlineData("Write", "file_path")]
    [InlineData("Edit", "file_path")]
    [InlineData("MultiEdit", "file_path")]
    [InlineData("write", "path")]
    [InlineData("edit", "path")]
    public void A_file_tool_of_either_harness_may_write_an_artifact_of_the_active_change(string tool, string argument)
    {
        foreach (var artifact in new[] { "proposal.md", "design.md", "tasks.md", ".openspec.yaml", "specs/auth/spec.md" })
        {
            var relative = $"openspec/changes/add-login/{artifact}";

            Assert.Empty(Ask(tool, new Dictionary<string, string> { [argument] = relative }));
            Assert.Empty(Ask(tool, new Dictionary<string, string> { [argument] = Absolute(relative) }));
            Assert.Empty(Ask(tool, new Dictionary<string, string> { [argument] = "./" + relative }));
        }
    }

    [Theory]
    [InlineData("openspec/specs/auth/spec.md")]
    [InlineData("openspec/specs/auth/design.md")]
    [InlineData("openspec/changes/add-logout/proposal.md")]
    [InlineData("openspec/changes/add-login/payload.exe")]
    [InlineData("openspec/config.yaml")]
    [InlineData(".aw/project.json")]
    [InlineData("src/Greeting.cs")]
    [InlineData("openspec/changes/add-login/../add-logout/proposal.md")]
    [InlineData("openspec/changes/add-login/proposal.md.")]
    [InlineData("openspec/changes/add-login/proposal.md ")]
    [InlineData("openspec/changes/add-login/proposal.md:stream")]
    [InlineData("../workspace2/openspec/changes/add-login/proposal.md")]
    [InlineData("@openspec/changes/add-login/proposal.md")]
    [InlineData("~/openspec/changes/add-login/proposal.md")]
    [InlineData("openspec/changes/add-login/specs/a\u00a0b/spec.md")]
    [InlineData("")]
    public void Anything_else_is_refused_and_the_refusal_says_what_may_be_written(string path)
    {
        var reason = ReasonOf(Write(path));

        Assert.Contains("request_prove", reason);
        Assert.Contains("openspec/changes/add-login/", reason);
    }

    // ---- what a refusal says comes next ------------------------------------------------------------------------------------------

    /// <summary>Everything a project held still refuses: a file write, a command, and a call that cannot be checked.</summary>
    private async Task<string[]> HeldRefusalsAsync()
        => [ReasonOf(Write("src/Greeting.cs")), ReasonOf(Ask("bash", new { command = "touch src/Greeting.cs" })), await UncheckedRefusalAsync()];

    private async Task<string> UncheckedRefusalAsync()
    {
        var output = new StringWriter();
        Assert.Equal(0, await ToolGuardHook.RunAsync(_channel.Directory, new StringReader("not json"), output));

        return ReasonOf(output.ToString());
    }

    [Theory]
    [InlineData(AwaitedStage.What, "WHAT", "propose_what")]
    [InlineData(AwaitedStage.How, "HOW", "propose_how")]
    public async Task While_a_stage_awaits_approval_a_refusal_names_that_stage_and_never_asks_for_the_Proof_Contract_first(AwaitedStage stage, string name, string proposalTool)
    {
        foreach (var held in new[] { Authoring.Awaiting(stage), WriteAuthority.None.Awaiting(stage) })
        {
            _channel.SetWriteAuthority(held);

            Assert.All(await HeldRefusalsAsync(), reason =>
            {
                Assert.Contains($"this task's {name} is not approved", reason);
                Assert.Contains($"propose it with {proposalTool}", reason);
                Assert.Contains("The Proof Contract comes after the approvals", reason);
                Assert.DoesNotContain("request_prove", reason);
                Assert.Equal(held.Authoring is not null, reason.Contains("openspec/changes/add-login/", StringComparison.Ordinal));
            });
        }
    }

    [Fact]
    public async Task Once_no_stage_awaits_approval_a_project_held_for_its_Proof_Contract_asks_for_it()
    {
        _channel.SetWriteAuthority(WriteAuthority.SpecificationAuthoring(Authoring.Authoring!, approved: ApprovedSpecification.What | ApprovedSpecification.How));

        Assert.All(await HeldRefusalsAsync(), reason =>
        {
            Assert.Contains("locked until the Proof Contract is recorded", reason);
            Assert.Contains("Call request_prove first", reason);
            Assert.DoesNotContain("is not approved", reason);
        });
    }

    [Fact]
    public async Task Where_only_files_are_fenced_no_refusal_asks_for_a_Proof_Contract()
    {
        _channel.SetWriteAuthority(Authoring.Awaiting(AwaitedStage.What).AllowingCommands());

        Assert.DoesNotContain("request_prove", ReasonOf(Write("src/Greeting.cs")));
        Assert.DoesNotContain("request_prove", await UncheckedRefusalAsync());
    }

    [Fact]
    public void The_path_is_judged_where_it_leads_from_the_calls_working_directory()
    {
        var source = Path.Combine(_workspace, "src");

        Assert.NotEmpty(Write(Proposal, source));
        Assert.NotEmpty(Write(Path.Combine(_root, "elsewhere", "openspec", "changes", "add-login", "proposal.md")));
        Assert.Empty(Write("proposal.md", Absolute("openspec/changes/add-login")));
        Assert.NotEmpty(Write(Proposal, "relative"));
    }

    [Fact]
    public void A_path_that_is_rooted_without_naming_its_drive_is_refused()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Assert.NotEmpty(Write(Absolute(Proposal)[2..]));
    }

    [Theory]
    [InlineData("NotebookEdit")]
    [InlineData("Task")]
    [InlineData("Agent")]
    [InlineData("mcp__other__write_file")]
    [InlineData("SomeToolOfTomorrow")]
    public void No_other_tool_gains_anything_from_naming_an_artifact(string tool)
        => Assert.NotEmpty(Ask(tool, new { file_path = Proposal, path = Proposal, notebook_path = Proposal }));

    [Fact]
    public void A_file_tool_is_judged_by_its_own_argument()
    {
        Assert.NotEmpty(Ask("Write", new { path = Proposal }));
        Assert.NotEmpty(Ask("write", new { file_path = Proposal }));
    }

    [Theory]
    [InlineData("Bash", "echo x > openspec/changes/add-login/proposal.md")]
    [InlineData("PowerShell", "Set-Content openspec/changes/add-login/proposal.md x")]
    [InlineData("bash", "rm openspec/changes/add-login/proposal.md")]
    public void A_shell_command_stays_refused_even_where_it_writes_an_artifact(string tool, string command)
        => Assert.NotEmpty(Ask(tool, new { command }));

    [Fact]
    public void Reading_and_plain_inspection_stay_available()
    {
        Assert.Empty(Ask("Read", new { file_path = "src/Greeting.cs" }));
        Assert.Empty(Ask("Bash", new { command = "git status" }));
    }

    [Fact]
    public void An_artifact_reached_through_a_junction_is_refused()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var target = Path.Combine(_workspace, "src");
        var link = Absolute("openspec/changes/add-login/specs/linked");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);

        using (var process = Process.Start(new ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, target]) { RedirectStandardOutput = true })!)
            process.WaitForExit();

        _links.Add(link);
        Assert.True(Directory.Exists(link));

        Assert.NotEmpty(Write("openspec/changes/add-login/specs/linked/spec.md"));
        Assert.Empty(Write("openspec/changes/add-login/specs/auth/spec.md"));
    }

    [Fact]
    public void The_authority_may_be_narrowed_to_nothing_or_lifted_between_turns()
    {
        _channel.SetWriteAuthority(WriteAuthority.None);
        Assert.DoesNotContain("openspec/", ReasonOf(Write(Proposal)));

        _channel.SetWriteAuthority(Authoring);
        Assert.Empty(Write(Proposal));

        _channel.SetWriteAuthority(WriteAuthority.Implementation);
        Assert.Empty(Write("src/Greeting.cs"));
    }

    [Fact]
    public void A_protected_path_is_refused_among_the_artifacts()
    {
        _channel.SetWriteAuthority(WriteAuthority.SpecificationAuthoring(Authoring.Authoring!, ["openspec/changes/add-login/.openspec.yaml"]));

        Assert.NotEmpty(Write("openspec/changes/add-login/.openspec.yaml"));
        Assert.Empty(Write(Proposal));
    }

    [Theory]
    [InlineData(ApprovedSpecification.Nothing)]
    [InlineData(ApprovedSpecification.What)]
    [InlineData(ApprovedSpecification.How)]
    [InlineData(ApprovedSpecification.What | ApprovedSpecification.How)]
    public void The_lock_keeps_exactly_what_each_approval_makes_the_controllers(ApprovedSpecification approved)
    {
        _channel.SetWriteAuthority(WriteAuthority.ImplementationKeepingSpecification(Authoring.Authoring!, approved));

        Assert.Equal(approved.HasFlag(ApprovedSpecification.What), Write(Proposal).Length > 0);
        Assert.Equal(approved.HasFlag(ApprovedSpecification.What), Write("openspec/changes/add-login/specs/auth/spec.md").Length > 0);
        Assert.Equal(approved.HasFlag(ApprovedSpecification.How), Write("openspec/changes/add-login/design.md").Length > 0);
        Assert.Empty(Write("openspec/changes/add-login/tasks.md"));
        Assert.Empty(Write("src/Greeting.cs"));
        Assert.NotEmpty(Write("openspec/specs/auth/spec.md"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"root\":\"..\",\"activeChange\":\"add-login\",\"protectedPaths\":[]}")]
    public void A_lock_that_cannot_be_read_permits_nothing(string recorded)
    {
        File.WriteAllText(Path.Combine(_channel.Directory, "implementation.lock"), recorded);

        Assert.NotEmpty(Write(Proposal));
    }
}
