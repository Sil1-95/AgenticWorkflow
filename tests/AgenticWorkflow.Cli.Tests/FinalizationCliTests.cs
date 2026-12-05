using System.Text;
using System.Text.Json;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Execution.Local;

namespace AgenticWorkflow.Cli.Tests;

/// <summary>
/// M7 through the real CLI composition over a disposable real workspace: when a change-based task is accepted, the controller (and nothing else) promotes the accepted
/// effective WHAT and HOW into the current specifications and archives the change, as one finalization that is previewed first, bound by the acceptance, and never
/// leaves the project half-finalized. Only the agent runtime is scripted.
/// </summary>
public sealed partial class FinalizationCliTests
{
    private const string BaseSpec = "# feature Specification\n\n## Purpose\n\nThe feature.\n\n## Requirements\n\n### Requirement: Symbol\n\nThe symbol SHALL be present under src/.\n\n#### Scenario: Present\n\n- **WHEN** built\n- **THEN** it is there\n\n### Requirement: Legacy\n\nThe legacy path SHALL work.\n";
    private const string BaseDesign = "# Current design\n\nOne helper writes the symbol.\n";
    private const string Delta = "## ADDED Requirements\n\n### Requirement: Logging\n\nThe feature SHALL log.\n\n## MODIFIED Requirements\n\n### Requirement: Symbol\n\nThe symbol SHALL be present under src/ and exported.\n\n## REMOVED Requirements\n\n### Requirement: Legacy\n";

    private const string SpecPath = "openspec/specs/feature/spec.md";
    private const string DesignPath = "openspec/specs/feature/design.md";

    private static CliHarness NewHarness(Action<CliHarness>? seed = null, string acceptance = "human")
    {
        var harness = new CliHarness(CliHarness.ValidConfig(acceptance: acceptance));
        harness.Factory.Conversations = new ScriptedConversations(harness.Factory.Runtime);
        harness.Factory.Signals = new ScriptedSignals();

        if (seed is not null)
        {
            seed(harness);
            harness.Git("add", "-A");
            harness.Git("commit", "-q", "-m", "seed");
        }

        return harness;
    }

    private static Func<int, string, CancellationToken, Task<AgentTurnOutcome>> Implements()
        => (_, workspace, _) =>
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Feature.txt"), CliHarness.Symbol + "\n");

