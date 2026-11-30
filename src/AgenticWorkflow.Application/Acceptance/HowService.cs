using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Application.Acceptance;

/// <summary>
/// The person's approval side of the workflow-owned HOW gate, exactly parallel to <see cref="WhatService"/>. It works from nothing but the durable event
/// stream, so it is usable from any later process: the proposal does not need the agent session that raised it. (Sending the proposal back is
/// <see cref="AcceptGateService.RequestChangesAsync"/>; stopping is <see cref="AcceptGateService.CancelAsync"/>.)
/// <para>
/// An approval is an explicit structured action about <em>which</em> gate: the caller must name the HOW gate id, and it is refused unless that is the run's open
/// HOW gate and it is still current (designed against the intent that stands now, an approved WHAT included where the task has one). No text is read as an
/// approval. It is also refused unless the project files still say any approved WHAT, the design files still say exactly what the gate offered and the preserved
/// copy of those files can be read back. A refusal records nothing, so a repeated or stale approval can never add a second decision or a second revision. An approval records no implementation, verifies nothing and
/// completes nothing.
/// </para>
/// </summary>
public sealed class HowService
{
    private readonly WorkflowTaskService _tasks;
    private readonly ISpecificationDocumentReader _specifications;
    private readonly ISpecificationSnapshotStore _snapshots;

    public HowService(WorkflowTaskService tasks, ISpecificationDocumentReader specifications, ISpecificationSnapshotStore snapshots)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(specifications);
        ArgumentNullException.ThrowIfNull(snapshots);

        _tasks = tasks;
        _specifications = specifications;
        _snapshots = snapshots;
    }

    /// <summary>Checks, without recording anything, that <paramref name="gateId"/> is this run's open and current HOW proposal. Returns it.</summary>
    public async Task<Gate> RequireApprovableAsync(TaskId taskId, GateId gateId, CancellationToken cancellationToken = default)
    {
        var snapshot = await _tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);

        return RequireApprovable(snapshot.Task, gateId);
    }

    /// <summary>Checks, without recording anything, everything an approval of this run's HOW proposal rests on: any approved WHAT and the files it offered.</summary>
    /// <param name="workspacePath">Where the approved and the offered files are.</param>
    public async Task RequireStandingFilesAsync(TaskId taskId, GateId gateId, string workspacePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspacePath);

        var snapshot = await _tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);

        await RequireStandingFilesAsync(snapshot.Task, RequireApprovable(snapshot.Task, gateId), workspacePath, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="gateId">The HOW gate being approved. Required: an approval never defaults to "the open gate".</param>
    /// <param name="workspacePath">Where the files of any approved WHAT and of the proposed design are; they must still say what was approved and offered.</param>
    public async Task<GateOutcome> ApproveAsync(TaskId taskId, GateId gateId, string workspacePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspacePath);

        var snapshot = await _tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);
        var gate = RequireApprovable(snapshot.Task, gateId);

        await RequireStandingFilesAsync(snapshot.Task, gate, workspacePath, cancellationToken).ConfigureAwait(false);

        var change = await AcceptGateService.DecideAsync(() => _tasks.ApproveHowAsync(snapshot, gate.Id, cancellationToken)).ConfigureAwait(false);
        return new GateOutcome(gate, change);
    }

    private async Task RequireStandingFilesAsync(WorkflowTask task, Gate gate, string workspacePath, CancellationToken cancellationToken)
    {
        await ApprovedSpecificationRequirement.RequireAsync(
            _specifications,
            task,
            workspacePath,
            $"HOW proposal {gate.Id} was not approved",
            stage => $"request changes to the proposal, which asks for the {stage} to be approved again",
            cancellationToken).ConfigureAwait(false);

        var offered = gate.How!.Artifacts;
        var currency = await SpecificationCurrency
            .ObserveAsync(_specifications, workspacePath, offered, task.ApprovedWhat?.Artifacts, cancellationToken)
            .ConfigureAwait(false);

        OfferedFilesRequirement.RequireCurrent(gate, "HOW", currency, GateRefusal.HowChanged);

        await OfferedFilesRequirement
            .RequirePreservedAsync(_snapshots, task.Id, gate, "HOW", offered.Artifacts.Select(a => a.BytesDigest), cancellationToken)
            .ConfigureAwait(false);
    }

    private static Gate RequireApprovable(WorkflowTask task, GateId gateId)
    {
        var gate = AcceptGateService.Resolve(task, gateId, GateType.How);

        if (task.PendingGate?.Id != gate.Id)
            throw new GateRefusedException(GateRefusal.NoPendingGate, $"HOW proposal {gate.Id} is not the open gate of run {task.Id}.");

        if (!task.IsCurrent(gate))
        {
            throw new GateRefusedException(
                GateRefusal.NotCurrent,
                $"HOW proposal {gate.Id} was made under an earlier semantic revision of run {task.Id} and no longer describes it; it cannot be approved. Nothing was recorded.");
        }

        return gate;
    }
}
