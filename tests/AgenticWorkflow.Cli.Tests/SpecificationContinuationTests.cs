using System.Text.Json.Nodes;
using AgenticWorkflow.Application;
using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;
using AgenticWorkflow.Core.Roles;
using AgenticWorkflow.Execution.Local;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// A continuation of a task with a specification layout, over what is really kept between processes: a Git repository, the run's event store, its approved
/// snapshots and its <c>continuation.json</c>. The controller is composed here as <c>RunExecutor</c> composes it, over a layout the test names. Every artifact is
/// ignored by the project, so only what the persisted baseline lists can show what became of it.
/// </summary>
public sealed class SpecificationContinuationTests : IDisposable
{
    private const string CurrentSpec = "openspec/specs/auth/spec.md";
    private const string Change = "openspec/changes/add-login/";
    private const string Proposal = Change + "proposal.md";
    private const string Delta = Change + "specs/auth/spec.md";
    private const string Source = "src/Existing.txt";

    private static readonly SpecificationLayout Layout = new(activeChange: "add-login");
    private static readonly TaskId Run = new(Guid.Parse("0b6c1d6e-6f0a-4a53-9a1a-0f5c0a7d9b11"));

    private readonly CliHarness _harness = new();
    private readonly ScriptedRuntime _runtime = new();
    private readonly ScriptedSignals _signals = new();
    private readonly Queue<Action> _turns = new();
    private readonly CliServices _services;
    private readonly RunStore _store;

    public SpecificationContinuationTests()
    {
        _harness.Write(".gitignore", "openspec/\n");
        _harness.Git("add", "-A");
        _harness.Git("commit", "-q", "-m", "ignore specifications");

        foreach (var path in new[] { CurrentSpec, Proposal, Delta })
            _harness.Write(path, path + "\n");

        _services = _harness.Services();
        _store = new RunStore(_harness.Home);
        _runtime.Turn = (_, _, _) =>
        {
            if (_turns.TryDequeue(out var turn))
                turn();

            return Task.FromResult(AgentTurnOutcome.Done);
        };
    }

    public void Dispose() => _harness.Dispose();