            return Task.FromResult(AgentTurnOutcome.Done);
        };

    /// <summary>The turn that proposes: the agent writes these files of its change (a path relative to the change's directory) and implements nothing.</summary>
    private static Func<int, string, CancellationToken, Task<AgentTurnOutcome>> Authors(CliHarness harness, params (string File, string Content)[] files)
        => (_, workspace, _) =>
        {
            if (ScriptedWhat.FindChange(harness.Factory.Runtime.Prompts) is { } change)
            {
                foreach (var (file, content) in files)
                {
                    var path = Path.Combine(workspace, change.Replace('/', Path.DirectorySeparatorChar), file.Replace('/', Path.DirectorySeparatorChar));

                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                    if (!File.Exists(path))
                        File.WriteAllText(path, content);
                }
            }

            return Task.FromResult(AgentTurnOutcome.Done);
        };

    private static AgentWhatSignal What(params string[] baseSpecs) => new(baseSpecs, "In short", [new AgentSurfaceDecision("Expose the symbol?", ScriptedWhat.Proposal)]);

    private static AgentHowSignal How(params string[] baseDesigns) => new(baseDesigns, "Design", [new AgentSurfaceDecision("Single helper?", ScriptedHow.Design)]);

    private static async Task<WorkflowTask> LoadAsync(CliHarness harness, TaskId runId)
        => (await (await new RunStore(harness.Home).OpenExistingAsync(runId, CancellationToken.None)).LoadAsync(runId)).Task;

    private static string Read(CliHarness harness, string relative) => File.ReadAllText(Path.Combine(harness.Workspace, relative.Replace('/', Path.DirectorySeparatorChar)));

    private static bool Exists(CliHarness harness, string relative)
        => File.Exists(Path.Combine(harness.Workspace, relative.Replace('/', Path.DirectorySeparatorChar))) || Directory.Exists(Path.Combine(harness.Workspace, relative.Replace('/', Path.DirectorySeparatorChar)));

    private static string ChangeOf(TaskId runId) => $"openspec/changes/aw-{runId.Value:N}";

    private static string ArchiveOf(TaskId runId) => $"openspec/changes/archive/aw-{runId.Value:N}";

    /// <summary>Every file under <c>openspec</c> as relative path and text, with the run's change name made generic, to compare two workspaces.</summary>
    private static SortedDictionary<string, string> Snapshot(CliHarness harness, TaskId? runId = null)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var root = Path.Combine(harness.Workspace, "openspec");

        if (!Directory.Exists(root))
            return result;

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(harness.Workspace, file).Replace('\\', '/');
            var text = File.ReadAllText(file);

            if (runId is { } id)
            {
                relative = relative.Replace($"aw-{id.Value:N}", "aw-{change}", StringComparison.Ordinal);
                text = text.Replace(id.ToString(), "{run}", StringComparison.Ordinal).Replace(id.Value.ToString("N"), "{change}", StringComparison.Ordinal);
            }

            result[relative] = Path.GetFileName(file) == LocalSpecificationFinalizer.ReceiptName ? "{receipt}" : text;
        }

        return result;
    }

    /// <summary>A WHAT-only run (with the change's own files) approved up to the ACCEPT gate. Returns the run and the ACCEPT gate.</summary>
    private static async Task<(TaskId RunId, GateId Gate)> WhatAtAcceptAsync(CliHarness harness, string[] baseSpecs, params (string File, string Content)[] files)
    {
        harness.Factory.Signals!.WhatByTurn[1] = What(baseSpecs);
        harness.Factory.Runtime.Turn = Authors(harness, files);

        Assert.Equal(20, await harness.RunAsync("run", "task", "--require", "what"));

        var runId = harness.PrintedRunId();
        var what = harness.PrintedWhatId();
        harness.ResetOutput();

        harness.Factory.Runtime.Turn = Implements();
        Assert.Equal(17, await harness.RunAsync("approve", runId.ToString(), "--gate", what.ToString()));
        harness.ResetOutput();

        return (runId, await AcceptGateAsync(harness, runId));
    }

    private static async Task<GateId> AcceptGateAsync(CliHarness harness, TaskId runId)
    {
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));

        var gate = harness.PrintedGateId();
        harness.ResetOutput();

        return gate;
    }

    private static async Task<(TaskId RunId, GateId Gate)> HowAtAcceptAsync(CliHarness harness, string[] baseDesigns, params (string File, string Content)[] files)
    {
        harness.Factory.Signals!.HowByTurn[1] = How(baseDesigns);
        harness.Factory.Runtime.Turn = Authors(harness, files);

        Assert.Equal(22, await harness.RunAsync("run", "task", "--require", "how"));

        var runId = harness.PrintedRunId();
        var how = harness.PrintedWhatId();
        harness.ResetOutput();

        harness.Factory.Runtime.Turn = Implements();
        Assert.Equal(17, await harness.RunAsync("approve", runId.ToString(), "--gate", how.ToString()));
        harness.ResetOutput();

        return (runId, await AcceptGateAsync(harness, runId));
    }

    private static async Task<(TaskId RunId, GateId Gate)> WhatAndHowAtAcceptAsync(CliHarness harness, string[] baseSpecs, string[] baseDesigns, params (string File, string Content)[] files)
    {
        harness.Factory.Signals!.WhatByTurn[1] = What(baseSpecs);
        harness.Factory.Signals.HowByTurn[2] = How(baseDesigns);
        harness.Factory.Runtime.Turn = Authors(harness, files);

        Assert.Equal(20, await harness.RunAsync("run", "task", "--require", "what,how"));

        var runId = harness.PrintedRunId();
        var what = harness.PrintedWhatId();
        harness.ResetOutput();

        Assert.Equal(22, await harness.RunAsync("approve", runId.ToString(), "--gate", what.ToString()));

        var how = harness.PrintedWhatId();
        harness.ResetOutput();

        harness.Factory.Runtime.Turn = Implements();
        Assert.Equal(17, await harness.RunAsync("approve", runId.ToString(), "--gate", how.ToString()));
        harness.ResetOutput();

        return (runId, await AcceptGateAsync(harness, runId));
    }

    private static async Task<JsonElement> FinalizationOfAsync(CliHarness harness, TaskId runId)
    {
        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));

        using var document = JsonDocument.Parse(harness.Out.ToString());

        return document.RootElement.GetProperty("operational").GetProperty("finalization").Clone();
    }

    /// <summary>Accepts naming the preview the person was shown: what the cockpit and the controller do for them, and what a person types after reading the status.</summary>
    private static async Task<int> AcceptShownAsync(CliHarness harness, TaskId runId, GateId gate)
    {
        var shown = await FingerprintAsync(harness, runId);
        harness.ResetOutput();

        return await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown);
    }

    private static async Task<string> FingerprintAsync(CliHarness harness, TaskId runId) => (await FinalizationOfAsync(harness, runId)).GetProperty("fingerprint").GetString()!;

    private static (string File, string Content)[] ChangeFiles(string delta = Delta)
        => [("specs/feature/spec.md", delta), ("tasks.md", "- [ ] do it\n"), (".openspec.yaml", "schema: spec-driven\n")];

    private static void SeedSpec(CliHarness harness)
    {
        harness.Write(SpecPath, BaseSpec);
        harness.Write(DesignPath, BaseDesign);
        harness.Write("openspec/specs/other/spec.md", "# other Specification\n\n## Requirements\n\n### Requirement: Other\n\nOther SHALL hold.\n");
    }

    // ---- WHAT only -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_WHAT_only_task_promotes_the_effective_WHAT_archives_the_change_and_leaves_the_current_HOW_and_other_specifications_alone()
    {
        using var harness = NewHarness(SeedSpec);
        var (runId, gate) = await WhatAtAcceptAsync(harness, [SpecPath], ChangeFiles());

        var exit = await AcceptShownAsync(harness, runId, gate);

        Assert.Equal(0, exit);
        var effective = Read(harness, SpecPath);
        Assert.Contains("### Requirement: Symbol\n\nThe symbol SHALL be present under src/ and exported.", effective.Replace("\r\n", "\n"));
        Assert.Contains("### Requirement: Logging", effective);
        Assert.DoesNotContain("Legacy", effective);
        Assert.DoesNotContain("ADDED Requirements", effective);
        Assert.Contains("## Purpose", effective);
        Assert.Equal(BaseDesign, Read(harness, DesignPath));
        Assert.Contains("Other SHALL hold.", Read(harness, "openspec/specs/other/spec.md"));

        Assert.False(Exists(harness, ChangeOf(runId)));
        Assert.True(Exists(harness, $"{ArchiveOf(runId)}/proposal.md"));
        Assert.True(Exists(harness, $"{ArchiveOf(runId)}/specs/feature/spec.md"));
        Assert.True(Exists(harness, $"{ArchiveOf(runId)}/tasks.md"));
        Assert.True(Exists(harness, $"{ArchiveOf(runId)}/.openspec.yaml"));
        Assert.True(Exists(harness, $"{ArchiveOf(runId)}/{LocalSpecificationFinalizer.ReceiptName}"));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);

        var output = harness.Out.ToString();
        Assert.Contains("COMPLETED", output);
        Assert.Contains("Specifications finalized by the controller", output);
        Assert.Contains(SpecPath, output);
        Assert.DoesNotContain(DesignPath, output);
    }

    [Fact]
    public async Task A_new_capability_is_created_from_the_change_alone_with_the_added_requirements()
    {
        using var harness = NewHarness();
        var (runId, gate) = await WhatAtAcceptAsync(harness, [], [("specs/feature/spec.md", "## ADDED Requirements\n\n### Requirement: Symbol\n\nThe symbol SHALL be present.\n")]);

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));

        Assert.Equal("# feature Specification\n\n## Requirements\n\n### Requirement: Symbol\n\nThe symbol SHALL be present.\n", Read(harness, SpecPath).Replace("\r\n", "\n"));
        Assert.False(Exists(harness, DesignPath));
    }

    // ---- HOW only --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_HOW_only_task_promotes_the_accepted_design_over_the_current_design_it_names_and_manufactures_no_WHAT()
    {
        using var harness = NewHarness(h => h.Write(DesignPath, BaseDesign));
        var (runId, gate) = await HowAtAcceptAsync(harness, [DesignPath]);

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));

        Assert.Equal(Read(harness, $"{ArchiveOf(runId)}/specs/feature/design.md"), Read(harness, DesignPath));
        Assert.Contains("Detail only the design file states", Read(harness, DesignPath));
        Assert.False(Exists(harness, SpecPath));
        Assert.False(Exists(harness, ChangeOf(runId)));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    [Fact]
    public async Task A_HOW_only_task_for_a_capability_without_any_current_artifact_creates_its_design_and_makes_up_no_WHAT()
    {
        using var harness = NewHarness();
        var (runId, gate) = await HowAtAcceptAsync(harness, []);

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains($"HOW  create  {DesignPath}", harness.Out.ToString());

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));

        Assert.Contains("Detail only the design file states", Read(harness, DesignPath));
        Assert.False(Exists(harness, SpecPath));
        Assert.False(Exists(harness, ChangeOf(runId)));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    private const string OtherDesignPath = "openspec/specs/other/design.md";
    private const string OtherDesignText = "# Other design\n\nOther is untouched by this change.\n";

    [Fact]
    public async Task A_multi_capability_HOW_promotes_each_design_only_to_its_own_capability()
    {
        using var harness = NewHarness(h =>
        {
            h.Write(DesignPath, BaseDesign);
            h.Write(OtherDesignPath, OtherDesignText);
            h.Write("openspec/specs/unrelated/design.md", "# Unrelated design\n");
        });
        var (runId, gate) = await HowAtAcceptAsync(harness, [], ("specs/other/design.md", "# Other design\n\nOther now keeps a queue.\n"));

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var preview = harness.Out.ToString();
        Assert.Contains($"HOW  replace {DesignPath}", preview);
        Assert.Contains($"HOW  replace {OtherDesignPath}", preview);
        Assert.Contains("1 other current specification file(s) are not touched.", preview);

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));

        Assert.Contains("Detail only the design file states", Read(harness, DesignPath));
        Assert.DoesNotContain("Other now keeps a queue", Read(harness, DesignPath));    // nothing of one design is copied into another capability
        Assert.Equal("# Other design\n\nOther now keeps a queue.\n", Read(harness, OtherDesignPath).Replace("\r\n", "\n"));
        Assert.Equal("# Unrelated design\n", Read(harness, "openspec/specs/unrelated/design.md").Replace("\r\n", "\n"));   // a capability the HOW does not name stays as it is
        Assert.False(Exists(harness, SpecPath));

        // every capability design of the change is archived with it, and the archive is no current design
        Assert.True(Exists(harness, $"{ArchiveOf(runId)}/specs/feature/design.md"));
        Assert.True(Exists(harness, $"{ArchiveOf(runId)}/specs/other/design.md"));
        var documents = await new CliHarnessReader(harness).ReadAsync(runId);
        Assert.DoesNotContain(documents, d => d.Path.Contains("archive", StringComparison.Ordinal));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    [Fact]
    public async Task A_design_dependency_is_checked_for_drift_but_never_promoted()
    {
        using var harness = NewHarness(h =>
        {
            h.Write(DesignPath, BaseDesign);
            h.Write(OtherDesignPath, OtherDesignText);
        });
        var (runId, gate) = await HowAtAcceptAsync(harness, [OtherDesignPath]);
        var proposed = (await LoadAsync(harness, runId)).ApprovedHow!.Artifacts;

        Assert.Equal(["feature"], proposed.Targets.Select(t => t.Capability));
        Assert.Equal([OtherDesignPath], proposed.Dependencies.Select(a => a.Path));

        // a dependency that moved after the approval is no longer what the design was made with
        harness.Write(OtherDesignPath, OtherDesignText + "\nSomeone changed this.\n");
        var before = Snapshot(harness);

        Assert.Equal(18, await AcceptShownAsync(harness, runId, gate));

        Assert.Equal(before, Snapshot(harness));
        Assert.Equal(WorkflowState.AwaitingHuman, (await LoadAsync(harness, runId)).WorkflowState);
        harness.Write(OtherDesignPath, OtherDesignText);
        harness.ResetOutput();

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));
        Assert.Equal(OtherDesignText, Read(harness, OtherDesignPath).Replace("\r\n", "\n"));   // read, never promoted
        Assert.Contains("Detail only the design file states", Read(harness, DesignPath));
    }

    [Fact]
    public async Task A_current_design_of_the_target_that_changed_after_the_approval_refuses_ACCEPT_and_is_not_overwritten()
    {
        using var harness = NewHarness(h => h.Write(DesignPath, BaseDesign));
        var (runId, gate) = await HowAtAcceptAsync(harness, []);
        harness.Write(DesignPath, BaseDesign + "\nConcurrent edit.\n");
        var before = Snapshot(harness);

        Assert.Equal(18, await AcceptShownAsync(harness, runId, gate));

        Assert.Equal(before, Snapshot(harness));
        Assert.Contains("Concurrent edit.", Read(harness, DesignPath));
        Assert.True(Exists(harness, ChangeOf(runId)));
    }

    [Fact]
    public async Task A_design_that_appeared_for_a_capability_the_HOW_designed_as_new_is_not_overwritten()
    {
        using var harness = NewHarness();
        var (runId, gate) = await HowAtAcceptAsync(harness, []);
        harness.Write(DesignPath, BaseDesign);
        var before = Snapshot(harness);

        Assert.Equal(18, await AcceptShownAsync(harness, runId, gate));

        Assert.Equal(before, Snapshot(harness));
        Assert.Equal(BaseDesign, Read(harness, DesignPath).Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task A_WHAT_and_HOW_task_whose_HOW_covers_only_a_subset_of_the_WHAT_capabilities_promotes_only_those_designs()
    {
        using var harness = NewHarness(h =>
        {
            SeedSpec(h);
            h.Write(OtherDesignPath, OtherDesignText);
        });
        var (runId, gate) = await WhatAndHowAtAcceptAsync(
            harness,
            [SpecPath, "openspec/specs/other/spec.md"],
            [],
            [.. ChangeFiles(), ("specs/other/spec.md", "## MODIFIED Requirements\n\n### Requirement: Other\n\nOther SHALL hold, and be logged.\n")]);

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));

        Assert.Contains("be logged", Read(harness, "openspec/specs/other/spec.md"));   // the WHAT of both capabilities is promoted
        Assert.Contains("Detail only the design file states", Read(harness, DesignPath));
        Assert.Equal(OtherDesignText, Read(harness, OtherDesignPath).Replace("\r\n", "\n"));   // the HOW did not design 'other'
    }

    [Fact]
    public async Task A_requirement_renamed_as_a_removal_and_an_addition_finalizes()
    {
        using var harness = NewHarness(SeedSpec);
        var rename = "## REMOVED Requirements\n\n### Requirement: Legacy\n\n## ADDED Requirements\n\n### Requirement: Modern\n\nThe modern path SHALL work.\n";
        var (runId, gate) = await WhatAtAcceptAsync(harness, [SpecPath], [("specs/feature/spec.md", rename)]);

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));

        var effective = Read(harness, SpecPath);
        Assert.DoesNotContain("Requirement: Legacy", effective);
        Assert.Contains("### Requirement: Modern", effective);
        Assert.Contains("### Requirement: Symbol", effective);
    }

    // ---- WHAT + HOW ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_WHAT_and_HOW_task_promotes_both_with_the_HOW_still_resting_on_exactly_the_approved_WHAT()
    {
        using var harness = NewHarness(SeedSpec);
        var (runId, gate) = await WhatAndHowAtAcceptAsync(harness, [SpecPath], [], ChangeFiles());
        var before = await LoadAsync(harness, runId);

        Assert.Equal(before.ApprovedWhat!.Artifacts.Identity, before.ApprovedHow!.Artifacts.Basis.What!.Set);

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));

        Assert.Contains("### Requirement: Logging", Read(harness, SpecPath));
        Assert.Contains("Detail only the design file states", Read(harness, DesignPath));
        Assert.DoesNotContain("One helper writes the symbol", Read(harness, DesignPath));
        Assert.True(Exists(harness, $"{ArchiveOf(runId)}/specs/feature/design.md"));
        Assert.Contains("Other SHALL hold.", Read(harness, "openspec/specs/other/spec.md"));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    // ---- no specification change -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_artifactless_task_is_accepted_as_before_with_no_preview_and_no_specification_workspace()
    {
        using var harness = NewHarness();
        harness.Factory.Runtime.Turn = Implements();

        Assert.Equal(17, await harness.RunAsync("run", "task"));
        var runId = harness.PrintedRunId();
        var gate = harness.PrintedGateId();
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.DoesNotContain("On ACCEPT", harness.Out.ToString());
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString(), "--json"));
        using (var document = JsonDocument.Parse(harness.Out.ToString()))
            Assert.False(document.RootElement.GetProperty("operational").TryGetProperty("finalization", out var present) && present.ValueKind != JsonValueKind.Null);

        harness.ResetOutput();
        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString()));

        Assert.DoesNotContain("Specifications finalized", harness.Out.ToString());
        Assert.False(Exists(harness, "openspec"));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    // ---- the preview and ACCEPT's binding to it --------------------------------------------------------------------------------

    [Fact]
    public async Task The_preview_lists_what_will_be_promoted_created_archived_and_untouched_and_writes_nothing()
    {
        using var harness = NewHarness(SeedSpec);
        var (runId, gate) = await WhatAndHowAtAcceptAsync(harness, [SpecPath], [], ChangeFiles());
        var before = Snapshot(harness);

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var text = harness.Out.ToString();

        Assert.Contains("On ACCEPT", text);
        Assert.Contains($"WHAT replace {SpecPath}", text);
        Assert.Contains($"HOW  replace {DesignPath}", text);
        Assert.Contains($"Archives the change: {ChangeOf(runId)} -> {ArchiveOf(runId)}", text);
        Assert.Contains("1 other current specification file(s) are not touched.", text);
        Assert.Contains($"aw accept {runId} --gate {gate} --finalization finalization-sha256:", text);
        Assert.DoesNotContain("BLOCKED", text);

        var json = await FinalizationOfAsync(harness, runId);
        Assert.Equal("ready", json.GetProperty("status").GetString());
        Assert.Equal(ChangeOf(runId), json.GetProperty("change").GetString());
        Assert.Equal(ArchiveOf(runId), json.GetProperty("archiveTo").GetString());
        Assert.Equal(1, json.GetProperty("unaffectedCount").GetInt32());
        var files = json.GetProperty("files").EnumerateArray().Select(f => (f.GetProperty("path").GetString(), f.GetProperty("role").GetString(), f.GetProperty("action").GetString())).ToArray();
        Assert.Equal([(DesignPath, "how", "replace"), (SpecPath, "what", "replace")], files);

        Assert.Equal(before, Snapshot(harness));
        Assert.True(Exists(harness, ChangeOf(runId)));
        Assert.False(Exists(harness, ArchiveOf(runId)));
        Assert.Equal(await FingerprintAsync(harness, runId), await FingerprintAsync(harness, runId));
    }

    [Fact]
    public async Task The_preview_says_a_new_capability_is_created()
    {
        using var harness = NewHarness();
        var (runId, _) = await WhatAtAcceptAsync(harness, [], [("specs/feature/spec.md", "## ADDED Requirements\n\n### Requirement: Symbol\n\nThe symbol SHALL be present.\n")]);

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));

        Assert.Contains($"WHAT create  {SpecPath}", harness.Out.ToString());
        Assert.Contains("No other current specification files exist.", harness.Out.ToString());
    }

    [Fact]
    public async Task Accepting_names_the_preview_it_was_shown_and_is_refused_against_any_other()
    {
        using var harness = NewHarness(SeedSpec);
        var (runId, gate) = await WhatAtAcceptAsync(harness, [SpecPath], ChangeFiles());
        var shown = await FingerprintAsync(harness, runId);
        var before = Snapshot(harness);
        harness.ResetOutput();

        var exit = await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", "finalization-sha256:" + new string('0', 64));

        Assert.Equal(18, exit);
        Assert.Contains("not what you were shown", harness.Error.ToString());
        Assert.Equal(before, Snapshot(harness));
        Assert.Equal(WorkflowState.AwaitingHuman, (await LoadAsync(harness, runId)).WorkflowState);
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    [Fact]
    public async Task A_preview_that_went_stale_through_a_file_the_working_tree_does_not_show_is_refused_by_the_binding()
    {
        using var harness = NewHarness(h =>
        {
            SeedSpec(h);
            h.Write(".gitignore", "openspec/specs/extra/\n");
        });
        var (runId, gate) = await WhatAtAcceptAsync(harness, [SpecPath], ChangeFiles());
        var shown = await FingerprintAsync(harness, runId);

        // a current specification Git ignores appears: the working tree is unchanged, but what accepting leaves untouched is not what was shown
        harness.Write("openspec/specs/extra/spec.md", "# extra Specification\n\n## Requirements\n\n### Requirement: Extra\n\nExtra SHALL hold.\n");
        harness.ResetOutput();

        Assert.NotEqual(shown, await FingerprintAsync(harness, runId));
        Assert.Equal(18, await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown));
        Assert.Contains("not what you were shown", harness.Error.ToString());
        Assert.True(Exists(harness, ChangeOf(runId)));
        Assert.Equal(WorkflowState.AwaitingHuman, (await LoadAsync(harness, runId)).WorkflowState);
    }

    // ---- stale base, drift and conflicts: fail closed ---------------------------------------------------------------------------

    [Fact]
    public async Task A_change_file_that_drifted_after_the_approval_refuses_ACCEPT_and_promotes_nothing()
    {
        using var harness = NewHarness(SeedSpec);
        var (runId, gate) = await WhatAtAcceptAsync(harness, [SpecPath], ChangeFiles());
        File.AppendAllText(Path.Combine(harness.Workspace, ChangeOf(runId).Replace('/', Path.DirectorySeparatorChar), "proposal.md"), "\nSlipped in.\n");
        var before = Snapshot(harness);

        Assert.Equal(18, await AcceptShownAsync(harness, runId, gate));

        Assert.Equal(before, Snapshot(harness));
        Assert.Equal(WorkflowState.AwaitingHuman, (await LoadAsync(harness, runId)).WorkflowState);
    }

    [Fact]
    public async Task A_current_specification_that_changed_after_the_approval_refuses_ACCEPT_and_is_not_overwritten()
    {
        using var harness = NewHarness(SeedSpec);
        var (runId, gate) = await WhatAtAcceptAsync(harness, [SpecPath], ChangeFiles());
        harness.Write(SpecPath, BaseSpec + "\n### Requirement: Concurrent\n\nSomeone else added this.\n");
        var before = Snapshot(harness);

        Assert.Equal(18, await AcceptShownAsync(harness, runId, gate));

        Assert.Equal(before, Snapshot(harness));
        Assert.Contains("Concurrent", Read(harness, SpecPath));
        Assert.True(Exists(harness, ChangeOf(runId)));
    }

    [Fact]
    public async Task A_destination_the_approval_was_not_written_against_is_never_overwritten_and_the_preview_says_why()
    {
        using var harness = NewHarness(SeedSpec);

        // the agent did not name the current specification it changes, so the approved WHAT is not based on it
        var (runId, gate) = await WhatAtAcceptAsync(harness, [], ChangeFiles());
        var before = Snapshot(harness);

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains("BLOCKED", harness.Out.ToString());
        Assert.Contains("not written against it", harness.Out.ToString());
        Assert.DoesNotContain("--finalization", harness.Out.ToString());
        harness.ResetOutput();

        Assert.Equal(18, await AcceptShownAsync(harness, runId, gate));

        Assert.Contains("cannot be finalized", harness.Error.ToString());
        Assert.Equal(before, Snapshot(harness));
        Assert.Equal(WorkflowState.AwaitingHuman, (await LoadAsync(harness, runId)).WorkflowState);
        Assert.Equal("blocked", (await FinalizationOfAsync(harness, runId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_delta_that_does_not_apply_to_the_current_specification_blocks_finalization()
    {
        using var harness = NewHarness(SeedSpec);
        var (runId, gate) = await WhatAtAcceptAsync(harness, [SpecPath], [("specs/feature/spec.md", "## MODIFIED Requirements\n\n### Requirement: Missing\n\nNo such requirement exists.\n")]);

        Assert.Equal(18, await AcceptShownAsync(harness, runId, gate));

        Assert.Contains("requirement 'Missing' is modified, but the current specification has no such requirement", harness.Error.ToString());
        Assert.Equal(BaseSpec, Read(harness, SpecPath).Replace("\r\n", "\n"));
        Assert.True(Exists(harness, ChangeOf(runId)));
    }

    [Fact]
    public async Task The_current_design_of_a_designed_capability_is_its_base_even_where_the_WHAT_creates_the_capability()
    {
        // a current design exists for a capability that has no specification yet; the WHAT creates the capability and the HOW designs it against that current design
        using var harness = NewHarness(h => h.Write(DesignPath, BaseDesign));
        var (runId, gate) = await WhatAndHowAtAcceptAsync(harness, [], [], [("specs/feature/spec.md", "## ADDED Requirements\n\n### Requirement: New\n\nNew SHALL hold.\n")]);

        var how = (await LoadAsync(harness, runId)).ApprovedHow!.Artifacts;
        Assert.Equal(DesignPath, Assert.Single(how.Targets).Base!.Path);

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));

        Assert.Contains("Detail only the design file states", Read(harness, DesignPath));
        Assert.True(Exists(harness, SpecPath));
    }

    // ---- idempotence -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Accepting_again_after_completion_is_refused_and_changes_nothing()
    {
        using var harness = NewHarness(SeedSpec);
        var (runId, gate) = await WhatAtAcceptAsync(harness, [SpecPath], ChangeFiles());
        var shown = await FingerprintAsync(harness, runId);
        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));
        var done = Snapshot(harness);
        harness.ResetOutput();

        Assert.Equal(18, await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString(), "--finalization", shown));

        Assert.Contains("already decided", harness.Error.ToString());
        Assert.Equal(done, Snapshot(harness));
        Assert.Single(Directory.GetDirectories(Path.Combine(harness.Workspace, "openspec", "changes", "archive")));
    }

    // ---- post-accept currentness -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_archived_change_is_no_longer_active_and_the_next_task_is_based_on_the_promoted_specification()
    {
        using var harness = NewHarness(SeedSpec);
        var (first, gate) = await WhatAtAcceptAsync(harness, [SpecPath], ChangeFiles());
        Assert.Equal(0, await AcceptShownAsync(harness, first, gate));

        // nothing of the archive takes part in any specification set
        var documents = await new CliHarnessReader(harness).ReadAsync(first);
        Assert.All(documents, d => Assert.True(d.Role is SpecificationArtifactRole.CurrentWhat or SpecificationArtifactRole.CurrentHow));
        Assert.DoesNotContain(documents, d => d.Path.Contains("archive", StringComparison.Ordinal));

        // the next task's WHAT is relative to what was promoted
        harness.ResetOutput();
        for (var call = 2; call <= 8; call++)
            harness.Factory.Signals!.WhatByTurn[call] = What(SpecPath);

        harness.Factory.Runtime.Turn = Authors(harness, ("specs/feature/spec.md", "## ADDED Requirements\n\n### Requirement: Metrics\n\nThe feature SHALL count.\n"));
        var secondExit = await harness.RunAsync("run", "second task", "--require", "what");
        Assert.True(secondExit == 20, harness.Out.ToString() + harness.Error);
        var second = harness.PrintedRunId();

        var proposed = (await LoadAsync(harness, second)).PendingGate!.What!.Artifacts;
        var baseSpec = Assert.Single(proposed.Base);
        Assert.Equal(SpecPath, baseSpec.Path);
        Assert.Equal(SpecificationContent.Of(Encoding.UTF8.GetBytes(Read(harness, SpecPath))).NormalizedTextDigest, baseSpec.TextDigest);
        Assert.Contains("### Requirement: Logging", Read(harness, SpecPath));
        Assert.True(Exists(harness, ChangeOf(second)));
        Assert.NotEqual(ChangeOf(first), ChangeOf(second));
    }

    // ---- a run configured without acceptance is escalated by the artifacts it finalizes --------------------------------------------

    [Fact]
    public async Task Configured_without_acceptance_a_WHAT_task_still_needs_a_human_ACCEPT_that_names_the_preview_and_says_why()
    {
        using var harness = NewHarness(SeedSpec, acceptance: "none");
        var (runId, gate) = await WhatAtAcceptAsync(harness, [SpecPath], ChangeFiles());
        var task = await LoadAsync(harness, runId);
        Assert.Equal(AgenticWorkflow.Core.Gates.AcceptanceRequirement.NotRequired, task.Acceptance);   // what was configured is not rewritten
        Assert.True(task.IsAcceptanceEscalated);

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        Assert.Contains("configured without acceptance", harness.Out.ToString());
        Assert.Contains("Your ACCEPT is required anyway", harness.Out.ToString());
        Assert.True((await FinalizationOfAsync(harness, runId)).GetProperty("acceptanceEscalated").GetBoolean());
        var before = Snapshot(harness);
        harness.ResetOutput();

        Assert.Equal(18, await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString()));

        Assert.Contains("--finalization finalization-sha256:", harness.Error.ToString());
        Assert.Equal(before, Snapshot(harness));
        var refused = await LoadAsync(harness, runId);
        Assert.Equal(WorkflowState.AwaitingHuman, refused.WorkflowState);

        Assert.Equal(0, await AcceptShownAsync(harness, runId, gate));
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(harness, runId)).WorkflowState);
    }

    [Fact]
    public async Task Configured_without_acceptance_a_HOW_only_task_needs_a_human_ACCEPT_while_an_artifactless_one_does_not()
    {
        using var how = NewHarness(h => h.Write(DesignPath, BaseDesign), acceptance: "none");
        var (runId, gate) = await HowAtAcceptAsync(how, []);

        Assert.True((await LoadAsync(how, runId)).IsAcceptanceEscalated);
        Assert.Equal(18, await how.RunAsync("accept", runId.ToString(), "--gate", gate.ToString()));
        Assert.Equal(0, await AcceptShownAsync(how, runId, gate));

        using var plain = NewHarness(acceptance: "none");
        plain.Factory.Runtime.Turn = Implements();

        Assert.Equal(0, await plain.RunAsync("run", "task"));   // no artifact, so nothing is finalized and nothing asks for a person
        Assert.Equal(WorkflowState.Completed, (await LoadAsync(plain, plain.PrintedRunId())).WorkflowState);
    }

    [Fact]
    public async Task An_acceptance_without_the_fingerprint_refuses_and_records_nothing()
    {
        using var harness = NewHarness(SeedSpec);
        var (runId, gate) = await WhatAtAcceptAsync(harness, [SpecPath], ChangeFiles());
        var before = Snapshot(harness);
        var events = (await LoadAsync(harness, runId)).Gates.Length + (await LoadAsync(harness, runId)).GateDecisions.Length;

        Assert.Equal(18, await harness.RunAsync("accept", runId.ToString(), "--gate", gate.ToString()));

        Assert.Contains("--finalization", harness.Error.ToString());
        Assert.Equal(before, Snapshot(harness));
        Assert.Equal(events, (await LoadAsync(harness, runId)).Gates.Length + (await LoadAsync(harness, runId)).GateDecisions.Length);
        Assert.Equal(WorkflowState.AwaitingHuman, (await LoadAsync(harness, runId)).WorkflowState);
    }

    // ---- what the person reviews: the artifact first, what changed first, the whole of it always ------------------------------------

    [Fact]
    public async Task A_new_design_is_presented_as_an_outline_and_the_whole_of_it_stays_available()
    {
        using var harness = NewHarness();
        harness.Factory.Signals!.HowByTurn[1] = How();
        harness.Factory.Runtime.Turn = Authors(harness);
        Assert.Equal(22, await harness.RunAsync("run", "task", "--require", "how"));
        var runId = harness.PrintedRunId();
        var gate = harness.PrintedWhatId();
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString(), "--gate", gate.ToString(), "--changes"));
        var changes = harness.Out.ToString();

        Assert.Contains("New design of 'feature' (it has no current design)", changes);
        Assert.Contains("aw spec show", changes);
        Assert.DoesNotContain("@@", changes);   // nothing to compare against
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString(), "--gate", gate.ToString(), "--artifact", $"{ChangeOf(runId)}/specs/feature/design.md"));
        Assert.Contains("Detail only the design file states", harness.Out.ToString());
    }

    [Fact]
    public async Task A_design_that_replaces_a_current_one_is_presented_as_its_delta_and_a_revision_as_what_changed_since_the_one_reviewed()
    {
        using var harness = NewHarness(h => h.Write(DesignPath, BaseDesign));
        harness.Factory.Signals!.HowByTurn[1] = How();
        harness.Factory.Runtime.Turn = Authors(harness);
        Assert.Equal(22, await harness.RunAsync("run", "task", "--require", "how"));
        var runId = harness.PrintedRunId();
        var first = harness.PrintedWhatId();
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString(), "--gate", first.ToString(), "--changes"));
        var delta = harness.Out.ToString();
        Assert.Contains("Design of 'feature' against the current design", delta);
        Assert.Contains("@@", delta);
        harness.ResetOutput();

        harness.Factory.Signals.HowByTurn[2] = new AgentHowSignal([], "Design", [new AgentSurfaceDecision("No helper at all?", ScriptedHow.Design)]);
        harness.Factory.Runtime.Turn = (_, _, _) => Task.FromResult(AgentTurnOutcome.Done);
        Assert.Equal(22, await harness.RunAsync("request-changes", runId.ToString(), "--gate", first.ToString(), "--feedback", "No helper."));
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("status", runId.ToString()));
        var status = harness.Out.ToString();

        Assert.Contains("you decided proposal 1 before", status);
        Assert.Contains("Changed since proposal 1", status);
        Assert.Contains("+Detail only the design file states: No helper at all?", status);
        Assert.True(status.IndexOf("Changed since proposal 1", StringComparison.Ordinal) < status.IndexOf("against the current design", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_WHAT_that_changes_an_existing_capability_is_presented_as_its_requirement_delta()
    {
        using var harness = NewHarness(SeedSpec);
        harness.Factory.Signals!.WhatByTurn[1] = What(SpecPath);
        harness.Factory.Runtime.Turn = Authors(harness, ChangeFiles());
        Assert.Equal(20, await harness.RunAsync("run", "task", "--require", "what"));
        var runId = harness.PrintedRunId();
        var gate = harness.PrintedWhatId();
        harness.ResetOutput();

        Assert.Equal(0, await harness.RunAsync("spec", "show", runId.ToString(), "--gate", gate.ToString(), "--changes"));
        var changes = harness.Out.ToString();

        Assert.Contains("Requirements of 'feature' against the current specification", changes);
        Assert.Contains("Logging", changes);
        Assert.Contains("Legacy", changes);
    }

    [Fact]
    public void A_review_with_CRLF_line_endings_is_printed_as_its_lines_and_other_control_characters_still_show()
    {
        const string body = "ADDED: Logging\r\n\r\nEffective specification against the current one:\r\n@@ -1 +1,2 @@\n+Logged.\r\n+bell\u0007 and a lone\rreturn\r\n";
        var review = new ProposalReview(Guid.NewGuid(), "WHAT", 1, null, [new ReviewSection(ReviewKind.AgainstCurrent, "openspec/changes/aw-1/specs/feature/spec.md", "feature", "Requirements", body)]);

        var lines = ProposalReviewText.Render(review, new TaskId(Guid.NewGuid())).ReplaceLineEndings("\n").Split('\n');

        Assert.Equal(
            ["    ADDED: Logging", "    Effective specification against the current one:", "    @@ -1 +1,2 @@", "    +Logged.", "    +bell? and a lone?return"],
            lines.Where(line => line.StartsWith("    ", StringComparison.Ordinal)));
        Assert.Contains("\r\n", review.Sections[0].Body);   // what is stored is left as it is
    }

    /// <summary>Reads the specification files the way the product does, for the layout of a run's change.</summary>
    private sealed class CliHarnessReader(CliHarness harness)
    {
        public async Task<IReadOnlyList<SpecificationDocument>> ReadAsync(TaskId runId)
            => await new GitImplementationStateProvider().ReadDocumentsAsync(harness.Workspace, SpecificationLayout.ForTask(runId));
    }
}
