// Typed controller requests, built from the task read model the person is looking at. Pure.
//
// A decision is never inferred from text. Each builder reads the exact gate, semantic revision, content hash and (for ACCEPT) implementation and verification the read
// model currently shows, and refuses (fails closed, with a reason) when the model does not offer that decision. The controller checks the same bindings again and refuses
// a stale one; nothing here is a substitute for that check, it only means the cockpit never sends a decision the model does not offer.

import { AWAITING_RECOVERY_TEXT, finalizationBlocked, finalizationOf } from "./finalization.js";
import { answerProblem, approvedAwaitsRecovery, approvedProblem, filesProblem, proposalAwaitsRecovery } from "./specification.js";

const refuse = (reason) => ({ ok: false, reason });
const accept = (request) => ({ ok: true, request });

export const MAX_FEEDBACK = 4000;
export const MAX_ANSWER = 4000;
export const MAX_OBJECTIVE = 16000;

const gateOf = (task, id) => (task?.gates ?? []).find((g) => g.id === id) ?? null;

/** The open gate the person is asked about, with its kind, or a reason there is none. */
function openGate(task, kinds) {
  const pending = task?.pendingRequest;
  if (!pending || !pending.gateId) return { reason: "Nothing is waiting for your decision." };
  const gate = gateOf(task, pending.gateId);
  if (!gate) return { reason: "The gate this decision is about is not in the task any more. Refresh." };
  if (!kinds.includes(gate.type)) return { reason: "The open gate is not of the kind this decision is for." };
  return { pending, gate };
}

const allows = (pending, action) => (pending.allowedActions ?? []).includes(action);

export function approveRequest(task) {
  const found = openGate(task, ["what", "how"]);
  if (found.reason) return refuse(found.reason);
  const { pending, gate } = found;
  if (!allows(pending, "approve")) return refuse("Approving is not legal for this gate any more.");
  if (!gate.isCurrent) return refuse("This proposal is no longer current and cannot be approved.");
  if (proposalAwaitsRecovery(task, gate)) return refuse(AWAITING_RECOVERY_TEXT);
  const files = filesProblem(task, gate);
  if (files) return refuse(`${files} Send it back, or abort.`);
  const proposal = gate.type === "what" ? gate.what : gate.how;
  if (!proposal?.contentHash) return refuse("The proposal's content is not available to approve.");
  return accept({
    operation: "approve",
    proposal: gate.type,
    taskId: task.taskId,
    gateId: gate.id,
    semanticRevisionId: gate.binding.semanticRevisionId,
    contentHash: proposal.contentHash,
    presence: "attended",
  });
}

export function requestChangesRequest(task, feedback) {
  const found = openGate(task, ["what", "how", "accept"]);
  if (found.reason) return refuse(found.reason);
  const { pending, gate } = found;
  const text = String(feedback ?? "").trim();
  if (!text) return refuse("Say what to change; sending a gate back without feedback is not a request.");
  if (text.length > MAX_FEEDBACK) return refuse(`Feedback is limited to ${MAX_FEEDBACK} characters.`);
  if (!allows(pending, "request_changes")) return refuse("Requesting changes is not legal for this gate any more.");
  if (!gate.isCurrent) return refuse("This gate is no longer current and cannot be sent back.");
  const request = {
    operation: "request_changes",
    gate: gate.type,
    taskId: task.taskId,
    gateId: gate.id,
    semanticRevisionId: gate.binding.semanticRevisionId,
    feedback: text,
    presence: "attended",
  };
  if (gate.type === "accept") {
    request.implementationRevisionId = gate.binding.implementationRevisionId;
    request.verificationRunId = gate.binding.verificationRunId;
  }
  return accept(request);
}

export function acceptRequest(task) {
  const found = openGate(task, ["accept"]);
  if (found.reason) return refuse(found.reason);
  const { pending, gate } = found;
  if (!allows(pending, "accept")) return refuse("Accepting is not legal for this gate any more.");
  if (!gate.isCurrent) return refuse("This result is no longer current and cannot be accepted.");
  if (task.operational?.workingTree === "changed") return refuse("The working tree changed after this result was recorded, so it cannot be accepted. Send it back, or abort.");
  if (approvedAwaitsRecovery(task)) return refuse(AWAITING_RECOVERY_TEXT);
  const specification = approvedProblem(task);
  if (specification) return refuse(`${specification} Send it back, or abort.`);
  const finalization = finalizationOf(task);
  if (finalizationBlocked(finalization)) return refuse("Accepting cannot finalize the specifications now (see the reasons above). Send it back, or abort.");
  const { semanticRevisionId, implementationRevisionId, verificationRunId } = gate.binding;
  if (!implementationRevisionId || !verificationRunId) return refuse("The gate does not name the implementation and verification to accept.");
  const request = { operation: "accept", taskId: task.taskId, gateId: gate.id, semanticRevisionId, implementationRevisionId, verificationRunId };
  // The acceptance names the finalization it was shown: the controller refuses it if accepting would now do anything else.
  if (finalization) request.finalization = finalization.fingerprint;
  return accept(request);
}

