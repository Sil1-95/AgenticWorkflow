using System.Text.Json;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Events;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Persistence.Sqlite;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// <c>aw bind</c> over a role that already has a binding, through the real CLI composition: a person replaces it while the role never materialized, for that task
/// alone, and the task continues where it was. A materialized role, the Primary included, keeps its binding; no agent of the task can change one while it runs.
/// </summary>
public sealed class RoleRebindingCliTests
{
    private const string DefaultRoles = """{ "primary": "claude-strong", "worker": "pi-small" }""";

    private static string Config(string roles = DefaultRoles, string acceptance = "none", string workerModel = "llama/small")
        => $$"""
            {
              "version": 2,
              "acceptance": "{{acceptance}}",
              "profiles": {
                "claude-strong": { "harness": "claude-code", "model": "opus", "reasoning": "high" },
                "claude-small": { "harness": "claude-code", "model": "sonnet", "reasoning": "low" },
                "pi-small": { "harness": "pi", "model": "{{workerModel}}", "reasoning": "low" }
              },
              "roles": {{roles}},
              "toolchain": "dotnet",
              "maxTurns": 3,
              "verification": [
                { "id": "symbol_present", "executable": "git", "arguments": ["grep", "--untracked", "-q", "-F", "{{CliHarness.Symbol}}", "--", "src"] }
              ],
              "scope": { "writable": ["src/**"], "protected": ["src/locked.txt"] }
            }
            """;

    /// <summary>The turns listed in <paramref name="delegatingTurns"/> are the Primary's delegating ones (they change nothing); every other turn implements.</summary>
    private static CliHarness NewHarness(string? config = null, params int[] delegatingTurns)
    {
        var harness = new CliHarness(config ?? Config());
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();

        for (var n = 1; n <= delegatingTurns.Length; n++)
            harness.Factory.Signals.DelegationByTurn[n] = new AgentDelegationSignal("Expose the symbol.", DelegationReasonCategory.Specialization, "The worker has the tooling.");

        harness.Factory.Runtime.Turn = (turn, workspace, _) =>
        {
            if (!delegatingTurns.Contains(turn))
                Implement(workspace, turn);

            return Task.FromResult(AgentTurnOutcome.Done);
        };

        return harness;
    }

