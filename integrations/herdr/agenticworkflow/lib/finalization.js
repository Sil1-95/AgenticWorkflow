// What accepting does to the project's specifications, as the cockpit shows it. Pure.
//
// On ACCEPT of a task with an approved WHAT or HOW the controller, never an agent, promotes the accepted files into the current specifications and archives the change. The read
// model carries that as `operational.finalization` (what, where, and whatever blocks it); the cockpit only tells it, and sends back the fingerprint of what it told so that the
// controller refuses the acceptance if accepting would do anything else.

const ROLE = { what: "WHAT", how: "HOW" };
const VERB = { create: "Create", replace: "Replace" };

/** The finalization the open ACCEPT gate will perform, or null when the task has no specification change. */
export const finalizationOf = (task) => task?.operational?.finalization ?? null;

/** Whether accepting cannot finalize the specifications now. */
export const finalizationBlocked = (finalization) => finalization?.status === "blocked";

/**
 * The semantic result, concisely: what becomes current truth, where the change is archived and what is left alone. The fingerprint is not here: it is a detail
 * (`finalizationFingerprint`).
 */
export function finalizationText(finalization) {
  if (!finalization) return null;
  const lines = [];
  if (finalizationBlocked(finalization)) {
    lines.push("Accepting is blocked: the change cannot be finalized into the current specifications. Nothing is changed; send the result back or abort.");
    for (const blocker of finalization.blockers ?? []) lines.push(`- ${blocker}`);
    lines.push("");
  } else {
    if (finalization.acceptanceEscalated) lines.push("This run was configured without acceptance. Your ACCEPT is required anyway: accepting finalizes approved WHAT/HOW into the current specifications.");
    lines.push("When you accept, the controller finalizes the specifications (no agent does):");
  }
  for (const file of finalization.files ?? []) {
    if (file.action === "unchanged") lines.push(`- Keep current ${ROLE[file.role]} as it is: ${file.path}`);
    else lines.push(`- ${VERB[file.action]} the current ${ROLE[file.role]}: ${file.path}`);
  }
  lines.push(`- Archive the change: ${finalization.change} -> ${finalization.archiveTo}`);
  const others = finalization.unaffectedCount ?? 0;
  lines.push(others === 0 ? "- No other current specification file exists." : `- ${others} other current specification file${others === 1 ? " is" : "s are"} not touched.`);
  return lines.join("\n");
}

/** The identity of what is shown: a detail for diagnostics, and what an acceptance names. */
export const finalizationFingerprint = (task) => finalizationOf(task)?.fingerprint ?? null;

/** The interrupted finalization of the task's workspace, or null: while it exists the current specification files are not authoritative. */
export const recoveryOf = (task) => task?.operational?.finalizationRecovery ?? null;

/**
 * Why the current specifications cannot be trusted yet, in plain words. An ordinary interruption is recovered by the controller by itself before any work proceeds; only a
 * conflict (a file someone changed) needs the person, and then the file is named. No half-applied file is shown as current.
 */
export function recoveryText(recovery) {
  if (!recovery) return null;
  if (recovery.completed) return `${CLEANUP_PENDING_TEXT}\nOwner: ${recovery.owner}`;
  const lines = ["Specification finalization was interrupted.", "Current specification files are not authoritative yet."];
  if (recovery.needsPerson) {
    lines.push("Automatic recovery stopped and needs you. Automatic retries have stopped.");
    if (recovery.conflictPath) lines.push(`Conflicting file: ${recovery.conflictPath}`);
    if (recovery.conflict) lines.push(recovery.conflict);
  } else {
    lines.push("AgenticWorkflow finishes recovery by itself before work can continue: its controller retries it while it runs, and a decision or a new task in this project finishes it first.");
    lines.push(recovery.accepted ? "The accepted specifications are completed exactly as accepted." : "It was never accepted, so nothing was promoted and it is simply discarded.");
  }
  lines.push(`Owner: ${recovery.owner}`);
  return lines.join("\n");
}

const CLEANUP_PENDING_TEXT = "The accepted finalization finished. Only its leftover record is still to be removed, which AgenticWorkflow does by itself before the specifications are read again.";

/** A list's short line for a recovery that needs the person. */
export const recoveryLine = (conflict) => (conflict?.conflictPath ? `Specification recovery stopped at ${conflict.conflictPath}` : "Specification recovery stopped and needs inspection");

/**
 * What to say once the controller has recorded a decision, as `{tone, text}`: `done`, unless it answers that the ACCEPT is recorded and its finalization did not finish.
 * That is never a refusal: the decision stands and only the completion is outstanding.
 */
export function recordedOutcome(done, reply) {
  const unfinished = reply?.unfinishedFinalization;
  if (!unfinished) return { tone: "good", text: done };
  if (unfinished.needsPerson)
    return { tone: "attention", text: `ACCEPT recorded.\nFinalization stopped and needs you; the task is not completed yet. Automatic retries have stopped; the task says what to repair.\n${unfinished.detail}` };
  return { tone: "muted", text: `ACCEPT recorded.\nFinalization was interrupted and is still pending; the task is not completed yet.\nNo action is required: the controller retries it by itself.\nWhat stopped it: ${unfinished.detail}` };
}

/** Whether the person's ACCEPT of this task is recorded and what remains is the controller's finalization, after which the task completes. */
export const isAcceptedFinalizing = (task) => task?.stageReason === "accepted_awaiting_completion";

/** The finalization that is not finished, whether the controller recovers it by itself or it waits for a person, or null: none, or only the leftover of a finished one. */
export const unfinishedRecoveryOf = (task) => {
  const recovery = recoveryOf(task);
  return recovery && !recovery.completed ? recovery : null;
};

