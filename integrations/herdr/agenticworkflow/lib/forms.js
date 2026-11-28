// The New Task form. Pure: it turns what the person chose into a typed request, and says what is incomplete, field by field.
//
// The project's configuration supplies the defaults, the person chooses the task's profiles and execution strategy, and nothing here substitutes one for another. Selecting a
// profile starts nothing: a role is held to being able to run only when this task cannot start without it.
//
// A validator returns [{field, message}] in the order the fields appear on screen, so the first entry is where a failed submit takes the person. `aw` remains the authority: these
// rules only say early what it would refuse.

import { MAX_OBJECTIVE, startRequest } from "./commands.js";
import { DEFAULT_STRATEGY, ROLES, describeProfile, isStrategy, roleLabel } from "./text.js";
import { needsTrust } from "./trust.js";

const error = (field, message) => ({ field, message });

/** One profile as the person reads it everywhere: profile id → harness → model (or native default) → reasoning (or native default). */
export function profileOption(p) {
  return {
    id: p.id,
    label: describeProfile({ profile: p.id, harness: p.harness, model: p.model, reasoning: p.reasoning }),
    harness: p.harness,
    usable: p.usable !== false,
    problems: p.problems ?? [],
    description: p.description ?? null,
  };
}

export const profileOptions = (profiles) => (profiles ?? []).map(profileOption);

/** Where the New Task form stands, from the project inspection. `ready` means the project has a valid configuration; otherwise the person is sent to set it up. */
export function newTaskContext(inspection) {
  if (!inspection) return { ready: false, state: "unknown", message: "Choose a project folder.", profiles: [] };
  if (!inspection.workspaceExists) return { ready: false, state: "no_workspace", message: inspection.problems?.[0] ?? "That folder does not exist.", profiles: [] };
  if (inspection.configState === "missing") return { ready: false, state: "needs_init", message: "This project is not set up for AgenticWorkflow yet.", profiles: [] };
  if (inspection.configState === "invalid") return { ready: false, state: "invalid", message: "This project's configuration is not valid.", problems: inspection.problems ?? [], profiles: [] };
  return {
    ready: true,
    state: "ready",
    workspace: inspection.workspace,
    acceptance: inspection.project?.acceptance ?? "human",
    checkCount: (inspection.project?.checks ?? []).length,
    commands: inspection.commands ?? null,
    profiles: profileOptions(inspection.profiles),
    executionStrategy: inspection.project?.executionStrategy ?? DEFAULT_STRATEGY,
    configuredRoles: Object.fromEntries(ROLES.map((role) => [role, inspection.project?.roles?.[role] ?? null])),
    prerequisitesMissing: (inspection.prerequisites ?? []).filter((p) => !p.met).map((p) => `${p.name}: ${p.problem ?? "not available"}`),
  };
}

const profileOf = (context, id) => context.profiles.find((p) => p.id === id);
const problemOf = (profile) => profile.problems.join("; ") || "unavailable";

/**
 * What New Task starts with: the project's strategy, ACCEPT requirement and default profile for every role that has one. A default Primary that cannot run here is not selected,
 * because no task starts without it. The other defaults stay selected even then: they matter only if the task comes to use them.
 */
export function newTaskDefaults(context) {
  if (!context?.ready) return { primary: null, worker: null, reviewer: null, prover: null, executionStrategy: DEFAULT_STRATEGY, acceptance: null };
  const defaults = Object.fromEntries(ROLES.map((role) => [role, profileOf(context, context.configuredRoles[role])?.id ?? null]));
  if (defaults.primary && !profileOf(context, defaults.primary).usable) defaults.primary = null;
  return { ...defaults, executionStrategy: context.executionStrategy, acceptance: context.acceptance };
}

export const strategyOf = (context, form) => form?.executionStrategy ?? context?.executionStrategy ?? DEFAULT_STRATEGY;

/** A Worker has to be chosen, and be able to run, when the task delegates execution. Otherwise it is only a capability the task may use. */
export const workerRequired = (context, form) => strategyOf(context, form) === "delegate_execution";

