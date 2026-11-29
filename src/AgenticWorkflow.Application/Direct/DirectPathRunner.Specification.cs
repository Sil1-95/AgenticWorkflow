using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.Direct;

// The file-backed WHAT. The project's files hold it; the controller reads them itself, offers a person exactly what it read, keeps a copy of those bytes, and
// relies on an approval only while the files still say what was approved. When they no longer do, the WHAT is reopened as any invalidated stage is.
public sealed partial class DirectPathRunner
{
    private const string DriftReason = "A person approved what the files said before; what they say now needs a person's approval before anything relies on it.";

    /// <summary>The prompt that continues the work, or the result that ends the run, after a WHAT proposal.</summary>
    private sealed record SignalStep(DirectRunResult? Stop, string? Reminder = null);

    /// <summary>A WHAT proposal that could not be offered for a reason its author can repair.</summary>
    private sealed class WhatCandidateRejectedException(string problem) : Exception(problem);

    private ISpecificationDocumentReader SpecificationReader => (ISpecificationDocumentReader)_workspace;

    /// <summary>
    /// Whether a task's specification files can be taken into account: listed beside the workspace, read for a proposal, and what an unjudged turn may not change
    /// kept until it is judged.
    /// </summary>
    private bool CanSpecify => _workspace is IWorkspaceStateProvider and ISpecificationDocumentReader;

    /// <summary>
    /// Offers the WHAT the agent wrote: the files are read once, composed into the set the gate will name, kept byte for byte, and read again to establish that
    /// they held still. Only then is the gate opened, over exactly what was read. A candidate that cannot be offered records nothing and the agent is told why,
    /// while it has a turn left.
    /// </summary>
    private async Task<SignalStep> OpenWhatAsync(
        RunState run,
        AgentClarificationSupport support,
        AgentSessionId session,
        AgentTurnNumber turnNumber,
        int turn,
        bool turnsLeft,
        ImplementationState baseline,
        ImplementationState untouched,
        ImplementationState turnStart,
        DirectTaskDefinition definition,
        Actor actor,
        IReadOnlyList<AgentWhatSignal> proposals,
        CancellationToken ct)
    {
        if (definition.Specification is null)
        {
            return new SignalStep(Build(
                run,
                DirectRunStatus.ExecutionFailure,
                "what_unavailable: the agent proposed a WHAT, but this run names no place in the project for its files; nothing was recorded",
                run.Snapshot));
        }

        // A task gets its WHAT stage from what requires it or from what the agent reports, and only then a place to write it in: a proposal does neither.
        if (definition.SpecificationFor(run.Snapshot!.Task) is not { } layout)
        {
            run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));
            run.Notes.Add("the agent proposed a WHAT for a task that has no WHAT stage; nothing was recorded");