/** Whether a finalization record guards the project's files and the controller removes it without anyone's help. */
export const recoversByItself = (task) => recoveryOf(task)?.needsPerson === false;

export const AWAITING_RECOVERY_TEXT = "Temporarily unavailable while specification finalization completes. No action is required; this decision will become available again automatically.";

/** The recovery that stopped and waits for a person, or null: none, or one the controller finishes by itself. */
export const blockedRecoveryOf = (task) => {
  const recovery = unfinishedRecoveryOf(task);
  return recovery?.needsPerson ? recovery : null;
};

export const ACCEPTED_CONFLICT_LABEL = "Accepted — recovery needs you";
export const ACCEPTED_BLOCKED_LABEL = "Accepted — not completed; specification recovery is blocked";

export const NOT_AUTHORITATIVE_TEXT = "Current specification files are not authoritative while specification recovery is unfinished.";

/** A recovery the controller finishes by itself is stated quietly; one that stopped asks for attention. */
const recoveryTone = (recovery) => (recovery.needsPerson ? "attention" : "muted");

/** Whether the task ended without the ACCEPT that promotes: what was approved in it was given and stays on record, but never became the project's. */
export const endedUnpromoted = (task) => task?.state === "cancelled" || task?.state === "failed";

/**
 * The heading over what the task rests on. A task that ended without ACCEPT makes nothing authoritative. While a finalization is unfinished the specification files are
 * not authoritative either, so what is listed is only called binding.
 */
export const authorityTitleOf = (task) => (endedUnpromoted(task) ? "As the task ended" : unfinishedRecoveryOf(task) ? "Binding now" : "Authoritative now");

/** What stands beside what is authoritative now while a recovery is unfinished, or null: the current specification files are not it. */
export function authorityNoticeOf(task) {
  const recovery = unfinishedRecoveryOf(task);
  if (!recovery) return null;
  return { text: NOT_AUTHORITATIVE_TEXT, tone: recoveryTone(recovery) };
}

/**
 * Where a task whose ACCEPT stands is while a recovery is blocked: `owned` when the recovery is known to be this task's, `blocked` when the project's recovery cannot be
 * attributed to it (an unreadable record names no owner, and none is guessed). Null when nothing is blocked or the task is not waiting for its completion.
 */
export function acceptedRecoveryOf(task) {
  const recovery = blockedRecoveryOf(task);
  if (!recovery || !isAcceptedFinalizing(task)) return null;
  return recovery.owner === task.taskId ? "owned" : "blocked";
}

/** How the person gets a repaired recovery going again; the owner is named only when the record names it. */
function resumeStep(runId) {
  return runId ? `then run \`aw continue ${runId}\`` : "then start a task in this project";
}

/** What the task whose ACCEPT stands says once its recovery stopped: the decision stands, the files cannot be trusted, where it stopped and what to do. */
function stoppedNotice(task, recovery, owned) {
  const path = recovery.conflictPath;
  const lines = owned
    ? ["Specification recovery stopped.", "Your ACCEPT is already recorded, but current specification files cannot be treated as authoritative until this conflict is resolved."]
    : ["Specification recovery of this project is blocked.", "Your ACCEPT is already recorded and the task is not completed. Current specification files cannot be treated as authoritative until the recovery is resolved."];
  if (path) lines.push("", `Conflict: ${path}`);
  lines.push("", `Automatic retries have stopped. Required action: ${path ? "resolve the conflict at that file" : "restore or repair what is named below"}, ${resumeStep(task.taskId)}.`);
  if (recovery.conflict) lines.push("", recovery.conflict);
  return { id: "finalization_recovery", title: owned ? ACCEPTED_CONFLICT_LABEL : ACCEPTED_BLOCKED_LABEL, tone: owned ? "attention" : "blocked", text: lines.join("\n") };
}

/** What the task whose ACCEPT stands says while its finalization is only interrupted: the decision is made, nothing is asked again and the controller finishes it. */
function finalizingNotice() {
  return {
    id: "finalization_recovery",
    title: "Accepted — finalization interrupted",
    tone: "muted",
    text: "Your ACCEPT is already recorded.\nCurrent specification files are temporarily unavailable while AgenticWorkflow finishes the accepted finalization.\nRecovery will resume automatically before further work proceeds.",
  };
}

/** The notice that heads the task while the finalization of its workspace is interrupted. */
export function recoveryNotice(task) {
  const recovery = recoveryOf(task);
  if (!recovery) return null;
  if (recovery.completed) return { id: "finalization_recovery", title: "Finalization cleanup pending", tone: "muted", text: recoveryText(recovery) };
  const accepted = acceptedRecoveryOf(task);
  if (accepted) return stoppedNotice(task, recovery, accepted === "owned");
  if (isAcceptedFinalizing(task) && recovery.owner === task.taskId) return finalizingNotice();
  return { id: "finalization_recovery", title: recovery.needsPerson ? "Specification recovery needs you" : "Specifications temporarily unavailable", tone: recoveryTone(recovery), text: recoveryText(recovery) };
}

/**
 * Why no decision or resume can be recorded now, or null. While a recovery is blocked every one of them is refused by the controller, which recovers the workspace before
 * it records anything; an interruption it can recover by itself blocks nothing here, because the operation itself recovers first.
 */
export function blockedOperationReason(task) {
  const recovery = blockedRecoveryOf(task);
  if (!recovery) return null;
  const owner = recovery.owner === "unknown" ? null : recovery.owner;
  return `Not available while specification recovery is blocked: nothing proceeds while the current specification files are not authoritative. Repair what is named in the recovery notice, ${resumeStep(owner)}.`;
}