/** Whether the task cannot start without this role: the Primary always, the others when the strategy or the person's requirements say so. */
export function roleRequired(context, form, role) {
  if (role === "primary") return true;
  if (role === "worker") return workerRequired(context, form);
  return !!(role === "reviewer" ? form?.requireReview : form?.requireProve);
}

/**
 * The choices for one role, the project's default marked. A profile that cannot run here can be selected only for a role the task can start without. "None" is offered only where
 * the role can stay empty: it is optional here and the project has no default for it (a default applies to every new task unless another profile is named).
 */
export function roleOptions(context, form, role) {
  const required = roleRequired(context, form, role);
  const configured = context.configuredRoles[role];
  const none = required || configured ? [] : [{ id: "", label: "None", note: null }];
  return [...none, ...context.profiles.map((p) => ({ id: p.id, label: p.label, disabled: !p.usable && required, note: !p.usable ? problemOf(p) : p.id === configured ? "project default" : null }))];
}

/** What is worth saying under a role's selector beyond what the role is for: a selection or a default that cannot run here. Null when there is nothing to add. */
export function roleNote(context, form, role) {
  const selected = profileOf(context, form?.[role]);
  if (selected) return selected.usable || roleRequired(context, form, role) ? null : `'${selected.id}' cannot run here now (${problemOf(selected)}). It matters only if this task uses the ${roleLabel(role)}.`;
  if (role !== "primary") return null;
  const configured = profileOf(context, context.configuredRoles.primary);
  return configured && !configured.usable ? `The project's default Primary '${configured.id}' cannot run here (${problemOf(configured)}), so nothing is selected.` : null;
}

const MISSING = {
  primary: "Choose the profile the Primary runs under.",
  worker: "Delegate execution needs a Worker: choose its profile.",
  reviewer: "REVIEW is required: choose the Reviewer's profile.",
  prover: "PROVE is required: choose the Prover's profile.",
};

export function validateNewTask(context, form) {
  if (!context?.ready) return [error("project", context?.message ?? "The project is not ready.")];
  const errors = [];
  if (needsTrust(context.commands)) errors.push(error("commands", "Review and trust the project's commands before starting a task."));
  const objective = String(form.objective ?? "").trim();
  if (!objective) errors.push(error("objective", "Describe what you want done."));
  else if (objective.length > MAX_OBJECTIVE) errors.push(error("objective", `The objective is limited to ${MAX_OBJECTIVE} characters (now ${objective.length}).`));

  if (!isStrategy(strategyOf(context, form))) errors.push(error("executionStrategy", "Choose the execution strategy."));

  for (const role of ROLES) {
    const id = form[role];
    const required = roleRequired(context, form, role);
    if (!id) {
      if (required) errors.push(error(role, MISSING[role]));
      continue;
    }
    const p = profileOf(context, id);
    if (!p) errors.push(error(role, `The profile '${id}' is not one of this project's profiles.`));
    else if (!p.usable && required) errors.push(error(role, `The profile '${id}' cannot be run here: ${problemOf(p)}.`));
  }

  if (context.checkCount === 0 && (form.acceptance ?? context.acceptance) === "none")
    errors.push(error("acceptance", "This project defines no verification check, so nothing can complete the work for you: choose 'I decide'."));
  return errors;
}

/**
 * Checks the New Task form and builds the start request. The request carries exactly what the person was shown: the strategy, and every role that has a profile selected. A role
 * the task cannot start without must be one the controller can run, so the request never relies on a substitution.
 */
export function newTaskRequest(context, form) {
  const errors = validateNewTask(context, form);
  if (errors.length) return { ok: false, reason: errors[0].message, errors };
  return startRequest({
    objective: form.objective,
    workspace: context.workspace,
    bindings: Object.fromEntries(ROLES.map((role) => [role, form[role]])),
    executionStrategy: strategyOf(context, form),
    acceptance: form.acceptance,
    requireWhat: !!form.requireWhat,
    requireHow: !!form.requireHow,
    requireReview: !!form.requireReview,
    requireProve: !!form.requireProve,
  });
}
