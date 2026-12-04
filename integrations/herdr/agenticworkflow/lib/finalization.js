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
    lines.push("Automatic recovery stopped and needs you.");
    if (recovery.conflictPath) lines.push(`Conflicting file: ${recovery.conflictPath}`);
    if (recovery.conflict) lines.push(recovery.conflict);
  } else {
    lines.push("AgenticWorkflow finishes recovery by itself before work can continue: when its controller starts, or when you decide or start a task in this project.");
    lines.push(recovery.accepted ? "The accepted specifications are completed exactly as accepted." : "It was never accepted, so nothing was promoted and it is simply discarded.");
  }
  lines.push(`Owner: ${recovery.owner}`);
  return lines.join("\n");
}

const CLEANUP_PENDING_TEXT = "The accepted finalization finished. Only its leftover record is still to be removed, which AgenticWorkflow does by itself before the specifications are read again.";

/** A list's short line for a recovery that needs the person. */
export const recoveryLine = (conflict) => (conflict?.conflictPath ? `Specification recovery stopped at ${conflict.conflictPath}` : "Specification recovery stopped and needs inspection");

/** Whether the person's ACCEPT of this task is recorded and what remains is the controller's finalization, after which the task completes. */
export const isAcceptedFinalizing = (task) => task?.stageReason === "accepted_awaiting_completion";

/**
 * What the task whose ACCEPT stands says while its finalization is interrupted: the decision is made and nothing is asked again. Only a conflict (a file someone changed)
 * needs the person, and then the file is named.
 */
function acceptedNotice(recovery) {
  if (recovery.needsPerson) {
    const lines = ["Your ACCEPT is already recorded.", "Automatic recovery of the accepted finalization stopped and needs you."];
    if (recovery.conflictPath) lines.push(`Conflicting file: ${recovery.conflictPath}`);
    if (recovery.conflict) lines.push(recovery.conflict);
    return { id: "finalization_recovery", title: "Accepted — recovery needs you", text: lines.join("\n") };
  }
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
  if (recovery?.completed) return { id: "finalization_recovery", title: "Finalization cleanup pending", tone: "muted", text: recoveryText(recovery) };
  if (recovery && isAcceptedFinalizing(task) && recovery.owner === task.taskId) return acceptedNotice(recovery);
  return recovery ? { id: "finalization_recovery", title: recovery.needsPerson ? "Specification recovery needs you" : "Specifications temporarily unavailable", text: recoveryText(recovery) } : null;
}