    private static void Implement(string workspace, int turn)
        => File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), $"{CliHarness.Symbol} {turn}\n");

    private static void Reconfigure(CliHarness harness, string config)
        => File.WriteAllText(Configuration.ProjectConfigLocation.Of(harness.Workspace), config);

    private static void MakePiUnavailable(CliHarness harness)
    {
        harness.Factory.MissingHarnesses["pi"] = "Pi was not found";
        harness.Factory.UnlaunchableProfiles["pi-small"] = "model 'llama/small' is not accepted";
    }

    private static async Task<(WorkflowTask Task, IReadOnlyList<EventEnvelope> Events)> LoadAsync(CliHarness harness, TaskId runId)
    {
        var snapshot = await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId);
        var history = await SqliteEventStore.OpenAsync(new RunStore(harness.Home).DatabasePath(runId));

        return (snapshot.Task, await history.LoadAsync(runId));
    }

    private static string Profile(WorkflowTask task, RoleId role) => task.RoleBindings[role].Profile.Id.Value;

    private static IEnumerable<(AgentSessionPurpose, string)> Starts(CliHarness harness)
        => harness.Factory.Runtime.StartRequests.Select(r => (r.Purpose, r.Profile.Value));

    private static Task<int> BindAsync(CliHarness harness, TaskId runId, string role, string profile)
        => harness.RunAsync("bind", runId.ToString(), "--role", role, "--profile", profile);

    [Fact]
    public async Task A_selected_role_that_never_started_is_rebound_for_this_task_only_and_the_task_stays_as_it_was()
    {
        using var harness = NewHarness(Config("""{ "primary": "claude-strong", "worker": "pi-small", "reviewer": "pi-small" }""", "human"));
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        var (before, _) = await LoadAsync(harness, runId);

        // the project's defaults change: the task does not
        Reconfigure(harness, Config("""{ "primary": "claude-small", "worker": "claude-small" }""", "human"));
        Assert.Equal("pi-small", Profile((await LoadAsync(harness, runId)).Task, DirectPathRoles.WorkerRoleId));
        harness.ResetOutput();

        Assert.Equal(0, await BindAsync(harness, runId, "worker", "claude-small"));

        var output = harness.Out.ToString();
        Assert.Contains("Role 'worker' is now bound to profile 'claude-small'", output);
        Assert.Contains("replacing profile 'pi-small'", output);
        Assert.Contains("Nothing was started", output);

        var (task, events) = await LoadAsync(harness, runId);
        Assert.Equal("claude-small", Profile(task, DirectPathRoles.WorkerRoleId));
        Assert.Equal("sonnet", task.WorkerBinding!.Execution!.Model);
        Assert.Equal(("claude-strong", "pi-small"), (Profile(task, DirectPathRoles.PrimaryRoleId), Profile(task, DirectPathRoles.ReviewerRoleId)));
        Assert.Equal(before.ExecutionStrategy, task.ExecutionStrategy);
        Assert.Equal(before.CurrentSemanticRevisionId, task.CurrentSemanticRevisionId);
        Assert.Equal(before.CurrentImplementationRevisionId, task.CurrentImplementationRevisionId);
        Assert.Equal((before.WorkflowState, before.PendingGate!.Id), (task.WorkflowState, task.PendingGate!.Id));
        Assert.Equal(before.LastSequence + 1, task.LastSequence);
        var change = Assert.IsType<RoleRebound>(events[^1].Payload);
        Assert.Equal(("pi-small", BindingChangeOrigin.Human), (change.PreviousProfile.Value, change.Origin));
        Assert.Contains(events, e => e.Payload is RoleBound { Binding: { Profile.Id.Value: "pi-small" } binding } && binding.Role.Id == DirectPathRoles.WorkerRoleId);
        Assert.Single(harness.Factory.Runtime.StartRequests);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains("Worker: profile 'claude-small' selected, never started", harness.Out.ToString());
    }

    [Fact]
    public async Task A_corrected_profile_definition_is_taken_up_only_by_binding_it_again()
    {
        using var harness = NewHarness(Config(acceptance: "human"));
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        Reconfigure(harness, Config(acceptance: "human", workerModel: "llama/fixed"));
        Assert.Equal("llama/small", (await LoadAsync(harness, runId)).Task.WorkerBinding!.Execution!.Model);

        Assert.Equal(0, await BindAsync(harness, runId, "worker", "pi-small"));

        Assert.Equal("llama/fixed", (await LoadAsync(harness, runId)).Task.WorkerBinding!.Execution!.Model);
    }

    [Fact]
    public async Task The_Primary_of_a_started_task_is_not_rebound()
    {
        using var harness = NewHarness(Config(acceptance: "human"));
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        var version = (await LoadAsync(harness, runId)).Task.LastSequence;
        harness.ResetOutput();

        Assert.Equal(18, await BindAsync(harness, runId, "primary", "claude-small"));

        Assert.Contains("Role 'primary' has already materialized for this task and its binding is immutable.", harness.Error.ToString());
        Assert.Equal(version, (await LoadAsync(harness, runId)).Task.LastSequence);
    }

    [Fact]
    public async Task A_Worker_that_started_once_keeps_its_binding_even_when_it_has_become_unavailable()
    {
        using var harness = NewHarness(Config(acceptance: "human"), delegatingTurns: 1);
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        MakePiUnavailable(harness);
        harness.ResetOutput();

        Assert.Equal(18, await BindAsync(harness, runId, "worker", "claude-small"));

        Assert.Contains("Role 'worker' has already materialized for this task and its binding is immutable.", harness.Error.ToString());
        Assert.Contains("Nothing was recorded", harness.Error.ToString());
        Assert.Equal("pi-small", Profile((await LoadAsync(harness, runId)).Task, DirectPathRoles.WorkerRoleId));
    }

    [Fact]
    public async Task A_rebinding_to_a_profile_that_does_not_exist_or_cannot_be_launched_records_nothing()
    {
        using var harness = NewHarness(Config(acceptance: "human"));
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        var version = (await LoadAsync(harness, runId)).Task.LastSequence;
        harness.Factory.UnlaunchableProfiles["claude-small"] = "model 'sonnet' is not accepted";
        harness.ResetOutput();

        Assert.Equal(2, await BindAsync(harness, runId, "worker", "ghost"));
        Assert.Contains("Profile 'ghost' does not exist.", harness.Error.ToString());
        Assert.Equal(2, await BindAsync(harness, runId, "worker", "claude-small"));
        Assert.Contains("unsupported_configuration", harness.Error.ToString());

        Assert.Equal(version, (await LoadAsync(harness, runId)).Task.LastSequence);
    }

    [Fact]
    public async Task A_blocked_task_whose_Worker_never_started_is_rebound_and_continues_in_the_same_Primary_conversation()
    {
        using var harness = NewHarness(delegatingTurns: [1, 2]);
        MakePiUnavailable(harness);
        Assert.Equal(36, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        Assert.Contains("bind the worker role to another profile", harness.Out.ToString());
        var blocked = (await LoadAsync(harness, runId)).Task;
        Assert.False(blocked.HasMaterialized(DirectPathRoles.WorkerRoleId));
        Assert.Empty(blocked.Delegations);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains($"aw bind {runId} --role worker --profile <profile>", harness.Out.ToString());

        Assert.Equal(0, await BindAsync(harness, runId, "worker", "claude-small"));
        Assert.Equal(WorkflowState.Blocked, (await LoadAsync(harness, runId)).Task.WorkflowState);   // binding continued nothing
        Assert.Single(harness.Factory.Runtime.StartRequests);

        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));

        Assert.Equal([(AgentSessionPurpose.Primary, "claude-strong"), (AgentSessionPurpose.Worker, "claude-small")], Starts(harness));
        var resume = Assert.Single(harness.Factory.Conversations!.Resumes);
        Assert.Equal((AgentSessionPurpose.Primary, ScriptedConversations.FirstReference), (resume.Request.Purpose, resume.Conversation.Reference));

        var task = (await LoadAsync(harness, runId)).Task;
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.Equal("claude-small", Assert.Single(task.Delegations).WorkerProfile.Value);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));
        using var json = JsonDocument.Parse(harness.Out.ToString());
        var roles = json.RootElement.GetProperty("roles").EnumerateArray().ToDictionary(r => r.GetProperty("role").GetString()!);
        Assert.True(roles["worker"].GetProperty("materialized").GetBoolean());
        Assert.Equal(("claude-small", ScriptedConversations.WorkerReference), (roles["worker"].GetProperty("profile").GetString(), roles["worker"].GetProperty("session").GetString()));
        Assert.Equal(ScriptedConversations.FirstReference, roles["primary"].GetProperty("session").GetString());
        Assert.False(roles["reviewer"].GetProperty("materialized").GetBoolean());
        Assert.Equal(JsonValueKind.Null, roles["reviewer"].GetProperty("session").ValueKind);
    }

    [Fact]
    public async Task A_reviewer_that_could_not_start_is_rebound_and_the_review_then_runs_under_the_new_profile()
    {
        using var harness = NewHarness(Config("""{ "primary": "claude-strong", "reviewer": "pi-small" }"""));
        harness.Factory.Signals!.ReviewRequestByTurn[1] = new AgentReviewRequestSignal("Worth a second look.");
        harness.Factory.Signals.ReviewByCall[1] = new AgentReviewSubmission("PASS", "Nothing blocks.", [], null);
        MakePiUnavailable(harness);
        Assert.NotEqual(0, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        var blocked = (await LoadAsync(harness, runId)).Task;
        Assert.Equal(WorkflowState.Blocked, blocked.WorkflowState);
        Assert.False(blocked.HasMaterialized(DirectPathRoles.ReviewerRoleId));

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains($"aw bind {runId} --role reviewer --profile <profile>", harness.Out.ToString());

        Assert.Equal(0, await BindAsync(harness, runId, "reviewer", "claude-small"));
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));

        var task = (await LoadAsync(harness, runId)).Task;
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.Equal("claude-small", Assert.Single(task.Reviews).ReviewerProfile.Value);
    }

    [Fact]
    public async Task No_agent_of_a_task_can_replace_a_binding_while_the_task_is_being_worked_on()
    {
        using var harness = NewHarness();
        var attempt = (Exit: 0, Output: string.Empty);
        harness.Factory.Runtime.Turn = async (turn, workspace, _) =>
        {
            var runId = new RunStore(harness.Home).ListRunIds().Single();
            var run = await harness.RunSeparatelyAsync("bind", runId.ToString(), "--role", "worker", "--profile", "claude-small");
            attempt = (run.Exit, run.Out + run.Error);
            Implement(workspace, turn);

            return AgentTurnOutcome.Done;
        };

        Assert.Equal(0, await harness.RunAsync("run", "task"));

        Assert.NotEqual(0, attempt.Exit);
        Assert.Contains("still live", attempt.Output);
        var (task, events) = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Equal("pi-small", Profile(task, DirectPathRoles.WorkerRoleId));
        Assert.DoesNotContain(events, e => e.Payload is RoleRebound);
    }
}
