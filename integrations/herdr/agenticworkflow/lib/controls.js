// What the person can do with a task right now. Pure.
//
// Controls are derived only from the read model's own offer (pendingRequest.allowedActions, recovery.actions, missingBindings). A control the model does not offer is
// not shown; a control it offers but whose request cannot be built (a stale proposal, say) is shown disabled with the reason.

import { abortRequest, acceptRequest, answerRequest, approveRequest, bindRequest, canChangeProfile, continueRequest, requestChangesRequest } from "./commands.js";
import { blockedOperationReason, finalizationOf, finalizationText, recoveryOf, recoveryText } from "./finalization.js";
import { NO_CHANGE_EARLIER_TEXT, NO_CHANGE_RESULT, UNVERIFIED_TEXT, noChangeOf } from "./model.js";
import { profileChoices } from "./roles.js";
import { answerProblem, approvedAwaitsRecovery, approvedGate, approvedProblem, filesProblem, proposalAwaitsRecovery, proposalSections, specificationOf } from "./specification.js";
import { blockMarker, missingReasonText, roleLabel, stageLabel } from "./text.js";

/**
 * The decision panel for the task's open request, or null when nothing is being asked of the person at the workflow level.
 * `kind` is the read model's own request kind, so each type has its own panel.
 */
export function decisionPanel(task) {
  const pending = task?.pendingRequest;
  if (!pending) return null;
  if (pending.kind === "native_agent_interaction") return null;
  const gate = (task.gates ?? []).find((g) => g.id === pending.gateId) ?? null;
  const stale = gate && !gate.isCurrent;
  const staleNote = stale ? "This is no longer current: the task moved while you were reading. You can still send it back or abort." : null;
  const panel = { kind: pending.kind, gateId: pending.gateId, staleNote, content: [], specifications: [], inputs: [], actions: [] };

  switch (pending.kind) {
    case "clarify_answer":
      panel.title = "The agent has a question";
      panel.content = [{ heading: "Question", text: gate?.clarification?.question ?? "" }, { heading: "Why it asks", text: gate?.clarification?.reason ?? "" }];
      panel.staleNote = staleNote ?? answerProblem(task);
      panel.inputs = [{ id: "answer", label: "Your answer", multiline: true }];
      panel.actions = [action("answer", "Send answer", (t, v) => answerRequest(t, v.answer), "primary", pending), action("abort", "Abort task", (t) => abortRequest(t), "danger", pending)];
      break;
    case "what_approval":
      panel.title = "Decide the WHAT";
      panel.content = proposalSections(task, gate, "what");
      panel.specifications = documents(gate);
      panel.staleNote = staleNote ?? proposalWarning(task, gate);
      panel.inputs = [{ id: "feedback", label: "Feedback (needed to request changes)", multiline: true }];
      panel.actions = [
        action("approve", "Approve WHAT", (t) => approveRequest(t), "primary", pending),
        action("request_changes", "Request changes", (t, v) => requestChangesRequest(t, v.feedback), "secondary", pending),
        action("abort", "Abort task", (t) => abortRequest(t), "danger", pending),
      ];
      break;
    case "how_approval":
      panel.title = "Decide the HOW";
      panel.content = proposalSections(task, gate, "how");
      panel.specifications = documents(gate);
      panel.staleNote = staleNote ?? proposalWarning(task, gate);
      panel.inputs = [{ id: "feedback", label: "Feedback (needed to request changes)", multiline: true }];
      panel.actions = [
        action("approve", "Approve HOW", (t) => approveRequest(t), "primary", pending),
        action("request_changes", "Request changes", (t, v) => requestChangesRequest(t, v.feedback), "secondary", pending),
        action("abort", "Abort task", (t) => abortRequest(t), "danger", pending),
      ];
      break;
    case "accept_decision":
      panel.title = noChangeOf(task, gate?.binding?.implementationRevisionId) ? `ACCEPT: ${NO_CHANGE_RESULT.toLowerCase()}` : "ACCEPT the result";
      panel.content = acceptContent(task, gate);
      panel.specifications = documents(approvedGate(task, "what"), approvedGate(task, "how"));
      panel.inputs = [{ id: "feedback", label: "Feedback (needed to request changes)", multiline: true }];
      panel.actions = [
        action("accept", "Accept", (t) => acceptRequest(t), "primary", pending),
        action("request_changes", "Request changes", (t, v) => requestChangesRequest(t, v.feedback), "secondary", pending),
        action("abort", "Abort task", (t) => abortRequest(t), "danger", pending),
      ];
      break;
    default:
      panel.title = "A decision is waiting";
      panel.actions = [action("abort", "Abort task", (t) => abortRequest(t), "danger", pending)];
  }
  // While a finalization of the workspace is interrupted its files are not authoritative: the decision says so first, whatever it is about.
  panel.blocked = blockedOperationReason(task);
  // A blocked recovery is told in full by the task's own notice above the decision; here only what it means for the decision is said.
  const recovery = recoveryOf(task)?.completed ? null : (panel.blocked ?? recoveryText(recoveryOf(task)));
  if (recovery) {
    // The files cannot be read until then, which is all those two sections would say again.
    panel.content = panel.content.filter((c) => !/(^|: )Project files$|^Warning: approved files$/.test(c.heading));
    panel.content.unshift({ heading: "Specifications unavailable", text: recovery });
  }
  panel.actions = panel.actions.filter((a) => a.offered);
  // A decision the workflow permits but the controller is known to refuse now stays shown, disabled, with the controller's own reason.
  panel.unavailable = unavailableReasons(task);
  return panel;
}

