using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using Xunit.Abstractions;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// The canonical context packet: a projection of the authoritative state and nothing else, with the same shared facts for every role, anchors only where a
/// person approved something, write authority worded from the state it is enforced by, and a size that does not follow the size of the specification files.
/// </summary>
public sealed class ContextPacketTests(ITestOutputHelper output)
{
    private static ContextReader Reader(AgentSessionPurpose role = AgentSessionPurpose.Primary, WriteAuthority? authority = null, bool maySignal = true)
        => new(role, new ProfileId(ContextRig.PrimaryProfile), authority ?? WriteAuthority.Implementation, maySignal);

    private static async Task<ContextRig> ApprovedAsync(bool what, bool how)
    {
        var rig = await ContextRig.CreateAsync(what: what, how: how);
        await rig.ApproveStagesAsync();
        return rig;
    }

    // ---- reconstruction and identity -------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_packet_is_reconstructed_identically_from_the_state_alone()
    {
        var rig = await ApprovedAsync(what: true, how: true);
        var definition = rig.Definition();

        var first = ContextRenderer.Render(ContextProjection.Complete(await rig.LoadAsync(), definition, Reader(), ["src/Greeting.cs"]));
        var again = ContextRenderer.Render(ContextProjection.Complete(await rig.LoadAsync(), definition, Reader(), ["src/Greeting.cs"]));

        Assert.Equal(first, again);
        Assert.StartsWith($"Task: {DirectHarness.Intent}", first, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_packet_names_the_task_the_current_revision_the_role_the_assignment_and_the_active_change()
    {
        var rig = await ApprovedAsync(what: true, how: false);
        var task = await rig.LoadAsync();

        var packet = ContextProjection.Current(task, rig.Definition(), Reader());

        Assert.Equal(task.Id, packet.Identity.Task);
        Assert.Equal(task.CurrentSemanticRevision, packet.Identity.Revision);
        Assert.Equal(AgentSessionPurpose.Primary, packet.Identity.Role);
        Assert.Equal(new ProfileId(ContextRig.PrimaryProfile), packet.Identity.Profile);
        Assert.Equal(task.ExecutionStrategy, packet.Identity.Strategy);
        Assert.Equal(WhatFixtures.Layout.Change, packet.Identity.Change);
        Assert.Equal(AssignmentKind.Implement, packet.Assignment.Kind);

        var text = ContextRenderer.Render(packet);
        Assert.Contains($"Semantic revision {task.CurrentSemanticRevision.Ordinal} ({task.CurrentSemanticRevision.Kind}).", text, StringComparison.Ordinal);
        Assert.Contains($"Specification change: {WhatFixtures.Change}", text, StringComparison.Ordinal);
        Assert.Contains("Your assignment now: implement", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_task_without_a_specification_stage_has_no_change_and_no_anchor()
    {
        var rig = await ContextRig.CreateAsync();

        var packet = ContextProjection.Complete(await rig.LoadAsync(), rig.Definition(), Reader(), []);

        Assert.Null(packet.Identity.Change);
        Assert.Null(packet.What);
        Assert.Null(packet.How);
        var text = ContextRenderer.Render(packet);
        Assert.DoesNotContain("Specification change:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("approved", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Anchors_exist_exactly_for_what_a_person_approved_and_the_guidance_calls_nothing_else_approved(bool what, bool how)
    {
        var rig = await ApprovedAsync(what, how);
        rig.H.Runtime.Enqueue(rig.H.Renames());
        var result = what || how ? await rig.ContinueAsync() : await rig.RunAsync();

        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);
        var task = await rig.LoadAsync();
        var packet = ContextProjection.Current(task, rig.Definition(), Reader());
        var prompt = rig.LastPrompt;

        Assert.Equal(what, packet.What is not null);
        Assert.Equal(how, packet.How is not null);
        Assert.Equal(what, prompt.Contains(ContextRig.WhatHeading, StringComparison.Ordinal));
        Assert.Equal(how, prompt.Contains(ContextRig.HowHeading, StringComparison.Ordinal));

        if (how)
            Assert.Equal(!what, ContextRig.Block(prompt, ContextRig.HowHeading)!.Contains("no artifact-backed WHAT is in force", StringComparison.Ordinal));

        var assumptions = (what, how) switch
        {
            (true, true) => "the approved WHAT or HOW, or your own plan,",
            (true, false) => "the approved WHAT, or your own plan,",
            (false, true) => "the approved HOW, or your own plan,",
            _ => "your own plan",
        };
        Assert.Contains($"if {assumptions} rests on something that is no longer true", ContextRenderer.Render(packet), StringComparison.Ordinal);

        if (!what && !how)
            Assert.DoesNotContain("approved", prompt, StringComparison.Ordinal);
    }

    // ---- write authority -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task What_may_be_changed_is_worded_from_the_write_authority_and_from_nothing_else()
    {
        var rig = await ApprovedAsync(what: true, how: true);
        var task = await rig.LoadAsync();
        var definition = rig.Definition();
        var layout = definition.Specification!;

        string MayChange(WriteAuthority authority, AgentSessionPurpose role = AgentSessionPurpose.Primary)
        {
            var text = ContextRenderer.Render(ContextProjection.Current(task, definition, Reader(role, authority)));

            return text[text.IndexOf("What you may change:", StringComparison.Ordinal)..];
        }

        Assert.Contains("nothing: create, edit and delete no file now.", MayChange(WriteAuthority.None), StringComparison.Ordinal);
        Assert.Contains("Only inspection and the configured checks may be run.", MayChange(WriteAuthority.None), StringComparison.Ordinal);
        Assert.Contains("the project files this work needs", MayChange(WriteAuthority.Implementation), StringComparison.Ordinal);

        var keeping = MayChange(WriteAuthority.ImplementationKeepingSpecification(layout, ApprovedSpecification.What | ApprovedSpecification.How));
        Assert.Contains("Controller-owned, never to be created, edited or deleted", keeping, StringComparison.Ordinal);
        Assert.Contains($"the approved capability designs (specs/<capability>/design.md under `{WhatFixtures.Change}/`)", keeping, StringComparison.Ordinal);

        var designing = MayChange(WriteAuthority.SpecificationAuthoring(layout, [], ApprovedSpecification.What));
        Assert.Contains("implementation is locked.", designing, StringComparison.Ordinal);
        Assert.Contains($"specs/<capability>/design.md and tasks.md under `{WhatFixtures.Change}/`", designing, StringComparison.Ordinal);
        Assert.Contains($"the approved WHAT (proposal.md, specs/ and .openspec.yaml under `{WhatFixtures.Change}/`)", designing, StringComparison.Ordinal);

        var judging = MayChange(WriteAuthority.None, AgentSessionPurpose.Review);
        Assert.Contains("nothing. You may run commands, but you do not implement", judging, StringComparison.Ordinal);
    }

    // ---- shared facts across roles ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Every_role_is_told_the_same_anchors_and_revision_and_only_the_working_agents_may_write()
    {
        var sent = await EveryRoleAsync(new Documents(string.Empty, 0));

        var what = ContextRig.Block(sent.Primary, ContextRig.WhatHeading);
        var how = ContextRig.Block(sent.Primary, ContextRig.HowHeading);
        var revision = ContextRig.Block(sent.Primary, "Semantic revision ");

        Assert.NotNull(what);
        Assert.NotNull(how);

        foreach (var prompt in new[] { sent.Worker, sent.Reviewer, sent.Prover, sent.FreshPrimary })
        {
            Assert.Equal(what, ContextRig.Block(prompt, ContextRig.WhatHeading));
            Assert.Equal(how, ContextRig.Block(prompt, ContextRig.HowHeading));
            Assert.Contains($"Task: {DirectHarness.Intent}", prompt, StringComparison.Ordinal);
        }

        Assert.Equal(revision, ContextRig.Block(sent.Worker, "Semantic revision "));
        Assert.Equal(revision, ContextRig.Block(sent.Reviewer, "Semantic revision "));
        Assert.Equal(revision, ContextRig.Block(sent.Prover, "Semantic revision "));

        // The Worker implements and owns neither the WHAT nor the HOW.
        Assert.True(sent.WorkerAuthority.Permits("src/Greeting.cs"));
        Assert.False(sent.WorkerAuthority.Permits(WhatFixtures.Delta));
        Assert.False(sent.WorkerAuthority.Permits(HowFixtures.Design));
        Assert.Contains("Controller-owned", sent.Worker, StringComparison.Ordinal);
        Assert.Contains("Claim c1:", sent.Worker, StringComparison.Ordinal);

        // The judges are independent: the state and the evidence, never the working agents' messages or words.
        foreach (var judge in new[] { sent.Reviewer, sent.Prover })
        {
            Assert.Contains("Implementation revision:", judge, StringComparison.Ordinal);
            Assert.Contains("Verification the controller holds for exactly this implementation", judge, StringComparison.Ordinal);
            Assert.Contains("What you may change: nothing.", judge, StringComparison.Ordinal);
            Assert.DoesNotContain(Brief, judge, StringComparison.Ordinal);
            Assert.DoesNotContain("If it cannot be done as it stands", judge, StringComparison.Ordinal);
            Assert.DoesNotContain("Your assignment now: implement", judge, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Claim c1:", sent.Reviewer, StringComparison.Ordinal);
        Assert.Contains("Claim c1:", sent.Prover, StringComparison.Ordinal);
    }

    // ---- size ------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task A_packet_does_not_grow_with_the_size_of_the_specification_files(bool what, bool how)
    {
        const string Marker = "The method SHALL answer case";
        var large = string.Concat(Enumerable.Range(0, 20_000).Select(n => $"### Requirement: Case {n}\n\n{Marker} {n}.\n\n"));
        Assert.True(large.Length > 1_000_000);

        var small = await EveryRoleAsync(new Documents($"{Marker} 0.\n", 0), what, how);
        var big = await EveryRoleAsync(new Documents(large, 0), what, how);
        var several = await EveryRoleAsync(new Documents(large, 4), what, how);

        foreach (var (role, before, after, more) in small.Roles.Zip(big.Roles, several.Roles).Select(z => (z.First.Role, z.First.Prompt, z.Second.Prompt, z.Third.Prompt)))
        {
            output.WriteLine($"SIZE what={what} how={how} {role}: small={before.Length} large={after.Length} large+4files={more.Length}");

            // A digest is as long for a large file as for a small one, so nothing but the files' content differs: the sizes are equal.
            Assert.Equal(before.Length, after.Length);
            Assert.DoesNotContain(Marker, after, StringComparison.Ordinal);
            Assert.DoesNotContain(Marker, more, StringComparison.Ordinal);

            // Further files add a line each, whatever they hold.
            Assert.InRange(more.Length - after.Length, what ? 1 : 0, 4 * 250);
        }
    }

    private const string Brief = "Rename GetMeal() to GetFood() in src and tests.";

    /// <summary>What the specification files of a scenario hold, and how many specification deltas it has beyond the first.</summary>
    private sealed record Documents(string Body, int ExtraFiles);

    private sealed record Sent(string Primary, string Worker, string Reviewer, string Prover, string FreshPrimary, WriteAuthority WorkerAuthority)
    {
        public IEnumerable<(string Role, string Prompt)> Roles
            => [("Primary", Primary), ("Worker", Worker), ("Reviewer", Reviewer), ("Prover", Prover), ("fresh Primary", FreshPrimary)];
    }

    /// <summary>
    /// A delegated task with REVIEW and PROVE: the stages are approved, the Primary records the contract and delegates, the Worker implements, both judges pass,
    /// the person asks for changes and a new Primary conversation takes the task up.
    /// </summary>
    private static async Task<Sent> EveryRoleAsync(Documents documents, bool what = true, bool how = true)
    {
        var rig = await ContextRig.CreateAsync(what: what, how: how, review: true, prove: true, strategy: ExecutionStrategy.DelegateExecution);

        if (documents.Body.Length > 0)
        {
            rig.H.Workspace.Files[WhatFixtures.Delta] = documents.Body;
            HowFixtures.Write(rig.H.Workspace, documents.Body);
        }

        for (var i = 0; i < documents.ExtraFiles; i++)
            rig.H.Workspace.Files[$"{WhatFixtures.Change}/specs/extra{i}/spec.md"] = documents.Body;

        await rig.ApproveStagesAsync();

        var before = rig.Turns;
        rig.Signals.OnTurn(before + 1, new AgentProveRequestSignal("Callers must keep compiling.", [new AgentProofClaim("c1", "No caller of GetMeal() is left behind.", [new AgentProofEvidenceRequirement("verification", DirectHarness.TestsCheck.Value)], "The suite passes.")]));
        rig.Signals.OnTurn(before + 2, new AgentDelegationSignal(Brief));
        rig.Signals.OnTurn(before + 4, new AgentReviewSubmission("PASS", "Complete and correct.", [], null));
        rig.Signals.OnTurn(before + 5, new AgentProofSubmission("Every claim holds.", [new AgentProofClaimResult("c1", "pass", ["verification:tests"], "Established.")]));
        rig.H.Runtime.Enqueue(DirectHarness.DoesNothing(), DirectHarness.DoesNothing(), rig.H.Renames(), DirectHarness.DoesNothing(), DirectHarness.DoesNothing());

        var result = await rig.ContinueAsync();
        Assert.True(result.Status == DirectRunStatus.AwaitingAcceptance, result.Reason);

        var primary = rig.Prompt(before + 1);
        var worker = rig.Prompt(before + 3);
        var workerAuthority = rig.H.Runtime.SendAuthorities[before + 2];
        var reviewer = rig.Prompt(before + 4);
        var prover = rig.Prompt(before + 5);

        await rig.RequestChangesAsync("Keep the alias.");
        rig.PrimaryStore.Records.Clear();
        rig.H.Runtime.FailSend = new AgentRuntimeException("the connection was lost");
        await rig.ContinueAsync();

        return new Sent(primary, worker, reviewer, prover, rig.LastPrompt, workerAuthority);
    }
}
