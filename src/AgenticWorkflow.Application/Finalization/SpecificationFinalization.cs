using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Application.Finalization;

/// <summary>
/// The person's ACCEPT is recorded and stands, and finalizing what was accepted did not finish: the task is accepted and not completed. Never a refusal.
/// </summary>
/// <param name="NeedsPerson">False for an interruption the controller retries by itself; true when recovery stopped at something only a person can resolve.</param>
/// <param name="ConflictPath">The file recovery stopped at, when it needs a person and one is named.</param>
/// <param name="Detail">What stopped the finalization.</param>
/// <param name="UnexpectedFailure">The type of a failure nothing here foresaw, for the host's log; null for an interruption or a conflict that was recognized.</param>
public sealed record UnfinishedFinalization(bool NeedsPerson, string? ConflictPath, string Detail, string? UnexpectedFailure = null);

/// <summary>A recorded ACCEPT and how far its finalization got.</summary>
/// <param name="Change">The task as it now stands: completed, or accepted and not completed.</param>
/// <param name="Unfinished">Null when the task was completed.</param>
public sealed record AcceptedFinalization(TaskChange Change, UnfinishedFinalization? Unfinished);

/// <summary>
/// Recording an ACCEPT failed and the run's history could not be read to tell whether it was recorded. Deliberately not a refusal: nothing may say that nothing was
/// recorded, so nothing prepared is discarded either, and the next recovery decides from the history.
/// </summary>
public sealed class AcceptanceUnconfirmedException(TaskId taskId, Exception cause)
    : Exception(
        $"Whether your ACCEPT of run {taskId} was recorded could not be confirmed ({cause.Message}). Nothing was discarded: the run's history decides, and recovery follows it. "
        + $"'aw status {taskId}' shows where the run stands.",
        cause);

