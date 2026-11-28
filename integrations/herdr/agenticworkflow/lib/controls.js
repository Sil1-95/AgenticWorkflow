// What the person can do with a task right now. Pure.
//
// Controls are derived only from the read model's own offer (pendingRequest.allowedActions, recovery.actions, missingBindings). A control the model does not offer is
// not shown; a control it offers but whose request cannot be built (a stale proposal, say) is shown disabled with the reason.

import { abortRequest, acceptRequest, answerRequest, approveRequest, bindRequest, canChangeProfile, continueRequest, requestChangesRequest } from "./commands.js";
import { NO_CHANGE_EARLIER_TEXT, NO_CHANGE_RESULT, UNVERIFIED_TEXT, noChangeOf } from "./model.js";
import { profileChoices } from "./roles.js";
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
  const panel = { kind: pending.kind, gateId: pending.gateId, staleNote, content: [], inputs: [], actions: [] };

  switch (pending.kind) {
    case "clarify_answer":
      panel.title = "The agent has a question";
      panel.content = [{ heading: "Question", text: gate?.clarification?.question ?? "" }, { heading: "Why it asks", text: gate?.clarification?.reason ?? "" }];
      panel.inputs = [{ id: "answer", label: "Your answer", multiline: true }];
      panel.actions = [action("answer", "Send answer", (t, v) => answerRequest(t, v.answer), "primary", pending), action("abort", "Abort task", (t) => abortRequest(t), "danger", pending)];
      break;
    case "what_approval":
      panel.title = "Decide the WHAT";
      panel.content = whatContent(gate?.what);
      panel.inputs = [{ id: "feedback", label: "Feedback (needed to request changes)", multiline: true }];
      panel.actions = [
        action("approve", "Approve WHAT", (t) => approveRequest(t), "primary", pending),
        action("request_changes", "Request changes", (t, v) => requestChangesRequest(t, v.feedback), "secondary", pending),
        action("abort", "Abort task", (t) => abortRequest(t), "danger", pending),
      ];
      break;
    case "how_approval":
      panel.title = "Decide the HOW";
      panel.content = howContent(gate?.how);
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
  panel.actions = panel.actions.filter((a) => a.offered);
  return panel;
}

const ACTION_KEY = { answer: "answer", approve: "approve", request_changes: "request_changes", accept: "accept", abort: "abort" };

function action(id, label, build, style, pending) {
  return { id, label, style, build, offered: (pending.allowedActions ?? []).includes(ACTION_KEY[id]) };
}

const section = (heading, text) => (text ? { heading, text } : null);
const compact = (items) => items.filter(Boolean);

function whatContent(w) {
  if (!w) return [{ heading: "WHAT", text: "The proposal is not available." }];
  return compact([
    section("Objective", w.objective),
    section("Required behavior", w.requiredBehavior),
    section("Scope", w.scope),
    section("Constraints", w.constraints),
    section("Non-goals", w.nonGoals),
    section("Acceptance conditions", w.acceptanceConditions),
    section("Rationale", w.rationale),
  ]);
}

function howContent(h) {
  if (!h) return [{ heading: "HOW", text: "The proposal is not available." }];
  return compact([
    section("Strategy", h.strategy),
    section("Components", h.components),
    section("Data and control flow", h.dataAndControlFlow),
    section("Compatibility", h.compatibility),
    section("Risks and trade-offs", h.risksAndTradeoffs),
    section("Verification approach", h.verificationApproach),
    section("Rationale", h.rationale),
  ]);
}

/** The result of a verification run, then each configured check on its own line. */
function verificationText(run, currency) {
  const result = run?.outcome ? `${run.outcome} (${currency})` : "not run";
  const checks = run?.checks ?? [];
  return checks.length ? `${result}\n\nConfigured checks:\n\n${checks.map((c) => `- ${c.checkId}: ${c.outcome}`).join("\n")}` : result;
}

/** What is being accepted: the content that was approved, and the evidence it rests on. */
function acceptContent(task, gate) {
  const out = [];
  const what = [...(task.gates ?? [])].reverse().find((g) => g.type === "what" && g.status === "approved");
  if (what?.what) out.push({ heading: "Approved WHAT", text: `${what.what.objective}\n\n${what.what.requiredBehavior}` });
  const how = [...(task.gates ?? [])].reverse().find((g) => g.type === "how" && g.status === "approved");
  if (how?.how) out.push({ heading: "Approved HOW", text: how.how.strategy });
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
  return found.build(task, values ?? {});
}

/** Whether an action is worth enabling at all (its request can be built from what is shown). Inputs are not considered: those are checked on send. */
export function actionAvailability(task, panel) {
  return Object.fromEntries(
    (panel?.actions ?? []).map((a) => {
      const probe = a.build(task, { answer: "x", feedback: "x" });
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
  if (legal.includes("continue")) actions.push({ id: "continue", label: missing.length ? "Resume workflow (choose a profile first)" : "Resume workflow", style: "primary", disabled: missing.length > 0, reason: missing.length ? "A role still needs a profile." : null, build: (t) => continueRequest(t) });
  if (legal.includes("abort")) actions.push({ id: "abort", label: "Abort task", style: "danger", disabled: false, reason: null, build: (t) => abortRequest(t) });
  // A Worker that could not be started, and never did, is repaired by choosing another profile for it before resuming.
  const changeRole = blockMarker(task.block) === "worker_unavailable" && canChangeProfile(task, "worker") ? "worker" : null;
  return { reason: task.block?.reason ?? task.stateReason, kind: task.block?.kind ?? "other", pendingWork: task.recovery?.pendingWork ?? null, actions, noActions: actions.length === 0, changeRole };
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