            return turnsLeft
                ? new SignalStep(null, DirectPathPrompts.WhatStageNotOpen())
                : new SignalStep(Build(run, DirectRunStatus.ExecutionFailure, "what_invalid: the agent proposed a WHAT for a task that has no WHAT stage. Nothing was recorded.", run.Snapshot));
        }

        try
        {
            var result = await OpenProposalAsync(
                run, support, session, turnNumber, turn, baseline, untouched, turnStart, definition, AuthorityBeforeImplementation(run.Snapshot!.Task, definition, actor),
                ProposalStage.What, proposals.Count,
                () => CaptureCandidateAsync(run, support, definition, layout, proposals[0], turnNumber, ct),
                (basis, gateId, proposal) => _tasks.OpenWhatGateAsync(basis, gateId, proposal, ct),
                ct).ConfigureAwait(false);

            return new SignalStep(result);
        }
        catch (WhatCandidateRejectedException e)
        {
            run.Turns.Add(new DirectTurnRecord(turn, session, AgentTurnStatus.Done, null, null, []));
            run.Notes.Add($"the agent's WHAT proposal was not recorded: {e.Message}");

            return turnsLeft
                ? new SignalStep(null, DirectPathPrompts.WhatNotRecorded(layout, e.Message))
                : new SignalStep(Build(run, DirectRunStatus.ExecutionFailure, $"what_invalid: {e.Message} Nothing was recorded.", run.Snapshot));
        }
    }

    private async Task<WhatProposal> CaptureCandidateAsync(
        RunState run,
        AgentClarificationSupport support,
        DirectTaskDefinition definition,
        SpecificationLayout layout,
        AgentWhatSignal signal,
        AgentTurnNumber turnNumber,
        CancellationToken ct)
    {
        var candidate = await ComposeAsync(definition, layout, signal.BaseSpecs, ct).ConfigureAwait(false);
        WhatProposal proposal;

        try
        {
            var decisions = signal.Decisions.Select(d =>
            {
                var path = WhatSets.Normalize(d.Artifact);

                return new WhatDecision(d.Decision, candidate.Set.Find(path)?.Path ?? path, d.Section);
            });

            proposal = new WhatProposal(candidate.Set, new WhatDecisionSurface(signal.Summary, decisions.ToList()), turnNumber.Value);
        }
        catch (ArgumentException e)
        {
            throw new WhatCandidateRejectedException(Problem(e));
        }

        // Kept before the gate names them: what a person is asked to approve can always be shown as it was.
        try
        {
            await support.Snapshots.PreserveAsync(run.TaskId, candidate.Documents, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new RunStop(
                DirectRunStatus.ExecutionFailure,
                $"what_snapshot_unavailable: the proposed files could not be preserved ({e.GetType().Name}: {e.Message}), so the proposal was not recorded",
                run.Snapshot);
        }

        // The same files must still be there, byte for byte, once everything about them was established.
        var again = await ComposeAsync(definition, layout, signal.BaseSpecs, ct).ConfigureAwait(false);

        return again.Set.Equals(candidate.Set)
            ? proposal
            : throw new WhatCandidateRejectedException("the specification files changed while the proposal was being read.");
    }

    private async Task<WhatCandidate> ComposeAsync(DirectTaskDefinition definition, SpecificationLayout layout, IReadOnlyList<string> basePaths, CancellationToken ct)
    {
        try
        {
            var documents = await SpecificationReader.ReadDocumentsAsync(definition.WorkspacePath, layout, ct).ConfigureAwait(false);

            return WhatSets.Compose(layout, documents, basePaths);
        }
        catch (ArgumentException e)
        {
            throw new WhatCandidateRejectedException(Problem(e));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new WhatCandidateRejectedException($"the specification files could not be read: {e.Message}");
        }
    }

    private static string Problem(ArgumentException e) => e.Message.Split(" (Parameter", 2)[0];

    /// <summary>
    /// Before anything relies on an approved WHAT: whether the project files still say it. When they do not, the controller records that the WHAT is reopened
    /// (exactly as evidence the agent reports does) and returns the delta for the Primary; nothing is rebound to the new files. Files that cannot be read stop the
    /// run instead. Null when there is no approved WHAT or it is current.
    /// </summary>
    private async Task<ReclassificationStep?> TryReopenDriftedWhatAsync(RunState run, DirectTaskDefinition definition, ImplementationState baseline, int turn, CancellationToken ct)
    {
        if (run.Snapshot!.Task.ApprovedWhat is not { } approved)
            return null;

        var currency = await WhatCurrency.ObserveAsync(SpecificationReader, definition.WorkspacePath, approved.Artifacts, ct).ConfigureAwait(false);

        if (currency.IsCurrent)
            return null;

        if (currency.Status == WhatCurrencyStatus.Unavailable)
            return Stopped(run, $"approved_what_unavailable: whether the approved WHAT still stands could not be established ({Bound(currency.Describe())}), so nothing relied on it");

        if (_clarifications is not { } support)
            return Stopped(run, $"approved_what_drifted: the approved WHAT no longer matches the project files ({Bound(currency.Describe())}) and this run cannot reopen it");

        if (run.Snapshot.Task.ReclassificationRefusal(ReclassificationStage.What) is { } refusal)
            return Stopped(run, $"approved_what_drifted: the approved WHAT no longer matches the project files ({Bound(currency.Describe())}) and it cannot be reopened: {refusal}");

        var evidence = Bound($"The approved WHAT's files no longer say what was approved: {currency.Describe()}", Reclassification.MaxEvidenceLength);
        var current = await ObserveAsync(run, definition, ct).ConfigureAwait(false);

        var step = await RecordReclassificationAsync(
            run, support, definition, ReclassificationStage.What, evidence, DriftReason, turn, session: null, baseline, current, ReclassificationOrigin.Controller, ct).ConfigureAwait(false);

        if (step.Stop is null)
            run.Notes.Add($"the approved WHAT no longer matched the project files and was reopened for a new proposal: {Bound(currency.Describe())}");

        return step;
    }

    /// <summary>A resumed conversation may no longer hold where the approved WHAT is, so what takes it up again points at the files. Unchanged without an approved WHAT.</summary>
    private static string WithWhatAnchor(WorkflowTask task, string prompt)
        => task.ApprovedWhat is { } approved
            ? $"{prompt}{Environment.NewLine}{Environment.NewLine}The approved WHAT in force:{Environment.NewLine}{WhatText.Anchor(approved, forWork: true)}"
            : prompt;

    private static DirectRunResult UnresolvedDrift(RunState run, int limit)
        => Build(
            run,
            DirectRunStatus.ExecutionFailure,
            $"reclassification_unresolved: the approved WHAT no longer matches the project files and was reopened, but no turn is left for a new proposal in {limit} turn(s)",
            run.Snapshot);

    /// <summary>
    /// Gives a reopened WHAT to the Primary, whoever was working: a Worker's delegation ended with the semantic revision it was made for.
    /// </summary>
    private async Task<(Actor Actor, AgentSessionId Session, string Prompt)> HandReopenedWhatToPrimaryAsync(
        RunState run,
        DirectTaskDefinition definition,
        Actor actor,
        AgentSessionId session,
        ReclassificationStep step,
        CancellationToken ct)
        => actor.IsWorker
            ? await ReturnToPrimaryAsync(run, definition, step.Prompt!, ct).ConfigureAwait(false)
            : (actor, session, RolePrompts.WithDirective(actor.Audience, step.Prompt!));
}