/// <summary>
/// How accepting a change finalizes its specifications, and how an interrupted finalization is recovered.
/// <para>
/// The order is fixed: the exact accepted result is prepared in a journal (the workspace is untouched); the workspace-level <see cref="PendingFinalization"/> guard is
/// made durable (from then on the current specification files are not authoritative); the person's ACCEPT of exactly that finalization is recorded in the run's own
/// history, which is the only authority for it; only then are the current specifications promoted and the change archived; the result is verified; and last the task's
/// COMPLETED is recorded, as a separate fact, and the journal and the record are removed. ACCEPT authorizes the finalization, COMPLETED says it finished.
/// </para>
/// <para>
/// Recovery only moves forward. Without an ACCEPT in the run's history nothing in the workspace changed, so the prepared finalization is simply discarded. With one, the
/// journal's exact accepted result is completed (what is already done is recognized), verified, and the task completed, before any other work may read the specifications.
/// A record that says ACCEPT where the history holds none is never guessed at: recovery stops and names the run and gate. Once the history holds the COMPLETED, the
/// accepted result was verified before it was recorded, so only the leftovers are removed: the workspace is not touched again, whatever it holds by then.
/// </para>
/// </summary>
/// <param name="recovered">Told the run whose accepted finalization a recovery found or brought to COMPLETED, so the host can bring its own notes of the run up to date.</param>
/// <param name="mayPass">
/// Whether a failure to read the owning run's history may pass by itself (the file is held, the store is busy). Such a failure ends one attempt and notes nothing;
/// any other means the history cannot be read, which stops recovery until a person repairs it. Without it, an I/O or access failure may pass.
/// </param>
public sealed class SpecificationFinalization(
    ISpecificationFinalizer finalizer,
    IPendingFinalizationStore pending,
    Func<TaskId, string> journalDirectory,
    Func<TaskId, CancellationToken, Task<WorkflowTaskService>> openTasks,
    Action<TaskId>? recovered = null,
    Func<Exception, bool>? mayPass = null)
{
    private const int AcquireAttempts = 20;
    private static readonly TimeSpan AcquireDelay = TimeSpan.FromMilliseconds(100);

    public ISpecificationFinalizer Finalizer { get; } = finalizer ?? throw new ArgumentNullException(nameof(finalizer));

    public IPendingFinalizationStore Pending { get; } = pending ?? throw new ArgumentNullException(nameof(pending));

    public string JournalDirectory(TaskId taskId) => journalDirectory(taskId);

    /// <summary>The plan for <paramref name="task"/>, or null when it has no specification change to finalize.</summary>
    public Task<FinalizationPlan?> PlanAsync(ISpecificationDocumentReader reader, string workspacePath, WorkflowTask task, CancellationToken cancellationToken)
        => FinalizationPlanner.PlanAsync(reader, Finalizer, workspacePath, task, cancellationToken);

    /// <summary>
    /// Recovers an interrupted finalization of the workspace, if there is one, before the caller goes on. Refuses while the finalization is genuinely live in another
    /// process, and when recovery cannot safely continue (a conflict). Does nothing, and takes no lock, when there is nothing to recover.
    /// </summary>
    public async Task RecoverAsync(string workspacePath, CancellationToken cancellationToken)
    {
        if (FindOrRefuse(workspacePath) is null)
            return;

        using var ownership = await AcquireAsync(workspacePath, cancellationToken).ConfigureAwait(false);

        await RecoverOwnedAsync(workspacePath, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Takes the workspace's finalization ownership for as long as the caller decides something about a run, after recovering an interrupted finalization: no other process
    /// finalizes or recovers this workspace meanwhile, and nothing is decided against a workspace that is not authoritative.
    /// </summary>
    public async Task<IDisposable> EnterAsync(string workspacePath, CancellationToken cancellationToken)
    {
        var ownership = await AcquireAsync(workspacePath, cancellationToken).ConfigureAwait(false);

        try
        {
            await RecoverOwnedAsync(workspacePath, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            ownership.Dispose();

            throw;
        }

        return ownership;
    }

    /// <summary>
    /// One attempt to finish the workspace's interrupted finalization without waiting for anyone: false when another process owns it right now, true when nothing is
    /// left to recover. Throws as <see cref="RecoverAsync"/> does when the attempt fails.
    /// </summary>
    public async Task<bool> TryRecoverAsync(string workspacePath, CancellationToken cancellationToken)
    {
        if (FindOrRefuse(workspacePath) is null)
            return true;

        using var ownership = Pending.TryAcquireOwnership(workspacePath);

        if (ownership is null)
            return false;

        await RecoverOwnedAsync(workspacePath, cancellationToken).ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Completes the finalization of a task whose ACCEPT is recorded and that is not completed yet. Refuses, saying why, when it cannot: nothing the person accepted is ever
    /// reconstructed, so a task whose workspace record is gone stays accepted and not completed.
    /// </summary>
    public async Task CompleteAcceptedAsync(WorkflowTaskService tasks, TaskId taskId, string workspacePath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        await RecoverAsync(workspacePath, cancellationToken).ConfigureAwait(false);

        var task = (await tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false)).Task;

        if (task.WorkflowState != WorkflowState.Completed)
            throw new GateRefusedException(GateRefusal.FinalizationBlocked, MissingRecord(JournalDirectory(taskId)));
    }

    /// <summary>What every refusal over damaged, unreadable or lost recovery material ends with: what must not be done, and where that leaves it when the material is gone.</summary>
    public const string UnrestorableGuidance = "Do not reconstruct accepted content, and do not delete the recovery record as a workaround. "
        + "If the required material cannot be restored, recovery stays safely blocked and needs manual recovery outside the currently supported product path.";

    /// <summary>What is said of an accepted task that has no workspace record: it cannot be completed, and what it was to become is not guessed.</summary>
    public static string MissingRecord(string journalDirectory)
        => "Your ACCEPT is recorded, but the workspace record of its finalization is missing, so the finalization cannot be completed and nothing is guessed. "
           + "The current specification files may be only partly finalized: compare them with the accepted change before relying on them. "
           + $"Whatever was kept of the accepted result is at '{journalDirectory}'. Restore the missing record. {UnrestorableGuidance}";

    /// <summary>
    /// The finalization of an accepted task, in the order the type's summary gives. Called with the workspace's ownership held (<see cref="EnterAsync"/>). The person's ACCEPT
    /// is recorded in the run's own history before the first current specification changes; if it cannot be, nothing was changed and everything prepared is forgotten. From then
    /// on it only finishes the work, here or in a later recovery: the decision was made, so nothing met afterwards (a cancellation or a failure nothing foresaw included)
    /// leaves this method as an exception, and what did not finish is returned.
    /// </summary>
    public async Task<AcceptedFinalization> AcceptAsync(
        WorkflowTaskService tasks,
        TaskId taskId,
        GateId gateId,
        FinalizationPlan plan,
        string workspacePath,
        CancellationToken cancellationToken)
    {
        var journal = JournalDirectory(taskId);

        try
        {
            await Finalizer.PrepareAsync(workspacePath, journal, plan, taskId.ToString(), gateId.ToString(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is FinalizationConflictException or FinalizationFailedException)
        {
            throw new GateRefusedException(GateRefusal.FinalizationBlocked, $"The accepted change could not be finalized: {e.Message} Nothing was recorded.");
        }

        var record = new PendingFinalization(workspacePath, taskId.ToString(), gateId.ToString(), plan.Fingerprint, journal, Accepted: false);

        await EstablishGuardAsync(record, cancellationToken).ConfigureAwait(false);

        var accepted = await RecordAcceptanceAsync(tasks, record, cancellationToken).ConfigureAwait(false);

        // The ACCEPT is recorded. Everything below only finishes it.
        return await FinalizeRecordedAsync(tasks, taskId, record with { Accepted = true }, accepted, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Promotes and completes an ACCEPT that was just recorded. It never throws: whatever happens, the caller is told that the ACCEPT stands, and the task is reported
    /// completed only when the history holds its COMPLETED. What did not finish stays guarded by the workspace's record, which a later recovery rolls forward.
    /// </summary>
    private async Task<AcceptedFinalization> FinalizeRecordedAsync(
        WorkflowTaskService tasks,
        TaskId taskId,
        PendingFinalization record,
        TaskChange accepted,
        CancellationToken cancellationToken)
    {
        TaskChange completed;

        try
        {
            TryNoteAcceptance(record);

            if (await TryPromoteAsync(record, cancellationToken).ConfigureAwait(false) is { } stopped)
                return new AcceptedFinalization(accepted, stopped);

            // Null means the completion was already recorded, which is what was to be done.
            completed = await RecordCompletionAsync(tasks, taskId, cancellationToken).ConfigureAwait(false)
                        ?? new TaskChange(await tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false), []);
        }
        catch (Exception e)
        {
            // The failure may have come after the COMPLETED was written: only the history says.
            if (await TryReadAsync(tasks, taskId).ConfigureAwait(false) is not { Task.WorkflowState: WorkflowState.Completed } snapshot)
                return new AcceptedFinalization(accepted, Interrupted(e, cancellationToken));

            completed = new TaskChange(snapshot, []);
        }

        await TryCleanUpCompletedAsync(record).ConfigureAwait(false);

        return new AcceptedFinalization(completed, Unfinished: null);
    }

    /// <summary>What an exception that ended the finalization of a recorded ACCEPT is told as. One nothing foresaw is named as such, never passed off as an ordinary interruption.</summary>
    private UnfinishedFinalization Interrupted(Exception failure, CancellationToken cancellationToken)
    {
        if (failure is OperationCanceledException && cancellationToken.IsCancellationRequested)
            return new UnfinishedFinalization(NeedsPerson: false, ConflictPath: null, "The finalization was cancelled before it finished.");

        if (failure is GateRefusedException || MayPass(failure))
            return new UnfinishedFinalization(NeedsPerson: false, ConflictPath: null, failure.Message);

        var type = failure.GetType().Name;

        return new UnfinishedFinalization(NeedsPerson: false, ConflictPath: null, $"An unexpected failure occurred while finalizing ({type}: {failure.Message}).", type);
    }

    /// <summary>
    /// Removes what a completed finalization leaves, as far as that goes now. Nothing about it can change what is reported: the task is completed, and a leftover is met
    /// again, with whatever is wrong with it, by the next recovery.
    /// </summary>
    private async Task TryCleanUpCompletedAsync(PendingFinalization record)
    {
        try
        {
            await TryCleanUpAsync(record, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Makes the guard durable. Before it is, nothing in the workspace or the run changed and everything prepared is forgotten.</summary>
    private async Task EstablishGuardAsync(PendingFinalization record, CancellationToken cancellationToken)
    {
        try
        {
            Pending.Write(record);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await ForgetAsync(record, cancellationToken).ConfigureAwait(false);

            throw new GateRefusedException(GateRefusal.FinalizationBlocked, $"The finalization could not be recorded ({e.Message}). Nothing was recorded and nothing was changed.");
        }
    }

    /// <summary>
    /// Records the person's ACCEPT in the run's history, the authority for everything that follows. If it cannot be recorded nothing in the workspace was changed: what was
    /// prepared is forgotten and the refusal says so. The history is the judge when the outcome is unclear, because the acceptance may have been recorded all the same.
    /// </summary>
    private async Task<TaskChange> RecordAcceptanceAsync(WorkflowTaskService tasks, PendingFinalization record, CancellationToken cancellationToken)
    {
        var gateId = new GateId(Guid.Parse(record.GateId));
        var taskId = new TaskId(Guid.Parse(record.RunId));
        TaskSnapshot basis;

        try
        {
            basis = await tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Nothing was appended: the run could not even be read.
            await ForgetAsync(record, cancellationToken).ConfigureAwait(false);

            throw NotAccepted(gateId, e);
        }

        try
        {
            return await tasks.AuthorizeAcceptanceAsync(basis, gateId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // A failure or a cancellation may come after the append: the history is the judge, and it is asked whatever was cancelled.
            var found = await TryReadAsync(tasks, taskId).ConfigureAwait(false);

            if (found?.Task.DecisionFor(gateId) is { Action: GateAction.Accept })
                return new TaskChange(found, []);

            // These say by themselves that the history was not appended to.
            if (found is null && e is not (StaleWorkflowStateException or CompletionNotEligibleException or DomainException))
                throw new AcceptanceUnconfirmedException(taskId, e);

            if (e is OperationCanceledException)
                throw;

            await ForgetAsync(record, cancellationToken).ConfigureAwait(false);

            throw NotAccepted(gateId, e);
        }
    }

    /// <summary>The refusal of an ACCEPT that is known not to have been recorded.</summary>
    private static GateRefusedException NotAccepted(GateId gateId, Exception failure) => failure switch
    {
        StaleWorkflowStateException => new GateRefusedException(GateRefusal.StateMoved, $"The run changed while the decision was being made; nothing was recorded. {failure.Message}"),
        CompletionNotEligibleException or DomainException => new GateRefusedException(GateRefusal.NotCurrent, $"Gate {gateId} cannot be accepted: {failure.Message} Nothing was recorded and nothing was changed."),
        _ => new GateRefusedException(GateRefusal.FinalizationBlocked, $"The acceptance could not be recorded ({failure.Message}). Nothing was recorded and nothing was changed."),
    };

    /// <summary>The task as its history has it now, or null when it cannot be read. Never cancelled: it is asked to find out what a cancelled or failed step left.</summary>
    private static async Task<TaskSnapshot?> TryReadAsync(WorkflowTaskService tasks, TaskId taskId)
    {
        try
        {
            return await tasks.LoadAsync(taskId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Notes in the record that the run's history holds the ACCEPT. Only a cache for recovery to cross-check: the history is the authority, so failing to note it changes nothing.</summary>
    private void TryNoteAcceptance(PendingFinalization record)
    {
        try
        {
            Pending.Write(record);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private PendingFinalization? TryFind(string workspacePath)
    {
        try
        {
            return Pending.Find(workspacePath);
        }
        catch (Exception e) when (e is FinalizationConflictException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Promotes what was accepted and verifies it: null when that is done, else what stopped it. A conflict is noted in the workspace's record, so nothing retries it by itself.</summary>
    private async Task<UnfinishedFinalization?> TryPromoteAsync(PendingFinalization record, CancellationToken cancellationToken)
    {
        try
        {
            await Finalizer.PromoteAsync(record, cancellationToken).ConfigureAwait(false);

            return null;
        }
        catch (FinalizationConflictException e)
        {
            NoteBlocked(record, e);

            return new UnfinishedFinalization(NeedsPerson: true, e.Path, SpecificationAuthorityUnavailableException.Describe(record.RunId, e.Path, e.Message));
        }
        catch (Exception e) when (e is FinalizationFailedException or IOException or UnauthorizedAccessException)
        {
            return new UnfinishedFinalization(NeedsPerson: false, ConflictPath: null, e.Message);
        }
    }

    /// <summary>Notes where recovery stopped in the workspace's record, so every reader can say so.</summary>
    private void NoteBlocked(PendingFinalization record, FinalizationConflictException conflict)
    {
        try
        {
            Pending.Write(record with { BlockedPath = conflict.Path, BlockedReason = conflict.Message });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Whoever stopped here says so all the same, and the next attempt finds it again.
        }
    }

    private GateRefusedException Blocked(PendingFinalization record, FinalizationConflictException conflict)
    {
        NoteBlocked(record, conflict);

        return new GateRefusedException(GateRefusal.FinalizationBlocked, SpecificationAuthorityUnavailableException.Describe(record.RunId, conflict.Path, conflict.Message));
    }

    /// <summary>Why whatever asked for a recovery cannot proceed. It says whose finalization this is, because whoever asks may be asking about another task.</summary>
    private static GateRefusedException NotRecovered(PendingFinalization record, UnfinishedFinalization stopped)
        => new(
            GateRefusal.FinalizationBlocked,
            stopped.NeedsPerson
                ? stopped.Detail
                : $"The specification finalization of run {record.RunId}, whose ACCEPT is recorded, could not be completed just now ({stopped.Detail}). Current specification files are not "
                  + $"authoritative yet. The controller retries it by itself while it runs, and 'aw continue {record.RunId}' tries at once.");

    private async Task RecoverOwnedAsync(string workspacePath, CancellationToken cancellationToken)
    {
        if (FindOrRefuse(workspacePath) is not { } record)
            return;

        var taskId = new TaskId(Guid.Parse(record.RunId));
        var gateId = new GateId(Guid.Parse(record.GateId));
        var (tasks, task) = await OpenAsync(record, taskId, cancellationToken).ConfigureAwait(false);

        // The run's history is the authority on whether the person accepted. The record only says what to finish.
        if (task.DecisionFor(gateId) is not { Action: GateAction.Accept })
        {
            if (record.Accepted)
                throw Blocked(record, new FinalizationConflictException(
                    $"the workspace record says gate {gateId} was accepted, but the history of run {taskId} holds no such acceptance. Restore the record or the history that is wrong. {UnrestorableGuidance}"));

            // No ACCEPT was ever recorded, so nothing in the workspace was promoted: the prepared result is not the project's truth and is simply forgotten.
            await DiscardUnacceptedAsync(record, cancellationToken).ConfigureAwait(false);

            return;
        }

        // COMPLETED is recorded only over a verified result, so a completed run leaves nothing to promote: its journal and record are leftovers, however damaged, and the
        // workspace may have moved on since.
        if (task.WorkflowState != WorkflowState.Completed)
        {
            if (!await Finalizer.HasJournalAsync(record.JournalDirectory, cancellationToken).ConfigureAwait(false))
            {
                throw Blocked(record, new FinalizationConflictException(
                    $"the record of the accepted result ('{record.JournalDirectory}') is missing, so the finalization cannot be completed. Restore that directory, and "
                    + $"recovery continues the next time the workspace is used. {UnrestorableGuidance}"));
            }

            if (await TryPromoteAsync(record, cancellationToken).ConfigureAwait(false) is { } stopped)
                throw NotRecovered(record, stopped);

            await RecordCompletionAsync(tasks, taskId, cancellationToken).ConfigureAwait(false);
        }

        recovered?.Invoke(taskId);

        await TryCleanUpAsync(record, cancellationToken).ConfigureAwait(false);
    }

    private bool MayPass(Exception failure) => mayPass?.Invoke(failure) ?? failure is IOException or UnauthorizedAccessException;

    /// <summary>The workspace's record, if it has one. A record that cannot be used refuses the work: nothing is discarded or completed from it.</summary>
    private PendingFinalization? FindOrRefuse(string workspacePath)
    {
        try
        {
            return Pending.Find(workspacePath);
        }
        catch (FinalizationConflictException e)
        {
            throw new GateRefusedException(GateRefusal.FinalizationBlocked, $"{e.Message} The specification files are not authoritative until it is resolved.");
        }
    }

    private async Task DiscardUnacceptedAsync(PendingFinalization record, CancellationToken cancellationToken)
    {
        try
        {
            await ForgetAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GateRefusedException(
                GateRefusal.FinalizationBlocked,
                $"A finalization that was never accepted could not be discarded ({e.Message}). Nothing was promoted; it is discarded the next time the workspace is used.");
        }
    }

    /// <summary>
    /// Forgets what was prepared for a task whose open gate was just decided without accepting it: it can never be accepted. Only a leftover, so failing to remove it
    /// changes nothing.
    /// </summary>
    public async Task TryDiscardPreparedAsync(TaskId taskId, CancellationToken cancellationToken)
    {
        try
        {
            await Finalizer.DiscardAsync(JournalDirectory(taskId), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async Task<(WorkflowTaskService Tasks, WorkflowTask Task)> OpenAsync(PendingFinalization record, TaskId taskId, CancellationToken cancellationToken)
    {
        try
        {
            var tasks = await openTasks(taskId, cancellationToken).ConfigureAwait(false);

            return (tasks, (await tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false)).Task);
        }
        catch (Exception e) when (e is not OperationCanceledException && MayPass(e))
        {
            throw new GateRefusedException(
                GateRefusal.FinalizationBlocked,
                $"Run {taskId}, whose history decides whether the finalization is completed or discarded, could not be read just now ({e.Message}). Nothing was completed or discarded; it is tried again.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw Blocked(record, new FinalizationConflictException($"run {taskId}, whose history decides whether the finalization is completed or discarded, could not be read ({e.Message})"));
        }
    }

    /// <summary>
    /// Records the task's COMPLETED, which the controller does last, once the accepted result is verified: a separate fact from the person's ACCEPT. Null when it was already
    /// recorded. The task is reloaded for each attempt, because a recovery runs against whatever the history holds now.
    /// </summary>
    public async Task<TaskChange?> RecordCompletionAsync(WorkflowTaskService tasks, TaskId taskId, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var snapshot = await tasks.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);

            if (snapshot.Task.WorkflowState == WorkflowState.Completed)
                return null;

            try
            {
                return await tasks.CompleteAcceptedAsync(snapshot, cancellationToken).ConfigureAwait(false);
            }
            catch (StaleWorkflowStateException) when (attempt < 3)
            {
            }
            catch (Exception e) when (e is DomainException or StaleWorkflowStateException)
            {
                throw new GateRefusedException(
                    GateRefusal.FinalizationBlocked,
                    $"The specifications were finalized as accepted, but run {taskId} could not be completed: {e.Message}");
            }
        }
    }

    /// <summary>The finalization is complete: forgets the journal, then the record that guards the workspace. An interrupted cleanup is finished by the next recovery.</summary>
    private async Task TryCleanUpAsync(PendingFinalization record, CancellationToken cancellationToken)
    {
        try
        {
            await ForgetAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async Task ForgetAsync(PendingFinalization record, CancellationToken cancellationToken)
    {
        await Finalizer.DiscardAsync(record.JournalDirectory, cancellationToken).ConfigureAwait(false);
        Pending.Clear(record.Workspace);
    }

    private async Task<IDisposable> AcquireAsync(string workspacePath, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < AcquireAttempts; attempt++)
        {
            if (Pending.TryAcquireOwnership(workspacePath) is { } ownership)
                return ownership;

            await Task.Delay(AcquireDelay, cancellationToken).ConfigureAwait(false);
        }

        throw new GateRefusedException(
            GateRefusal.StateMoved,
            "A specification finalization of this workspace is in progress in another process, so nothing was changed. Nothing was recorded; try again when it has finished.");
    }
}