    private string Full(string relative) => Path.Combine(_harness.Workspace, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Edit(string path) => _harness.Write(path, "edited\n");

    private void Delete(string path) => File.Delete(Full(path));

    private void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(to))!);
        File.Move(Full(from), Full(to));
    }

    private ContinuationBaselineStore Baselines() => new(_store, _services.Clock);

    private static DirectTaskDefinition Definition(CliHarness harness, SpecificationLayout? layout)
        => new(harness.Workspace, new ProfileId(CliHarness.DefaultProfile), new WorkspaceScope(), [], 1) { Specification = layout };

    private DirectPathRunner Runner(WorkflowTaskService tasks)
        => new(
            tasks,
            _runtime,
            _services.Workspace,
            _services.Verifier,
            conversations: new AgentConversationSupport(new ScriptedConversations(_runtime), new RunConversationStore(_store, _services.Clock)),
            clarifications: new AgentClarificationSupport(_signals, new ContinuationBaselineSink(Baselines()), new RunSpecificationSnapshotStore(_store), new RunUnjudgedTurnStore(_store, _services.Clock)),
            guard: _runtime,
            taskContext: new ScriptedTaskContext());

    /// <summary>The first stretch: the active change is authored and a WHAT proposed, then approved. Returns the gate the kept baseline belongs to.</summary>
    private async Task<GateId> WhatApprovedAsync()
    {
        Directory.CreateDirectory(_store.RunDirectory(Run));
        var tasks = await _store.OpenNewAsync(Run, CancellationToken.None);
        var created = await tasks.CreateAsync(Run, "Add a login.", CompletionBoundary.WorkingTree, AcceptanceRequirement.HumanRequired, whatRequired: true, howRequired: true);
        var capabilities = IdentifierSet<ProfileCapability>.Of(DirectPathRoles.Primary.RequiredCapabilities);
        var profile = new Profile(new ProfileId(CliHarness.DefaultProfile), capabilities);
        await tasks.BindRoleAsync(created.Snapshot, DirectPathRoles.Primary, profile, new ExecutionConfiguration("claude-code", null, null, "fingerprint"));

        _turns.Enqueue(() => Edit(Proposal));
        _signals.WhatByTurn[1] = new AgentWhatSignal([CurrentSpec], null, [new AgentSurfaceDecision("Do users log in?", Proposal)]);

        var result = await Runner(tasks).RunAsync(Run, Definition(_harness, Layout));

        Assert.True(result.Status == DirectRunStatus.AwaitingWhat, result.Reason);
        var gate = (await tasks.LoadAsync(Run)).Task.PendingGate!.Id;
        await new WhatService(tasks, _services.SpecificationDocuments, new RunSpecificationSnapshotStore(_store)).ApproveAsync(Run, gate, _harness.Workspace);

        return gate;
    }

    /// <summary>The next process: it reads the baseline from disk, lets the agent <paramref name="write"/>, and receives its HOW proposal.</summary>
    private async Task<DirectRunResult> ContinueAsync(GateId gate, Action write, SpecificationLayout? layout = null, ImplementationState? instead = null)
    {
        var (baseline, problem) = Baselines().Find(Run, gate);
        Assert.Null(problem);

        _turns.Enqueue(write);
        _signals.HowByTurn[2] = new AgentHowSignal([], null, [new AgentSurfaceDecision("Add it in one place?", Change + "specs/feature/design.md")]);

        var tasks = await _store.OpenExistingAsync(Run, CancellationToken.None);

        return await Runner(tasks).ContinueAfterHumanInputAsync(Run, Definition(_harness, layout ?? Layout), instead ?? baseline!);
    }

    [Theory]
    [InlineData("specs/feature/design.md")]
    [InlineData("tasks.md")]
    public async Task What_the_approved_WHAT_does_not_hold_is_still_authored_across_the_approval(string file)
    {
        var gate = await WhatApprovedAsync();

        var result = await ContinueAsync(gate, () =>
        {
            Edit(Change + file);
            Edit(Change + "specs/feature/design.md");   // what is proposed in the turn is a design
        });

        Assert.Equal(DirectRunStatus.AwaitingHow, result.Status);
    }

    [Theory]
    [InlineData("edit", "(" + CurrentSpec + ")")]
    [InlineData("delete", "(" + CurrentSpec + ")")]
    [InlineData("rename", "(" + CurrentSpec + ", openspec/specs/login/spec.md)")]
    [InlineData("accept", "(" + Delta + ", openspec/specs/login/spec.md)")]
    [InlineData("implement", "(" + Source + ")")]
    [InlineData("edit the proposal", "(" + Proposal + ")")]
    [InlineData("edit approved", "(" + Delta + ")")]
    [InlineData("delete approved", "(" + Delta + ")")]
    [InlineData("rename approved", "(" + Delta + ", " + Change + "specs/login/spec.md)")]
    public async Task Anything_else_changed_across_the_approval_is_still_detected(string write, string named)
    {
        var gate = await WhatApprovedAsync();

        var result = await ContinueAsync(gate, () =>
        {
            switch (write)
            {
                case "edit": Edit(CurrentSpec); break;
                case "delete": Delete(CurrentSpec); break;
                case "rename": Move(CurrentSpec, "openspec/specs/login/spec.md"); break;
                case "accept": Move(Delta, "openspec/specs/login/spec.md"); break;
                case "edit the proposal": _harness.Write(Proposal, "another requirement\n"); break;
                case "edit approved": Edit(Delta); break;
                case "delete approved": Delete(Delta); break;
                case "rename approved": Move(Delta, Change + "specs/login/spec.md"); break;
                default: Edit(Source); break;
            }
        });

        Assert.Equal(DirectRunStatus.HowStageViolation, result.Status);
        Assert.EndsWith(named, result.Reason, StringComparison.Ordinal);
    }

    private JsonObject ReadBaselineFile() => JsonNode.Parse(File.ReadAllText(Baselines().PathOf(Run)))!.AsObject();

    private void RewriteBaselineFile(Action<JsonObject> change)
    {
        var record = ReadBaselineFile();
        change(record);
        File.WriteAllText(Baselines().PathOf(Run), record.ToJsonString());
    }

    [Fact]
    public async Task The_kept_baseline_lists_the_artifacts_by_identity_and_holds_no_content()
    {
        var gate = await WhatApprovedAsync();

        var kept = Baselines().Find(Run, gate).Baseline!.Specification!;

        Assert.Equal("add-login", kept.Layout.ActiveChange);
        Assert.Equal([Proposal, Delta, CurrentSpec], kept.Artifacts.Select(a => a.Path));
        Assert.Equal(GitImplementationStateProvider.ContentDigest(System.Text.Encoding.UTF8.GetBytes(CurrentSpec + "\n")), kept.Find(CurrentSpec)!.Content.BytesDigest);
        Assert.DoesNotContain(CurrentSpec + "\\n", File.ReadAllText(Baselines().PathOf(Run)));
    }

    [Theory]
    [InlineData("an artifact is missing")]
    [InlineData("an artifact has another content")]
    [InlineData("an artifact has another path")]
    [InlineData("a digest is not one")]
    [InlineData("a path is no artifact")]
    [InlineData("the change is another")]
    [InlineData("the list is gone")]
    [InlineData("the version is older")]
    public async Task A_baseline_whose_artifacts_cannot_be_trusted_is_not_used(string damage)
    {
        var gate = await WhatApprovedAsync();

        RewriteBaselineFile(record =>
        {
            var specification = record["specification"]!.AsObject();
            var artifacts = specification["artifacts"]!.AsArray();

            switch (damage)
            {
                case "an artifact is missing": artifacts.RemoveAt(0); break;
                case "an artifact has another content": artifacts[0]!["bytesDigest"] = "sha256:" + new string('0', 64); break;
                case "an artifact has another path": artifacts[0]!["path"] = Change + "specs/feature/design.md"; break;
                case "a digest is not one": artifacts[0]!["textDigest"] = "unknown"; break;
                case "a path is no artifact": artifacts[0]!["path"] = Source; break;
                case "the change is another": specification["activeChange"] = "add-logout"; break;
                case "the list is gone": specification.Remove("artifacts"); break;
                default: record["baselineVersion"] = 1; break;
            }
        });

        var (baseline, problem) = Baselines().Find(Run, gate);

        Assert.Null(baseline);
        Assert.Contains(ContinuationBaselineStore.FileName, problem);
    }

    [Theory]
    [InlineData("absent", "specification_baseline_unavailable")]
    [InlineData("of another change", "specification_layout_mismatch")]
    public async Task A_continuation_whose_baseline_or_layout_is_not_the_tasks_does_not_start(string artifacts, string reason)
    {
        var gate = await WhatApprovedAsync();
        var layout = artifacts == "absent" ? Layout : new SpecificationLayout(activeChange: "add-logout");

        if (artifacts == "absent")
            RewriteBaselineFile(record => record.Remove("specification"));

        var prompts = _runtime.Prompts.Count;

        var result = await ContinueAsync(gate, () => { }, layout);

        Assert.Equal(DirectRunStatus.Rejected, result.Status);
        Assert.StartsWith(reason, result.Reason, StringComparison.Ordinal);
        Assert.Equal(prompts, _runtime.Prompts.Count);
    }
}
