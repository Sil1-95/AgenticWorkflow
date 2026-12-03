using AgenticWorkflow.Core.Verification;
using static AgenticWorkflow.Core.Tests.Fixture;

namespace AgenticWorkflow.Core.Tests;

/// <summary>
/// The human's ACCEPT and the task's COMPLETED are two durable facts. A history that stops between them is valid: the acceptance stands, the task is not completed, nothing
/// else can be recorded, and only the completion follows.
/// </summary>
public sealed class AcceptedCompletionTests
{
    private static VerificationCheckResult Pass() => new(new VerificationCheckId("tests"), VerificationOutcome.Passed, "ok", 0);

    private static TaskStream Verified()
    {
        var stream = NewTask();
        stream.RecordImplementationRevision(new ImplementationFingerprint("tree:1"), At(1));
        stream.RecordVerification(stream.State.CurrentImplementationRevisionId!.Value, [Pass()], At(2));

        return stream;
    }

    private static (TaskStream Stream, GateId Gate) Accepted()
    {
        var stream = Verified();
        var gate = stream.OpenAcceptGate(At(3));
        stream.AuthorizeAcceptance(gate.Id, At(4));

        return (stream, gate.Id);
    }

    private static TaskStream Replayed(TaskStream stream) => TaskStream.Replay(stream.Events, new GuidIdSource());

    [Fact]
    public void An_ACCEPT_without_a_completion_replays_as_accepted_and_not_completed_and_asks_for_nothing_more()
    {
        var (stream, gate) = Accepted();

        var state = Replayed(stream).State;

        Assert.Equal(stream.State, state);
        Assert.Equal(WorkflowState.Running, state.WorkflowState);
        Assert.False(state.IsTerminal);
        Assert.Equal(gate, state.AcceptedPendingCompletion!.Id);
        Assert.Equal(GateAction.Accept, state.DecisionFor(gate)!.Action);
        Assert.Equal(GateStatus.Accepted, state.StatusOf(state.Gates.Single()));
        Assert.Null(state.PendingGate);     // no second ACCEPT is awaited
        Assert.Throws<InvalidWorkflowTransitionException>(() => Replayed(stream).OpenAcceptGate(At(9)));
    }

    [Fact]
    public void An_ACCEPT_followed_by_its_completion_is_a_completed_task_and_the_two_are_separate_events()
    {
        var (stream, _) = Accepted();
        var acceptedAt = stream.Events.Count;

        stream.CompleteAccepted(At(5));

        var state = Replayed(stream).State;

        Assert.Equal(stream.State, state);
        Assert.Equal(WorkflowState.Completed, state.WorkflowState);
        Assert.Null(state.AcceptedPendingCompletion);
        Assert.IsType<GateDecided>(stream.Events[acceptedAt - 1].Payload);
        Assert.IsType<WorkflowStateChanged>(stream.Events[acceptedAt].Payload);
        Assert.Equal(acceptedAt + 1, stream.Events.Count);
    }

    [Fact]
    public void A_task_that_accepts_without_finalizing_records_both_and_never_shows_the_gap()
    {
        var stream = Verified();
        var gate = stream.OpenAcceptGate(At(3));

        stream.AcceptGate(gate.Id, At(4));

        Assert.Equal(WorkflowState.Completed, stream.State.WorkflowState);
        Assert.Equal(2, stream.Events.Count(e => e.Payload is GateDecided or WorkflowStateChanged { To: WorkflowState.Completed }));
    }

    [Fact]
    public void A_completion_without_the_required_ACCEPT_does_not_replay()
    {
        var stream = Verified();
        var forged = stream.Events.ToList();
        forged.Add(new EventEnvelope(new EventId(Guid.NewGuid()), TaskOne, forged.Count + 1, At(3), new WorkflowStateChanged(WorkflowState.Running, WorkflowState.Completed, "Done.")));

        Assert.Throws<InvalidWorkflowTransitionException>(() => TaskStream.Replay(forged, new GuidIdSource()));
        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.CompleteAccepted(At(4)));
        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.ChangeWorkflowState(WorkflowState.Completed, "Done.", At(4)));
    }

    [Fact]
    public void A_completion_over_a_gate_that_is_still_open_does_not_replay()
    {
        var stream = Verified();
        stream.OpenAcceptGate(At(3));
        var forged = stream.Events.ToList();
        forged.Add(new EventEnvelope(new EventId(Guid.NewGuid()), TaskOne, forged.Count + 1, At(4), new WorkflowStateChanged(WorkflowState.AwaitingHuman, WorkflowState.Completed, "Done.")));

        Assert.ThrowsAny<DomainException>(() => TaskStream.Replay(forged, new GuidIdSource()));
    }

    [Fact]
    public void Once_accepted_nothing_but_the_completion_can_be_recorded_so_no_later_decision_revokes_it()
    {
        var (stream, gate) = Accepted();
        var count = stream.Events.Count;

        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.RequestChanges(gate, "Not this.", At(5)));
        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.CancelGate(gate, At(5)));
        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.ChangeWorkflowState(WorkflowState.Cancelled, "Abort.", At(5)));
        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.CreateSemanticRevision(SemanticChangeKind.HumanRequestChanges, "Again.", At(5)));
        Assert.Throws<InvalidWorkflowTransitionException>(() => stream.RecordImplementationRevision(new ImplementationFingerprint("tree:2"), At(5)));

        Assert.Equal(count, stream.Events.Count);
        Assert.Equal(gate, stream.State.AcceptedPendingCompletion!.Id);
    }

    [Fact]
    public void A_history_that_records_anything_else_after_the_ACCEPT_does_not_replay()
    {
        var (stream, _) = Accepted();
        var forged = stream.Events.ToList();
        forged.Add(new EventEnvelope(new EventId(Guid.NewGuid()), TaskOne, forged.Count + 1, At(5), new WorkflowStateChanged(WorkflowState.Running, WorkflowState.Cancelled, "Abort.")));

        Assert.Throws<InvalidWorkflowTransitionException>(() => TaskStream.Replay(forged, new GuidIdSource()));
    }

    [Fact]
    public void A_restart_replays_the_accepted_task_and_its_completion_finishes_it_without_a_second_ACCEPT()
    {
        var (stream, _) = Accepted();

        var restarted = Replayed(stream);
        restarted.CompleteAccepted(At(6));

        Assert.Equal(WorkflowState.Completed, restarted.State.WorkflowState);
        Assert.Single(restarted.State.GateDecisions);
        Assert.Equal(WorkflowState.Completed, Replayed(restarted).State.WorkflowState);
    }
}
