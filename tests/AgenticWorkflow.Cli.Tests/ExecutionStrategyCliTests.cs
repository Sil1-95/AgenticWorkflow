using System.Text.Json;
using AgenticWorkflow.Application;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// The execution strategy through the real CLI composition: who receives the task, whether a Worker ever starts, what a task keeps of the selections made when it
/// was created, what is recorded and shown, and how a first attempt the runtime could not carry out is retried in the same conversation. Only the agent runtime
/// is scripted.
/// </summary>
public sealed class ExecutionStrategyCliTests
{
    private const string Brief = "Expose AW_SCRIPTED_SYMBOL from src/Feature.txt.";

    private const string DefaultRoles = """{ "primary": "claude-strong", "worker": "pi-small" }""";

    private static string Config(string roles = DefaultRoles, string? strategy = null, string acceptance = "none")
        => $$"""
            {
              "version": 2,
              "acceptance": "{{acceptance}}",
              "profiles": {
                "claude-strong": { "harness": "claude-code", "model": "opus", "reasoning": "high" },
                "pi-small": { "harness": "pi", "model": "llama/small", "reasoning": "low" }
              },
              "roles": {{roles}},
              {{(strategy is null ? string.Empty : $"\"executionStrategy\": \"{strategy}\",")}}
              "toolchain": "dotnet",
              "maxTurns": 3,
              "verification": [
                { "id": "symbol_present", "executable": "git", "arguments": ["grep", "--untracked", "-q", "-F", "{{CliHarness.Symbol}}", "--", "src"] }
              ],
              "scope": { "writable": ["src/**"], "protected": ["src/locked.txt"] }
            }
            """;