export function answerRequest(task, answer) {
  const found = openGate(task, ["clarify"]);
  if (found.reason) return refuse(found.reason);
  const { pending, gate } = found;
  const text = String(answer ?? "").trim();
  if (!text) return refuse("Write an answer first.");
  if (text.length > MAX_ANSWER) return refuse(`An answer is limited to ${MAX_ANSWER} characters.`);
  if (!allows(pending, "answer")) return refuse("Answering is not legal for this question any more.");
  if (!gate.isCurrent) return refuse("This question is no longer current.");
  const specification = answerProblem(task);
  if (specification) return refuse(specification);
  return accept({
    operation: "answer_clarification",
    taskId: task.taskId,
    gateId: gate.id,
    semanticRevisionId: gate.binding.semanticRevisionId,
    answer: text,
    presence: "attended",
  });
}

/** The operations that start a stretch of agent work, and so may say where its agents are shown. */
const AGENT_WORK = new Set(["start_task", "answer_clarification", "approve", "request_changes", "continue_task"]);

/** The request with where to show its agents, when there is somewhere to say. A matter of display only: nothing the request decides changes. */
export function withDisplay(request, display) {
  return display && AGENT_WORK.has(request.operation) ? { ...request, display: { space: display.space } } : request;
}

/** Abort is legal at a gate (a stale one too) and when blocked; the gate is named when one is open, so the controller can check it is still the one meant. */
export function abortRequest(task) {
  const pending = task?.pendingRequest;
  if (pending?.gateId) {
    if (!allows(pending, "abort")) return refuse("Aborting is not legal here.");
    return accept({ operation: "abort", taskId: task.taskId, gateId: pending.gateId });
  }
  if (task?.state === "blocked" && (task.recovery?.actions ?? []).includes("abort")) return accept({ operation: "abort", taskId: task.taskId });
  return refuse("There is nothing to abort right now.");
}

export function continueRequest(task) {
  if (task?.state !== "blocked" || !(task.recovery?.actions ?? []).includes("continue")) return refuse("This task has no recoverable work to continue.");
  if ((task.missingBindings ?? []).length > 0) return refuse("A role still needs a profile. Choose one first.");
  return accept({ operation: "continue_task", taskId: task.taskId, presence: "attended" });
}

/** Whether the task needs a profile for the role and has none. */
export const needsProfile = (task, role) => (task?.missingBindings ?? []).some((m) => m.role === role);

/**
 * Whether a selected role can still be given another profile, to repair this task: only while nobody works on it (it is BLOCKED or waiting for the person, and no agent of it is
 * live, as one at a native prompt is) and the role never started. The Primary owns the task from the start, so it never can, and a Worker that Primary only rules out has
 * nothing to repair.
 */
export function canChangeProfile(task, role) {
  if (role === "primary" || !["blocked", "awaiting_human"].includes(task?.state) || task.operational?.liveness === "live") return false;
  if (role === "worker" && task.executionStrategy === "primary_only") return false;
  const entry = (task.roles ?? []).find((r) => r.role === role);
  return !!entry?.profile && entry.materialized === false;
}

/** Chooses the profile of one role of this task: a role that lacks one, or one that never started. Project defaults are not touched and nothing is resumed. */
export function bindRequest(task, role, profile) {
  if (!needsProfile(task, role) && !canChangeProfile(task, role)) {
    const started = (task?.roles ?? []).some((r) => r.role === role && r.materialized);
    return refuse(started ? "That role has already started for this task, so its profile cannot change." : "That role's profile cannot be chosen now.");
  }
  if (!profile) return refuse("Choose a profile for the role.");
  return accept({ operation: "bind_role", taskId: task.taskId, role, profile });
}

/**
 * A new task. `bindings` is `{primary, worker?, reviewer?, prover?}`: exactly the profiles the person was shown, passed through unchanged. Nothing is defaulted here: a missing
 * Primary profile is refused, and an absent worker, reviewer or prover is not named (the project's default applies; the controller refuses a start that needs a role nobody selected).
 */
export function startRequest({ objective, workspace, bindings, executionStrategy, acceptance, requireWhat, requireHow, requireReview, requireProve }) {
  const text = String(objective ?? "").trim();
  if (!text) return refuse("Describe what you want done.");
  if (text.length > MAX_OBJECTIVE) return refuse(`The objective is limited to ${MAX_OBJECTIVE} characters.`);
  if (!workspace || !/^([a-zA-Z]:[\\/]|\/)/.test(workspace)) return refuse("Choose the project folder (an absolute path).");
  if (!bindings?.primary) return refuse("Choose the profile the Primary runs under.");
  const chosen = {};
  for (const role of ["primary", "worker", "reviewer", "prover"]) if (bindings[role]) chosen[role] = bindings[role];
  const request = { operation: "start_task", objective: text, workingDirectory: workspace, workspace, bindings: chosen, presence: "attended" };
  if (executionStrategy) request.executionStrategy = executionStrategy;
  if (acceptance === "none" || acceptance === "human") request.acceptance = acceptance === "human" ? "human_required" : "not_required";
  if (requireWhat) request.requireWhat = true;
  if (requireHow) request.requireHow = true;
  if (requireReview) request.requireReview = true;
  if (requireProve) request.requireProve = true;
  return accept(request);
}
