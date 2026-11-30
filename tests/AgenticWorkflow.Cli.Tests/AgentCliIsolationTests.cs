using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Runtime.Herdr;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// No managed agent session may run the product's own command line or a prohibited command, whatever its role, its harness or the project's configuration: what a
/// session is launched with, as the real runtime builds it. How each harness and the guard read those rules is tested with them.
/// </summary>
public sealed class AgentCliIsolationTests
{
    public static TheoryData<string, ExecutionStrategy> Sessions
    {
        get
        {
            var sessions = new TheoryData<string, ExecutionStrategy>();

            foreach (var role in new[] { DirectPathRoles.PrimaryRoleId, DirectPathRoles.WorkerRoleId, DirectPathRoles.ReviewerRoleId, DirectPathRoles.ProverRoleId })
            {
                foreach (var strategy in Enum.GetValues<ExecutionStrategy>())
                    sessions.Add(role.Value, strategy);
            }

            return sessions;
        }
    }

    private static (ClaudeCodeToolPolicy Policy, ClaudeEvidenceOptions Evidence) SessionOf(string role, ExecutionStrategy strategy, string toolchain = "dotnet", string allowed = "dotnet format")
    {
        using var harness = new CliHarness(CliHarness.ValidConfig(toolchain: toolchain, extra: $"\"allowCommands\": [\"{allowed}\"],"));
        var settings = ProjectResolver.Resolve(harness.Workspace, harness.Workspace).Settings;
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(_ => null));
        var session = factory.SessionOf(settings, new RoleId(role), strategy);

        return (session.Policy, session.Evidence);
    }

    private static ClaudeCodeToolPolicy PolicyOf(string role, ExecutionStrategy strategy) => SessionOf(role, strategy).Policy;

    /// <summary>What the session's guard answers about a command, told what the session was launched with.</summary>
    private static string GuardAnswer(ClaudeEvidenceOptions evidence, string command)
    {
        var call = System.Text.Json.JsonSerializer.Serialize(new { tool_name = "PowerShell", tool_input = new { command } });
        var output = new StringWriter();

        ToolGuardHook.RunAsync(Path.Combine(Path.GetTempPath(), "aw-no-channel"), new StringReader(call), output, evidence.AlsoProhibited).GetAwaiter().GetResult();

        return output.ToString();
    }

    [Theory]
    [MemberData(nameof(Sessions))]
    public void A_Claude_Code_session_is_launched_refusing_the_whole_command_line(string role, ExecutionStrategy strategy)
    {
        var argv = ClaudeCodeLaunch.Profile(new ProfileId("any"), PolicyOf(role, strategy)).Argv;

        var denied = argv.SkipWhile(argument => argument != "--disallowedTools").Skip(1).ToList();

        Assert.All(ClaudeCodeToolPolicy.WorkflowCliDeniedTools, rule => Assert.Contains(rule, denied));
        Assert.All(["Bash(aw:*)", "Bash(aw.exe:*)", "PowerShell(aw:*)", "PowerShell(aw.exe:*)"], rule => Assert.Contains(rule, denied));
        Assert.All(["Bash(*/aw.exe*)", @"Bash(*\aw.exe*)", "PowerShell(*/aw.exe*)", @"PowerShell(*\aw.exe*)", @"PowerShell(*\bin\aw *)"], rule => Assert.Contains(rule, denied));

        // The workflow's typed tools are how an agent says anything to the workflow, and no rule is about them.
        Assert.DoesNotContain(denied, rule => rule.StartsWith("mcp__", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Sessions))]
    public void Every_session_is_given_the_read_only_task_context_in_place_of_the_command_line(string role, ExecutionStrategy strategy)
        => Assert.True(SessionOf(role, strategy).Evidence.OfferTaskContext);

    [Theory]
    [MemberData(nameof(Sessions))]
    public void Every_session_s_guard_refuses_what_its_toolchain_adds_to_the_product_s_own_refusals(string role, ExecutionStrategy strategy)
    {
        Assert.Equal(["flutter pub", "dart pub"], SessionOf(role, strategy, toolchain: "flutter").Evidence.AlsoProhibited);
        Assert.Empty(SessionOf(role, strategy).Evidence.AlsoProhibited);
    }

    [Theory]
    [InlineData("dotnet publish", "dotnet publish")]
    [InlineData("dotnet nuget push", "dotnet nuget")]
    [InlineData("curl", "curl")]
    [InlineData("wget -q", "wget")]
    public void A_project_s_allowed_commands_never_reopen_a_prohibited_one(string command, string rule)
    {
        var (policy, evidence) = SessionOf(DirectPathRoles.PrimaryRoleId.Value, ExecutionStrategy.Adaptive, allowed: command);
        var argv = ClaudeCodeLaunch.Profile(new ProfileId("any"), policy).Argv;

        Assert.Contains($"Bash({command}:*)", policy.AllowedTools);   // listed, and still refused: a deny rule wins and the guard never reads an allow rule
        Assert.Contains($"Bash({rule}:*)", argv.SkipWhile(a => a != "--disallowedTools"));
        Assert.Contains("is not allowed in an AgenticWorkflow-managed agent session", GuardAnswer(evidence, command + " x"));
        Assert.Contains("is not allowed in an AgenticWorkflow-managed agent session", GuardAnswer(evidence, $"cmd /c {command} x"));
    }

    [Theory]
    [InlineData("aw")]
    [InlineData("aw accept")]
    [InlineData("aw project update")]
    [InlineData("AW")]
    [InlineData("aw.exe")]
    [InlineData("Aw.cmd ctl")]
    [InlineData("./bin/aw")]
    [InlineData("C/tools/aw.exe status")]
    public void A_project_cannot_pre_approve_the_command_line(string command)
    {
        var problem = Assert.Throws<ConfigurationException>(() => ProjectConfigParser.Parse(CliHarness.ValidConfig(extra: $"\"allowCommands\": [\"{command}\"],")));

        Assert.Contains("own command line", string.Join(" ", problem.Problems));
    }

    [Theory]
    [InlineData("awk")]
    [InlineData("dotnet run --project tools/aw")]
    [InlineData("make aw")]
    public void A_command_that_only_resembles_it_can_still_be_pre_approved(string command)
        => Assert.Equal([command], ProjectConfigParser.Parse(CliHarness.ValidConfig(extra: $"\"allowCommands\": [\"{command}\"],")).AllowCommands);
}