    /// <summary>
    /// A harness whose turns listed in <paramref name="delegatingTurns"/> are the Primary's delegating ones (they change nothing); every other turn implements.
    /// </summary>
    private static CliHarness NewHarness(string? config = null, params int[] delegatingTurns)
    {
        var harness = new CliHarness(config ?? Config());
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();

        for (var n = 1; n <= delegatingTurns.Length; n++)
            harness.Factory.Signals.DelegationByTurn[n] = new AgentDelegationSignal(Brief, DelegationReasonCategory.Specialization, "The local worker has the tooling.");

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
        => File.WriteAllText(ProjectConfigLocation.Of(harness.Workspace), config);

    private static async Task<WorkflowTask> LoadAsync(CliHarness harness, TaskId runId)
        => (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Task;

    private static string? ConversationProfile(CliHarness harness, TaskId runId, string fileName = RunConversationStore.FileName)
        => new RunConversationStore(new RunStore(harness.Home), new SystemClock(), fileName).Find(runId)?.Conversation.Profile.Value;

    private static IEnumerable<(AgentSessionPurpose, string)> Starts(CliHarness harness)
        => harness.Factory.Runtime.StartRequests.Select(r => (r.Purpose, r.Profile.Value));

    // ---- selections are not sessions --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_adaptive_run_records_the_selected_Worker_and_starts_only_the_Primary()
    {
        using var harness = NewHarness();

        Assert.Equal(0, await harness.RunAsync("run", "task"));

        var runId = harness.PrintedRunId();
        var output = harness.Out.ToString();
        Assert.Equal([(AgentSessionPurpose.Primary, "claude-strong")], Starts(harness));
        Assert.Contains("Primary profile: claude-strong (claude-code, model opus, reasoning high)", output);
        Assert.Contains("Worker profile: pi-small (pi, model llama/small, reasoning low); starts only if execution is delegated", output);

        var task = await LoadAsync(harness, runId);
        Assert.Equal(ExecutionStrategy.Adaptive, task.ExecutionStrategy);
        Assert.Equal("pi-small", task.WorkerBinding!.Profile.Id.Value);
        Assert.Empty(task.Delegations);
        Assert.Null(ConversationProfile(harness, runId, RunConversationStore.WorkerFileName));

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();
        Assert.Contains("Worker: profile 'pi-small' selected, never started", status);
        Assert.Contains("Execution: the Primary's; nothing is delegated", status);
    }

    [Fact]
    public async Task A_delegated_run_starts_a_Worker_of_its_own_and_shows_the_delegation()
    {
        using var harness = NewHarness(delegatingTurns: 1);

        Assert.Equal(0, await harness.RunAsync("run", "task"));

        var runId = harness.PrintedRunId();
        Assert.Equal([(AgentSessionPurpose.Primary, "claude-strong"), (AgentSessionPurpose.Worker, "pi-small")], Starts(harness));
        Assert.Equal("claude-strong", ConversationProfile(harness, runId));
        Assert.Equal("pi-small", ConversationProfile(harness, runId, RunConversationStore.WorkerFileName));
        Assert.Equal(Brief, Assert.Single((await LoadAsync(harness, runId)).Delegations).Brief);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains("Worker: profile 'pi-small' selected, execution was delegated to it", harness.Out.ToString());
    }

    [Fact]
    public async Task The_command_line_strategy_overrides_the_projects_and_one_profile_still_makes_two_conversations()
    {
        using var harness = NewHarness(Config(strategy: "primary_only"), delegatingTurns: 1);

        Assert.Equal(0, await harness.RunAsync("run", "task", "--execution", "delegate_execution", "--worker-profile", "claude-strong"));

        Assert.Equal([(AgentSessionPurpose.Primary, "claude-strong"), (AgentSessionPurpose.Worker, "claude-strong")], Starts(harness));
        Assert.Equal(ExecutionStrategy.DelegateExecution, (await LoadAsync(harness, harness.PrintedRunId())).ExecutionStrategy);
        Assert.Equal(ExecutionStrategy.DelegateExecution, Assert.Single(harness.Factory.Launches).ExecutionStrategy);
    }

    [Fact]
    public async Task A_primary_only_project_refuses_a_delegation_and_starts_no_Worker()
    {
        using var harness = NewHarness(Config(strategy: "primary_only"), delegatingTurns: 1);

        Assert.Equal(14, await harness.RunAsync("run", "task"));

        Assert.Contains("delegation_refused", harness.Out.ToString());
        Assert.Single(harness.Factory.Runtime.StartRequests);
    }

    [Fact]
    public async Task An_unknown_execution_word_is_a_usage_error_and_nothing_is_created()
    {
        using var harness = NewHarness();

        Assert.Equal(2, await harness.RunAsync("run", "task", "--execution", "swarm"));

        Assert.Empty(harness.Factory.Runtime.StartRequests);
        Assert.Empty(new RunStore(harness.Home).ListRunIds());
    }

    [Fact]
    public async Task Delegated_execution_without_a_Worker_selection_is_refused_before_anything_is_created()
    {
        using var harness = NewHarness(Config("""{ "primary": "claude-strong" }"""));

        Assert.Equal(2, await harness.RunAsync("run", "task", "--execution", "delegate_execution"));

        Assert.Contains("missing_binding", harness.Error.ToString());
        Assert.Contains("roles.worker", harness.Error.ToString());
        Assert.Empty(harness.Factory.Runtime.StartRequests);
        Assert.Empty(new RunStore(harness.Home).ListRunIds());
    }

    [Fact]
    public async Task A_Primary_that_changes_the_workspace_where_delegation_is_required_blocks_the_run_and_says_so()
    {
        using var harness = NewHarness(Config(strategy: "delegate_execution"), delegatingTurns: 1);
        harness.Factory.Runtime.Turn = (turn, workspace, _) =>
        {
            Implement(workspace, turn);
            return Task.FromResult(AgentTurnOutcome.Done);
        };

        Assert.Equal(34, await harness.RunAsync("run", "task"));

        var runId = harness.PrintedRunId();
        Assert.Contains("BLOCKED - EXECUTION STRATEGY VIOLATED", harness.Out.ToString());
        Assert.Single(harness.Factory.Runtime.StartRequests);
        Assert.Equal(WorkflowState.Blocked, (await LoadAsync(harness, runId)).WorkflowState);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains($"aw abort {runId}", harness.Out.ToString());
        Assert.DoesNotContain("aw continue", harness.Out.ToString());
    }

    [Fact]
    public async Task A_delegation_with_no_Worker_exits_35_and_continues_once_one_is_bound()
    {
        using var harness = NewHarness(Config("""{ "primary": "claude-strong" }"""), delegatingTurns: [1, 2]);

        Assert.Equal(35, await harness.RunAsync("run", "task"));

        var runId = harness.PrintedRunId();
        Assert.Contains("BLOCKED - WORKER NOT BOUND", harness.Out.ToString());
        Assert.Single(harness.Factory.Runtime.StartRequests);

        Assert.Equal(0, await harness.RunAsync("bind", runId.ToString(), "--role", "worker", "--profile", "pi-small"));
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));

        Assert.Equal([(AgentSessionPurpose.Primary, "claude-strong"), (AgentSessionPurpose.Worker, "pi-small")], Starts(harness));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    // ---- a task keeps what was selected when it was created ------------------------------------------------------------------------------

    [Fact]
    public async Task A_later_configuration_change_affects_neither_the_tasks_selections_nor_its_strategy()
    {
        using var harness = NewHarness(Config(acceptance: "human"), delegatingTurns: [1, 3]);
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        var gate = harness.PrintedGateId();

        // The configuration lives in the workspace here; what it selects and defaults is not part of what the run is allowed to do.
        Reconfigure(harness, Config("""{ "primary": "pi-small", "worker": "claude-strong" }""", "primary_only", "human"));
        harness.ResetOutput();

        Assert.Equal(17, await harness.RunAsync("request-changes", runId.ToString(), "--gate", gate.ToString(), "--feedback", "Say more."));

        var task = await LoadAsync(harness, runId);
        Assert.Equal(ExecutionStrategy.Adaptive, task.ExecutionStrategy);
        Assert.Equal(("claude-strong", "pi-small"), (task.PrimaryBinding!.Profile.Id.Value, task.WorkerBinding!.Profile.Id.Value));
        Assert.Equal(
            [(AgentSessionPurpose.Primary, "claude-strong"), (AgentSessionPurpose.Worker, "pi-small")],
            harness.Factory.Conversations!.Resumes.Select(r => (r.Request.Purpose, r.Request.Profile.Value)));
        Assert.Equal(2, harness.Factory.Runtime.StartRequests.Count);   // no agent of either role was started a second time
        Assert.Equal(2, task.Delegations.Length);
    }

    [Theory]
    [InlineData("--primary-profile")]
    [InlineData("--worker-profile")]
    public async Task A_selection_that_names_no_defined_profile_is_refused_and_nothing_stands_in_for_it(string option)
    {
        using var harness = NewHarness();

        Assert.Equal(2, await harness.RunAsync("run", "task", option, "ghost"));

        Assert.Contains("unknown_profile", harness.Error.ToString());
        Assert.Empty(harness.Factory.Runtime.StartRequests);
        Assert.Empty(new RunStore(harness.Home).ListRunIds());
    }

    // ---- only what the task needs is held to being launchable -------------------------------------------------------------------------------

    /// <summary>The selected Pi Worker, as unavailable as it can be: no program, and a model it would not accept.</summary>
    private static void MakeWorkerUnavailable(CliHarness harness)
    {
        harness.Factory.MissingHarnesses["pi"] = "Pi was not found";
        harness.Factory.UnlaunchableProfiles["pi-small"] = "model 'llama/small' is not accepted";
    }

    private static void RepairWorker(CliHarness harness)
    {
        harness.Factory.MissingHarnesses.Clear();
        harness.Factory.UnlaunchableProfiles.Clear();
    }

    [Theory]
    [InlineData("adaptive")]
    [InlineData("primary_only")]
    public async Task A_selected_Worker_that_cannot_be_launched_does_not_hold_up_a_task_that_may_never_need_it(string strategy)
    {
        using var harness = NewHarness(Config(strategy: strategy));
        MakeWorkerUnavailable(harness);

        Assert.Equal(0, await harness.RunAsync("run", "task"));

        var task = await LoadAsync(harness, harness.PrintedRunId());
        Assert.Equal([(AgentSessionPurpose.Primary, "claude-strong")], Starts(harness));
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.Equal("pi-small", task.WorkerBinding!.Profile.Id.Value);
        Assert.Empty(task.Delegations);
    }

    [Fact]
    public async Task Changes_may_be_requested_of_the_Primary_while_the_unused_Worker_cannot_be_launched()
    {
        using var harness = NewHarness(Config(acceptance: "human"));
        MakeWorkerUnavailable(harness);
        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();

        Assert.Equal(17, await harness.RunAsync("request-changes", runId.ToString(), "--gate", harness.PrintedGateId().ToString(), "--feedback", "Say more."));

        Assert.Single(harness.Factory.Runtime.StartRequests);
        Assert.Equal(AgentSessionPurpose.Primary, Assert.Single(harness.Factory.Conversations!.Resumes).Request.Purpose);
    }

    [Fact]
    public async Task A_delegation_to_a_Worker_that_cannot_be_launched_records_none_and_succeeds_once_it_can()
    {
        using var harness = NewHarness(delegatingTurns: [1, 2, 3]);
        MakeWorkerUnavailable(harness);

        Assert.Equal(36, await harness.RunAsync("run", "task"));

        var runId = harness.PrintedRunId();
        var output = harness.Out.ToString();
        Assert.Contains("BLOCKED - WORKER UNAVAILABLE", output);
        Assert.Contains("model 'llama/small' is not accepted", output);
        Assert.Equal([(AgentSessionPurpose.Primary, "claude-strong")], Starts(harness));
        Assert.Equal("claude-strong", ConversationProfile(harness, runId));
        Assert.Null(ConversationProfile(harness, runId, RunConversationStore.WorkerFileName));

        var blocked = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Blocked, blocked.WorkflowState);
        Assert.Empty(blocked.Delegations);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();
        Assert.Contains("it could not be started when the Primary delegated, so nothing was delegated", status);
        Assert.Contains("Execution: the Primary's; nothing is delegated", status);
        Assert.Contains($"aw continue {runId}", status);

        // Continuing before anything was repaired: the Primary is resumed, and what it delegates still starts nobody.
        Assert.Equal(36, await harness.RunAsync("continue", runId.ToString()));
        Assert.Empty((await LoadAsync(harness, runId)).Delegations);
        Assert.Single(harness.Factory.Runtime.StartRequests);

        RepairWorker(harness);
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));

        Assert.Equal([(AgentSessionPurpose.Primary, "claude-strong"), (AgentSessionPurpose.Worker, "pi-small")], Starts(harness));
        Assert.All(harness.Factory.Conversations!.Resumes, r => Assert.Equal(
            (AgentSessionPurpose.Primary, ScriptedConversations.FirstReference), (r.Request.Purpose, r.Conversation.Reference)));
        Assert.Equal(2, harness.Factory.Conversations.Resumes.Count);

        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.Single(task.Delegations);
    }

    [Fact]
    public async Task A_Worker_whose_delegation_is_active_must_be_launchable_to_continue_and_nothing_is_recorded_otherwise()
    {
        using var harness = NewHarness(delegatingTurns: 1);
        harness.Factory.Runtime.Turn = (turn, _, _) => Task.FromResult(turn == 1 ? AgentTurnOutcome.Done : new AgentTurnOutcome(AgentTurnStatus.Error, "model server unreachable"));
        Assert.Equal(14, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        var version = (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Version;
        MakeWorkerUnavailable(harness);

        Assert.Equal(2, await harness.RunAsync("continue", runId.ToString()));

        Assert.Contains("Pi was not found", harness.Error.ToString());
        Assert.Equal(version, (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Version);
    }

    [Fact]
    public async Task Required_delegation_with_a_Worker_that_cannot_be_launched_is_refused_before_anything_is_created()
    {
        using var harness = NewHarness(Config(strategy: "delegate_execution"));
        harness.Factory.UnlaunchableProfiles["pi-small"] = "model 'llama/small' is not accepted";

        Assert.Equal(2, await harness.RunAsync("run", "task"));

        Assert.Contains("unsupported_configuration", harness.Error.ToString());
        Assert.Contains("pi-small", harness.Error.ToString());
        Assert.Empty(harness.Factory.Runtime.StartRequests);
        Assert.Empty(new RunStore(harness.Home).ListRunIds());
    }

    [Fact]
    public async Task Required_delegation_without_the_Workers_program_is_refused_before_anything_is_created()
    {
        using var harness = NewHarness(Config(strategy: "delegate_execution"));
        harness.Factory.MissingHarnesses["pi"] = "Pi was not found";

        Assert.Equal(2, await harness.RunAsync("run", "task"));

        Assert.Contains("Pi was not found", harness.Error.ToString());
        Assert.Empty(new RunStore(harness.Home).ListRunIds());
    }

    [Theory]
    [InlineData("review", "reviewer")]
    [InlineData("prove", "prover")]
    public async Task A_judge_is_held_to_being_launchable_at_the_start_only_when_it_is_required(string stage, string role)
    {
        var config = Config($$"""{ "primary": "claude-strong", "{{role}}": "pi-small" }""");

        using (var optional = NewHarness(config))
        {
            MakeWorkerUnavailable(optional);
            Assert.Equal(0, await optional.RunAsync("run", "task"));
            Assert.Single(optional.Factory.Runtime.StartRequests);
        }

        using var required = NewHarness(config);
        MakeWorkerUnavailable(required);

        Assert.Equal(2, await required.RunAsync("run", "task", "--require", stage));

        Assert.Empty(required.Factory.Runtime.StartRequests);
        Assert.Empty(new RunStore(required.Home).ListRunIds());
    }

    [Fact]
    public async Task A_Primary_that_cannot_be_launched_refuses_the_task()
    {
        using var harness = NewHarness();
        harness.Factory.UnlaunchableProfiles["claude-strong"] = "model 'opus' is not accepted";

        Assert.Equal(2, await harness.RunAsync("run", "task"));

        Assert.Contains("unsupported_configuration", harness.Error.ToString());
        Assert.Empty(harness.Factory.Runtime.StartRequests);
    }

    [Fact]
    public async Task The_real_runtime_refuses_an_unlaunchable_Worker_only_when_a_session_of_it_is_wanted()
    {
        using var harness = NewHarness();
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(_ => null));
        var primary = new ProfileId("claude-strong");
        var worker = new ProfileId("pi-small");
        var bindings = new RunBindings(
            [
                new LaunchBinding(DirectPathRoles.PrimaryRoleId, primary, new ExecutionConfiguration("claude-code", null, null, "fingerprint")),
                new LaunchBinding(DirectPathRoles.WorkerRoleId, worker, new ExecutionConfiguration("pi", "llama/small", null, "fingerprint")),
            ],
            ExecutionStrategy.Adaptive);
        var project = ProjectResolver.Resolve(harness.Workspace, harness.Workspace);

        await using var host = factory.Create(project.Settings, new TaskId(Guid.NewGuid()), bindings, display: null);
        var refused = await Assert.ThrowsAsync<AgentRuntimeException>(
            () => host.Runtime.StartSessionAsync(new AgentSessionRequest(worker, harness.Workspace, "worker") { Purpose = AgentSessionPurpose.Worker }));

        Assert.Contains("profile 'pi-small' cannot be launched", refused.Message);
    }

    [Theory]
    [InlineData(ExecutionStrategy.Adaptive, true)]
    [InlineData(ExecutionStrategy.PrimaryOnly, false)]
    [InlineData(ExecutionStrategy.DelegateExecution, true)]
    public async Task The_real_runtime_prepares_a_Worker_launch_only_where_the_strategy_can_delegate(ExecutionStrategy strategy, bool workerCanRun)
    {
        using var harness = NewHarness();
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(_ => null));
        var primary = new ProfileId("claude-strong");
        var worker = new ProfileId("claude-small");
        var execution = new ExecutionConfiguration("claude-code", null, null, "fingerprint");
        var bindings = new RunBindings(
            [new LaunchBinding(DirectPathRoles.PrimaryRoleId, primary, execution), new LaunchBinding(DirectPathRoles.WorkerRoleId, worker, execution)],
            strategy);
        var project = ProjectResolver.Resolve(harness.Workspace, harness.Workspace);

        await using var host = factory.Create(project.Settings, new TaskId(Guid.NewGuid()), bindings, display: null);

        Assert.True(host.Signals!.CanSignal(primary, AgentSessionPurpose.Primary));
        Assert.Equal(workerCanRun, host.Signals.CanSignal(worker, AgentSessionPurpose.Worker));
    }

    [Fact]
    public void The_real_runtime_offers_a_Worker_a_review_recommendation_and_neither_a_Proof_Contract_nor_any_stage()
    {
        using var harness = NewHarness();
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(_ => null));
        var project = ProjectResolver.Resolve(harness.Workspace, harness.Workspace);

        var worker = factory.SessionOf(project.Settings, DirectPathRoles.WorkerRoleId, ExecutionStrategy.Adaptive).Evidence;

        Assert.True(worker.OfferReviewRequest);
        Assert.True(worker.OfferHandback);
        Assert.False(worker.OfferProveRequest);
        Assert.False(worker.OfferWhat);
        Assert.False(worker.OfferHow);
        Assert.False(worker.OfferReview);
        Assert.Null(worker.OfferDelegation);
    }

    [Theory]
    [InlineData(ExecutionStrategy.Adaptive, "primary", false, null)]
    [InlineData(ExecutionStrategy.Adaptive, "primary", true, null)]
    [InlineData(ExecutionStrategy.Adaptive, "worker", false, null)]
    [InlineData(ExecutionStrategy.Adaptive, "worker", true, null)]
    [InlineData(ExecutionStrategy.Adaptive, "reviewer", false, "read,grep,find,ls,bash,mcp__aw__*")]
    [InlineData(ExecutionStrategy.Adaptive, "prover", false, "read,grep,find,ls,bash,mcp__aw__*")]
    [InlineData(ExecutionStrategy.PrimaryOnly, "primary", false, null)]
    [InlineData(ExecutionStrategy.PrimaryOnly, "primary", true, null)]
    [InlineData(ExecutionStrategy.PrimaryOnly, "reviewer", false, "read,grep,find,ls,bash,mcp__aw__*")]
    [InlineData(ExecutionStrategy.PrimaryOnly, "prover", false, "read,grep,find,ls,bash,mcp__aw__*")]
    [InlineData(ExecutionStrategy.DelegateExecution, "primary", false, "read,grep,find,ls,mcp__aw__*")]
    [InlineData(ExecutionStrategy.DelegateExecution, "primary", true, "read,grep,find,ls,write,edit,mcp__aw__*")]
    [InlineData(ExecutionStrategy.DelegateExecution, "worker", false, null)]
    [InlineData(ExecutionStrategy.DelegateExecution, "worker", true, null)]
    [InlineData(ExecutionStrategy.DelegateExecution, "reviewer", false, "read,grep,find,ls,bash,mcp__aw__*")]
    [InlineData(ExecutionStrategy.DelegateExecution, "prover", false, "read,grep,find,ls,bash,mcp__aw__*")]
    public void Every_Pi_session_offered_the_task_context_is_launched_with_the_workflow_s_tools(ExecutionStrategy strategy, string role, bool keepsSpecification, string? toolList)
    {
        using var harness = NewHarness();
        var factory = new HerdrAgentRuntimeFactory(AppContext.BaseDirectory, new ExecutableLocator(_ => null), () => null, () => null, () => ["node", "cli.js"]);
        var project = ProjectResolver.Resolve(harness.Workspace, harness.Workspace);
        var binding = new LaunchBinding(new RoleId(role), new ProfileId("pi-small"), new ExecutionConfiguration("pi", "llama/small", "low", "fingerprint"));

        var launch = factory.LaunchOf(binding, factory.SessionOf(project.Settings, binding.Role, strategy, keepsSpecification));

        Assert.True(launch.Evidence!.OfferTaskContext);

        // No list means every tool Pi has, the workflow's included; a list keeps only what it names.
        if (toolList is null)
            Assert.DoesNotContain("--tools", launch.Argv);
        else
            Assert.Equal(toolList, launch.Argv[launch.Argv.ToList().IndexOf("--tools") + 1]);
    }

    // ---- the project's selections, as clients read and write them ------------------------------------------------------------------------

    [Fact]
    public async Task The_inspection_reports_the_selected_roles_and_the_default_strategy()
    {
        using var harness = NewHarness(Config(strategy: "delegate_execution"));

        var result = await harness.RunSeparatelyAsync("project", "inspect", "--workspace", harness.Workspace);

        using var reply = JsonDocument.Parse(result.Out);
        var project = reply.RootElement.GetProperty("project");
        Assert.Equal(2, project.GetProperty("configVersion").GetInt32());
        Assert.Equal("delegate_execution", project.GetProperty("executionStrategy").GetString());
        var roles = project.GetProperty("roles");
        Assert.Equal(("claude-strong", "pi-small"), (roles.GetProperty("primary").GetString(), roles.GetProperty("worker").GetString()));
    }

    [Fact]
    public async Task Initialising_a_project_writes_version_2_with_exactly_the_chosen_selections()
    {
        using var harness = new CliHarness(config: null);
        var request = Path.Combine(harness.Home, "init.json");
        File.WriteAllText(request, """
            {
              "toolchain": "custom",
              "profiles": [ { "id": "claude-strong", "harness": "claude-code" }, { "id": "pi-small", "harness": "pi", "model": "llama/small" } ],
              "roles": { "primary": "claude-strong", "worker": "pi-small" },
              "verification": [],
              "writable": ["src/**"],
              "acceptance": "human"
            }
            """);

        var result = await harness.RunSeparatelyAsync("project", "init", "--workspace", harness.Workspace, "--request-file", request);

        Assert.True(result.Exit == 0, result.Out + result.Error);
        var config = ProjectConfigParser.Parse(File.ReadAllText(ProjectConfigLocation.Of(harness.Workspace)));
        Assert.Equal(new RoleDefaults("claude-strong", "pi-small"), config.Roles);
        Assert.Equal(ExecutionStrategy.Adaptive, config.ExecutionStrategy);
    }

    // ---- a first attempt the runtime could not carry out -----------------------------------------------------------------------------

    [Fact]
    public async Task A_failed_first_attempt_is_retried_as_given_in_the_same_conversation_without_a_second_agent()
    {
        using var harness = NewHarness();
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(new AgentTurnOutcome(AgentTurnStatus.Error, "connect ECONNREFUSED 127.0.0.1:8080"));
        Assert.Equal(14, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();
        Assert.Contains("State: BLOCKED", status);
        Assert.Contains("The task as given (semantic revision 1)", status);
        Assert.Contains($"aw continue {runId}", status);

        // The person finishes the work by talking to the agent's own pane: nothing was listening, so the run stays BLOCKED and still offers the retry.
        Implement(harness.Workspace, 99);
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));
        using (var read = JsonDocument.Parse(harness.Out.ToString()))
        {
            Assert.Equal("blocked", read.RootElement.GetProperty("state").GetString(), ignoreCase: true);
            Assert.NotEqual(JsonValueKind.Null, read.RootElement.GetProperty("recovery").GetProperty("pendingWork").ValueKind);
        }

        harness.Factory.Runtime.Turn = (turn, workspace, _) =>
        {
            Implement(workspace, turn);
            return Task.FromResult(AgentTurnOutcome.Done);
        };
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));

        Assert.Contains("Continuing the task as given", harness.Out.ToString());
        var resume = Assert.Single(harness.Factory.Conversations!.Resumes);
        Assert.Equal(ScriptedConversations.FirstReference, resume.Conversation.Reference);
        Assert.Single(harness.Factory.Runtime.StartRequests);

        var task = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.Single(task.SemanticRevisions);
        Assert.Empty(task.GateDecisions);
    }

    [Fact]
    public async Task A_failed_Worker_turn_is_retried_in_the_Workers_own_conversation()
    {
        using var harness = NewHarness(delegatingTurns: 1);
        harness.Factory.Runtime.Turn = (turn, _, _) => Task.FromResult(turn == 1 ? AgentTurnOutcome.Done : new AgentTurnOutcome(AgentTurnStatus.Error, "model server unreachable"));
        Assert.Equal(14, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();

        harness.Factory.Runtime.Turn = (turn, workspace, _) =>
        {
            Implement(workspace, turn);
            return Task.FromResult(AgentTurnOutcome.Done);
        };
        Assert.Equal(0, await harness.RunAsync("continue", runId.ToString()));

        var resume = Assert.Single(harness.Factory.Conversations!.Resumes);
        Assert.Equal((AgentSessionPurpose.Worker, ScriptedConversations.WorkerReference), (resume.Request.Purpose, resume.Conversation.Reference));
        Assert.Equal(2, harness.Factory.Runtime.StartRequests.Count);
        Assert.Single((await LoadAsync(harness, runId)).Delegations);
    }
}
