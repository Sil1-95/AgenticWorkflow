// A task's roles as the person reads them: the profile selected for each, and whether a session of it ever started. Pure.
//
// A selection and a session are different things. Only the read model says whether a role materialized; Herdr's terminals only add what its agent is doing now. Nothing here
// infers that a selected role will run.

import { canChangeProfile, needsProfile } from "./commands.js";
import { assignmentOf } from "./supervision.js";
import { ROLES, describeProfile, roleLabel, shortId } from "./text.js";

const FINISHED = new Set(["completed", "cancelled", "failed"]);

const status = (text, tone) => ({ text, tone });

/** A role's binding as the person reads it. */
export function bindingText(binding) {
  const c = binding.configuration;
  return describeProfile({ profile: binding.profile?.id ?? binding.profile, harness: c?.harness, model: c?.model, reasoning: c?.reasoning });
}

/** Whether the task requires this independent stage, so its role is going to be needed. */
const stageRequired = (task, role) => {
  const stage = role === "reviewer" ? "review" : "prove";
  const view = role === "reviewer" ? task.review : task.proof;
  return (task.requirements?.[stage]?.origin ?? "none") !== "none" || !!view?.isDue;
};

/** The role whose agent the task's work is with now. */
const executorOf = (task) => (task.executor === "worker" ? "worker" : "primary");

/**
 * "Current" is the role the workflow belongs to now: the one `Now` names on Current. It claims no process. "Active" is stronger and kept for a live process: the controller's own
 * liveness for the current role, or an agent terminal Herdr shows working. Every other role is at rest, never started, or not needed.
 */
function statusOf(task, role, { selected, materialized, started, agents }) {
  if (agents.some((a) => a.state === "blocked")) return status("Waiting for you", "attention");
  if (agents.some((a) => a.state === "working")) return status("Active", "working");
  const finished = FINISHED.has(task.state);
  const now = finished ? null : assignmentOf(task).role;
  const live = task.state === "running" && task.operational?.liveness === "live";
  if (now === role) return live && materialized && !agents.length ?status("Active", "working") : status(materialized || !selected ? "Current" : "Current · not started", "working");
  if (agents.length) return status("Resting", "muted");
  if (materialized) {
    // The model names no holder (a stage it does not describe): the live executor is the one at work.
    const running = live && !now && executorOf(task) === role;
    if (finished) return started ? status("Finished", "muted") : status("Never started", "muted");
    if (running) return status("Active", "working");
    return started ? status("Resting", "muted") : status("Not started", "muted");
  }
  if (!selected) return needsProfile(task, role) ? status("Needs a profile", "attention") : status("Not selected", "muted");
  if (finished) return status("Never started", "muted");
  if (role === "worker" && task.executionStrategy === "primary_only") return status("Not used (Primary only)", "muted");
  if ((role === "reviewer" || role === "prover") && !stageRequired(task, role)) return status("Not required", "muted");
  return status("Not started", "muted");
}

/**
 * One entry per role, the Primary first: `{role, label, profile, profileId, status, tone, session, agents, changeable}`.
 * `profile` is the selection as shown (null when none), `agents` the role's agent terminals shown in Herdr, and `changeable` whether its profile may still be chosen for this
 * task.
 * @param agents the task's shown agents (lib/agents.js)
 */
export function rolesOf(task, agents = []) {
  const bindings = new Map((task.bindings ?? []).map((binding) => [binding.role, binding]));
  return ROLES.map((role) => {
    const entry = (task.roles ?? []).find((r) => r.role === role);
    const binding = bindings.get(role);
    const mine = agents.filter((a) => a.role === role);
    // The Primary owns the task from the start; any other role materializes when a conversation starts as its instance.
    const materialized = !!entry?.materialized;
    // So only a recorded conversation says the Primary ever started: one whose agent never came up has nothing at rest.
    const started = role !== "primary" || !!entry?.session;
    const { text, tone } = statusOf(task, role, { selected: !!binding, materialized, started, agents: mine });
    return {
      role,
      label: roleLabel(role),
      profile: binding ? bindingText(binding) : null,
      profileId: binding ? (binding.profile?.id ?? binding.profile) : null,
      status: text,
      tone,
      session: entry?.session ? shortId(entry.session) : null,
      agents: mine,
      changeable: canChangeProfile(task, role),
    };
  });
}

/**
 * The profiles a role of this task can be changed to: the project's configured profiles, the one selected now marked. Only a profile that can run here may be chosen, and none
 * is chosen for the person.
 * @param profiles the project inspection's profile list (id, harness, model, reasoning, usable, problems)
 */
export function profileChoices(profiles, currentId = null) {
  return (profiles ?? []).map((p) => {
    const current = p.id === currentId;
    const usable = p.usable !== false;
    return {
      id: p.id,
      label: describeProfile({ profile: p.id, harness: p.harness, model: p.model, reasoning: p.reasoning }),
      disabled: current || !usable,
      note: current ? "selected now" : usable ? null : (p.problems?.[0] ?? "cannot run here"),
    };
  });
}