/** The decisions the read model lists as legal but refused as things are now (`operational.unavailableActions`), by action, with why. */
const unavailableReasons = (task) => Object.fromEntries((task.operational?.unavailableActions ?? []).map((u) => [u.action, u.explanation]));

const ACTION_KEY = { answer: "answer", approve: "approve", request_changes: "request_changes", accept: "accept", abort: "abort" };

function action(id, label, build, style, pending) {
  return { id, label, style, build, offered: (pending.allowedActions ?? []).includes(ACTION_KEY[id]) };
}

/** What to warn of above a proposal's decision: nothing while its files only wait for a recovery that needs no one. */
const proposalWarning = (task, gate) => (proposalAwaitsRecovery(task, gate) ? null : filesProblem(task, gate));

/** The file sets of these gates that can be read on demand. */
const documents = (...gates) => gates.map(specificationOf).filter(Boolean);

/** The result of a verification run, then each configured check on its own line. */
function verificationText(run, currency) {
  const result = run?.outcome ? `${run.outcome} (${currency})` : "not run";
  const checks = run?.checks ?? [];
  return checks.length ? `${result}\n\nConfigured checks:\n\n${checks.map((c) => `- ${c.checkId}: ${c.outcome}`).join("\n")}` : result;
}

/** What is being accepted: the content that was approved, and the evidence it rests on. */
function acceptContent(task, gate) {
  const out = [];
  const finalization = finalizationText(finalizationOf(task));
  if (finalization) out.push({ heading: "On ACCEPT", text: finalization });
  for (const stage of ["what", "how"]) {
    const approved = approvedGate(task, stage);
    if (approved) out.push(...proposalSections(task, approved).map((s) => ({ ...s, heading: `Approved ${stageLabel(stage)}: ${s.heading}` })));
  }
  const drifted = approvedAwaitsRecovery(task) ? null : approvedProblem(task);
  if (drifted) out.push({ heading: "Warning: approved files", text: drifted });
  const v = task.verification;
  const run = (v.runs ?? []).find((r) => r.id === gate?.binding?.verificationRunId) ?? (v.runs ?? []).find((r) => r.id === v.currentRunId);
  const ordinal = gate?.binding?.semanticOrdinal ?? task.semanticRevision.ordinal;
  const noChange = noChangeOf(task, gate?.binding?.implementationRevisionId);
  if (noChange) {
    out.push({ heading: `Result: ${NO_CHANGE_RESULT}`, text: `${noChange.categoryText} · ${noChange.currency} · semantic revision ${ordinal}\n\nNothing was implemented.${noChange.followsChanges ? ` ${NO_CHANGE_EARLIER_TEXT}` : ""}` });
    out.push({ heading: "Reason", text: noChange.rationale });
    out.push({ heading: "Evidence", text: noChange.evidence });
  } else out.push({ heading: "Implementation", text: `${task.implementation.currency} · semantic revision ${ordinal}` });
  if (run?.outcome === "unavailable") out.push({ heading: "Verification: NOT VERIFIED", text: UNVERIFIED_TEXT });
  else out.push({ heading: "Verification", text: verificationText(run, v.currency) });
  if (task.review.status !== "none") out.push({ heading: "REVIEW", text: `${String(task.review.status).replace(/_/g, " ")}` });
  if (task.proof.status !== "none") out.push({ heading: "PROVE", text: `${String(task.proof.status).replace(/_/g, " ")}` });
  if (task.operational?.workingTree === "changed") out.push({ heading: "Warning", text: "The working tree changed after this result was recorded. It cannot be accepted as it stands." });
  return out;
}

