using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Application.Acceptance;

/// <summary>
/// The person's approval side of the workflow-owned WHAT gate. It works from nothing but the durable event stream, so it is usable from any later process:
/// the proposal does not need the agent session that raised it. (Sending the proposal back is <see cref="AcceptGateService.RequestChangesAsync"/>; stopping is
/// <see cref="AcceptGateService.CancelAsync"/>.)
/// <para>
/// An approval is an explicit structured action about <em>which</em> gate: the caller must name the WHAT gate id, and it is refused unless that is the run's open
/// WHAT gate and it is still current (proposed under the current semantic revision). No text is read as an approval. It is also refused unless the project files
/// still say exactly what the gate offered and the preserved copy of those files can be read back: what a person approves is what they were offered. A refusal
/// records nothing, so a repeated or stale approval can never add a second decision or a second revision. An approval records no implementation, verifies nothing
/// and completes nothing.
/// </para>
/// </summary>
public sealed class WhatService
{
    private readonly WorkflowTaskService _tasks;
    private readonly ISpecificationDocumentReader _specifications;
    private readonly IWhatSnapshotStore _snapshots;

    public WhatService(WorkflowTaskService tasks, ISpecificationDocumentReader specifications, IWhatSnapshotStore snapshots)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(specifications);
        ArgumentNullException.ThrowIfNull(snapshots);

        _tasks = tasks;
        _specifications = specifications;
        _snapshots = snapshots;
    }

    /// <summary>Checks, without recording anything, that <paramref name="gateId"/> is this run's open and current WHAT proposal. Returns it.</summary>
    public async Task<Gate> RequireApprovableAsync(TaskId taskId, GateId gateId, CancellationToken cancellationToken = default)
    {
        var snapshot = await _tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);

        return RequireApprovable(snapshot.Task, gateId);
    }

    /// <param name="gateId">The WHAT gate being approved. Required: an approval never defaults to "the open gate".</param>
    /// <param name="workspacePath">Where the proposed specification files are; they must still say what the gate offered.</param>
    public async Task<GateOutcome> ApproveAsync(TaskId taskId, GateId gateId, string workspacePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspacePath);

        var snapshot = await _tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);
        var gate = RequireApprovable(snapshot.Task, gateId);

        await RequireOfferedFilesAsync(gate, workspacePath, cancellationToken).ConfigureAwait(false);
        await RequirePreservedFilesAsync(taskId, gate, cancellationToken).ConfigureAwait(false);

        var change = await AcceptGateService.DecideAsync(() => _tasks.ApproveWhatAsync(snapshot, gate.Id, cancellationToken)).ConfigureAwait(false);
        return new GateOutcome(gate, change);
    }

    private async Task RequireOfferedFilesAsync(Gate gate, string workspacePath, CancellationToken cancellationToken)
    {
        var currency = await WhatCurrency.ObserveAsync(_specifications, workspacePath, gate.What!.Artifacts, cancellationToken).ConfigureAwait(false);

        if (currency.IsCurrent)
            return;

        if (currency.Status == WhatCurrencyStatus.Unavailable)
        {
            throw new GateRefusedException(
                GateRefusal.WorkspaceUnavailable,
                $"The specification files could not be read ({currency.Describe()}), so WHAT proposal {gate.Id} cannot be approved. Nothing was recorded.");
        }

        throw new GateRefusedException(
            GateRefusal.WhatChanged,
            $"The project files no longer say what WHAT proposal {gate.Id} offered ({currency.Describe()}), so it was not approved. Nothing was recorded. "
            + "Restore the files to approve it, or request changes so that the WHAT is proposed again.");
    }

    private async Task RequirePreservedFilesAsync(TaskId taskId, Gate gate, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var artifact in gate.What!.Artifacts.Artifacts)
                await _snapshots.ReadAsync(taskId, artifact.BytesDigest, cancellationToken).ConfigureAwait(false);
        }
        catch (WhatSnapshotUnavailableException e)
        {
            throw new GateRefusedException(
                GateRefusal.WhatSnapshotUnavailable,
                $"The preserved copy of what WHAT proposal {gate.Id} offered cannot be read ({e.Message}), so it was not approved. Nothing was recorded; "
                + "request changes so that the WHAT is proposed again.");
        }
    }

    private static Gate RequireApprovable(WorkflowTask task, GateId gateId)
    {
        var gate = AcceptGateService.Resolve(task, gateId, GateType.What);

        if (task.PendingGate?.Id != gate.Id)
            throw new GateRefusedException(GateRefusal.NoPendingGate, $"WHAT proposal {gate.Id} is not the open gate of run {task.Id}.");

        if (!task.IsCurrent(gate))
        {
            throw new GateRefusedException(
                GateRefusal.NotCurrent,
                $"WHAT proposal {gate.Id} was made under an earlier semantic revision of run {task.Id} and no longer describes it; it cannot be approved. Nothing was recorded.");
        }

        return gate;
    }
}
