using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Verification;

namespace AgenticWorkflow.Application.Tests;

/// <summary>
/// A project may define no verification check. The controller then records an unavailable verification: never a pass, never a completion by itself. Only a task that
/// requires the human's ACCEPT can run, and only that ACCEPT completes it.
/// </summary>
public sealed class UnavailableVerificationTests
{
    private static DirectTaskDefinition WithoutChecks(DirectHarness h)
    {
        var good = h.Definition();
        return new DirectTaskDefinition(good.Objective, good.WorkspacePath, good.PrimaryProfile, good.Scope, [], good.MaxAgentTurns) { Specification = good.Specification };
    }

    [Fact]
    public async Task Work_with_no_check_is_recorded_as_unverified_and_waits_for_the_human()
    {
        var h = await DirectHarness.CreateAsync(acceptance: AcceptanceRequirement.HumanRequired);
        h.Runtime.Enqueue(h.Renames());

        var result = await h.RunAsync(WithoutChecks(h));

        Assert.Equal(DirectRunStatus.AwaitingAcceptance, result.Status);
        Assert.Empty(h.Verifier.Ran);
        Assert.Contains(result.Notes, n => n.StartsWith("verification unavailable", StringComparison.Ordinal));

        var task = await h.ReloadAsync();
        Assert.Equal(WorkflowState.AwaitingHuman, task.WorkflowState);
        Assert.Equal(VerificationOutcome.Unavailable, task.CurrentVerification!.Outcome);
        Assert.Empty(task.CurrentVerification.Checks);
        Assert.NotNull(task.PendingGate);
        Assert.DoesNotContain(h.Store.History(Fixture.TaskOne), e => e.Payload is WorkflowStateChanged { To: WorkflowState.Completed });
    }

    [Fact]
    public async Task Only_the_humans_accept_completes_unverified_work()
    {
        var h = await DirectHarness.CreateAsync(acceptance: AcceptanceRequirement.HumanRequired);
        h.Runtime.Enqueue(h.Renames());
        await h.RunAsync(WithoutChecks(h));

        await new AcceptGateService(h.Service, h.Workspace).AcceptAsync(Fixture.TaskOne, null, @"C:\fixture");

        var task = await h.ReloadAsync();
        Assert.Equal(WorkflowState.Completed, task.WorkflowState);
        Assert.Equal(VerificationOutcome.Unavailable, task.CurrentVerification!.Outcome);
    }

    [Fact]
    public async Task Without_a_required_accept_a_run_with_no_check_does_not_start()
    {
        var h = await DirectHarness.CreateAsync(acceptance: AcceptanceRequirement.NotRequired);

        var result = await h.RunAsync(WithoutChecks(h));

        Assert.Equal(DirectRunStatus.Rejected, result.Status);
        Assert.StartsWith(DirectCompletionReasons.VerificationUnavailable, result.Reason);
        Assert.Empty(h.Runtime.Starts);

        var task = await h.ReloadAsync();
        Assert.Empty(task.ImplementationRevisions);
        Assert.Empty(task.Verifications);
        Assert.Equal(WorkflowState.Blocked, task.WorkflowState);
    }

    [Fact]
    public async Task The_controller_never_completes_on_an_unavailable_verification()
    {
        var h = await DirectHarness.CreateAsync(acceptance: AcceptanceRequirement.NotRequired);
        h.Snapshot = (await h.Service.RecordImplementationRevisionAsync(h.Snapshot, new ImplementationFingerprint("fp-a"))).Snapshot;
        h.Snapshot = (await h.Service.RecordLightweightVerificationAsync(h.Snapshot, [])).Snapshot;

        var refused = await Assert.ThrowsAsync<CompletionNotEligibleException>(() => h.Service.CompleteVerifiedAsync(h.Snapshot));

        Assert.Contains(DirectCompletionReasons.VerificationUnavailable, refused.Eligibility.Reasons);
        Assert.Equal(WorkflowState.Running, (await h.ReloadAsync()).WorkflowState);
    }
}