/**
 * Applies a panel action to the task the person is looking at: the typed request, or the reason it cannot be sent.
 * Always rebuilt from the task passed in, so it carries exactly the gate, revision and hash currently shown.
 */
export function buildFromPanel(task, panel, actionId, values) {
  const found = (panel?.actions ?? []).find((a) => a.id === actionId);
  if (!found) return { ok: false, reason: "That action is not offered here." };
  if (panel.blocked) return { ok: false, reason: panel.blocked };
  const built = found.build(task, values ?? {});
  return built.ok && panel.unavailable?.[actionId] ? { ok: false, reason: panel.unavailable[actionId] } : built;
}

/** Whether an action is worth enabling at all (its request can be built from what is shown). Inputs are not considered: those are checked on send. */
export function actionAvailability(task, panel) {
  return Object.fromEntries(
    (panel?.actions ?? []).map((a) => {
      const built = panel.blocked ? { ok: false, reason: panel.blocked } : a.build(task, { answer: "x", feedback: "x" });
      // The request can be built, yet the controller is known to refuse it now: the read model says so (`operational.unavailableActions`).
      const probe = built.ok && panel.unavailable?.[a.id] ? { ok: false, reason: panel.unavailable[a.id] } : built;
      return [a.id, probe.ok ? { enabled: true } : { enabled: false, reason: probe.reason }];
    }),
  );
}

// ---- blocked / recovery ----------------------------------------------------------------------------------------------------------

/** The recovery card for a BLOCKED task: why, and only the legal actions. */
export function recoveryPanel(task) {
  if (task?.state !== "blocked") return null;
  const legal = task.recovery?.actions ?? [];
  const missing = task.missingBindings ?? [];
  const actions = [];
  const blocked = blockedOperationReason(task);
  if (legal.includes("continue")) actions.push({ id: "continue", label: missing.length ? "Resume workflow (choose a profile first)" : "Resume workflow", style: "primary", disabled: Boolean(blocked) || missing.length > 0, reason: blocked ?? (missing.length ? "A role still needs a profile." : null), build: (t) => continueRequest(t) });
  if (legal.includes("abort")) actions.push({ id: "abort", label: "Abort task", style: "danger", disabled: Boolean(blocked), reason: blocked, build: (t) => abortRequest(t) });
  // A Worker that could not be started, and never did, is repaired by choosing another profile for it before resuming.
  const changeRole = blockMarker(task.block) === "worker_unavailable" && canChangeProfile(task, "worker") ? "worker" : null;
  return { reason: task.block?.reason ?? task.stateReason, kind: task.block?.kind ?? "other", pendingWork: task.recovery?.pendingWork ?? null, blocked, actions, noActions: actions.length === 0, changeRole };
}

export const RESUME_HELP = "Resume workflow goes back to the same agent conversation and asks it to continue from the current revision. Only that resumed work counts, judged by the workflow signals and the controller's own checks; text in the terminal never does.";

/**
 * What a BLOCKED task whose work can be resumed says about the agent still shown in Herdr: the controller is not listening to it, so a turn typed there changes nothing.
 * Null when there is nothing to resume, no agent is shown, or an agent at rest belongs to a block that already names its own cause.
 * @param agents the task's shown agents (lib/agents.js)
 */
export function blockedAgentNote(task, agents) {
  if (task?.state !== "blocked" || !(task.recovery?.actions ?? []).includes("continue") || !(agents ?? []).length) return null;
  if (agents.some((a) => a.state === "working" || a.state === "blocked"))
    return "The agent is active in its terminal, but the workflow is BLOCKED: nothing it does there is recorded until you resume the workflow.";
  return blockMarker(task.block) ? null : "Agent turn finished without a workflow status signal. Workflow remains blocked.";
}

// ---- missing bindings ------------------------------------------------------------------------------------------------------------

/** One card per role that needs a profile, with the project's profiles the controller can run for it. Nothing is preselected: the person picks. */
export function bindingCards(task, profiles) {
  const options = profileChoices(profiles).filter((o) => !o.disabled);
  return (task?.missingBindings ?? []).map((m) => ({
    role: m.role,
    roleLabel: roleLabel(m.role),
    why: missingReasonText(m.reason),
    options,
    build: (t, profile) => bindRequest(t, m.role, profile),
  }));
}

// ---- native agent ----------------------------------------------------------------------------------------------------------------

export { stageLabel };
