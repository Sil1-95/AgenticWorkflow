// The project configuration form, used to set a project up and to edit it. Pure: it turns the form into the typed choices `aw project init` and `aw project update` take,
// and says what is incomplete, field by field. The cockpit never writes or reads the configuration file itself.
//
// Detected values and the starter profile are suggestions only: they become part of a request when the person has them in the form and presses the button. Editing starts
// from exactly what `aw` loaded, and whatever the person leaves alone is sent back as it was, including what this form does not show.
//
// A validator returns [{field, message}] in the order the fields appear on screen. `aw` remains the authority: these rules only say early what it would refuse, and whatever
// it refuses is placed back beside the field it is about.

import { CUSTOM_MODEL, capabilityOf, chosenModel, selectionErrors } from "./harness.js";
import { ID_RULE, idFromName, isId } from "./ids.js";
import { DEFAULT_STRATEGY, ROLES, isStrategy, roleLabel } from "./text.js";

/** The profile setup proposes, shown and edited like any other: Claude Code with its own model and reasoning. It exists only once the person saves it. */
export const STARTER_PROFILE = Object.freeze({ key: "starter", name: "claude-default", harness: "claude-code", model: "", reasoning: "" });
export const CUSTOM_TOOLCHAIN = "custom";
export const NO_CHECKS_TITLE = "No predefined verification checks yet";

export const MAX_TIMEOUT_SECONDS = 7200;
export const MAX_TURNS = 20;
const MAX_DESCRIPTION = 200;
const RESERVED_CHECK_IDS = ["workspace_scope", "workspace_stable"];
/** Programs `aw` refuses as a new check, because they run other programs from text. */
const INTERPRETERS = ["bash", "sh", "zsh", "fish", "cmd", "powershell", "pwsh", "wsl", "env", "xargs", "sudo", "start"];

const error = (field, message) => ({ field, message });
const programName = (executable) => String(executable).split(/[\\/]/).pop().replace(/\.[^.]*$/, "").toLowerCase();

// ---- references ------------------------------------------------------------------------------------------------------------------

/** How the form refers to a profile row, so that renaming the row never loses or silently changes a role's choice. */
export const rowRef = (key) => `row:${key}`;

/** The profile id a role's choice stands for, or null. */
export function profileIdOf(form, ref) {
  if (!ref) return null;
  const row = (form.profiles ?? []).find((p) => rowRef(p.key) === ref);
  return row ? idFromName(row.name) : null;
}

// ---- the starting content ----------------------------------------------------------------------------------------------------------

/** The starting content of the setup form: detected values and the starter profile, offered as suggestions the person edits and confirms. */
export function initDraft(inspection) {
  const s = inspection?.suggestions ?? {};
  return {
    toolchain: s.toolchain ?? "",
    toolchainEvidence: s.evidence ?? [],
    checks: (s.checks ?? []).map((c) => ({ name: c.id, executable: c.executable, arguments: [...(c.arguments ?? [])], timeoutSeconds: c.timeoutSeconds })),
    writable: [],
    protectedPaths: [],
    acceptance: "",
    executionStrategy: DEFAULT_STRATEGY,
    maxTurns: "",
    profiles: [{ ...STARTER_PROFILE }],
    primary: rowRef(STARTER_PROFILE.key),
    worker: "",
    reviewer: "",
    prover: "",
    allowCommands: undefined,
    operatingNotes: undefined,
  };
}

/** The starting content of the edit form: the configuration `aw project config` loaded. Each check and profile keeps what it was, so leaving it alone changes nothing. */
export function editDraft(config) {
  const profiles = (config?.profiles ?? []).map((p, i) => {
    const original = { id: p.id, harness: p.harness, model: p.model ?? null, reasoning: p.reasoning ?? null };
    return { key: `e${i}`, name: p.id, harness: p.harness, model: p.model ?? "", reasoning: p.reasoning ?? "", description: p.description ?? "", original };
  });
  const refOf = (id) => {
    if (!id) return "";
    const row = profiles.find((p) => p.name === id);
    return row ? rowRef(row.key) : id;
  };
  return {
    toolchain: config?.toolchain ?? "",
    toolchainEvidence: [],
    checks: (config?.verification ?? []).map((c) => ({
      name: c.id,
      executable: c.executable,
      arguments: [...(c.arguments ?? [])],
      timeoutSeconds: c.timeoutSeconds,
      description: c.description ?? undefined,
      original: { id: c.id, executable: c.executable, arguments: [...(c.arguments ?? [])] },
    })),
    writable: [...(config?.writable ?? [])],
    protectedPaths: [...(config?.protected ?? [])],
    acceptance: config?.acceptance ?? "",
    executionStrategy: config?.executionStrategy ?? DEFAULT_STRATEGY,
    maxTurns: config?.maxTurns ? String(config.maxTurns) : "",
    profiles,
    ...Object.fromEntries(ROLES.map((role) => [role, refOf(config?.roles?.[role])])),
    allowCommands: config?.allowCommands ?? undefined,
    operatingNotes: config?.operatingNotes ?? undefined,
  };
}

// ---- lines -----------------------------------------------------------------------------------------------------------------------

/** Splits one line of arguments into a list without shell semantics: whitespace-separated, no quoting or expansion. Anything needing more is edited in the file. */
export function splitArguments(text) {
  return String(text ?? "").split(/\s+/).filter(Boolean);
}

/** The arguments a check's line stands for. A line left as it was shown keeps the arguments it was loaded with, spaces inside one included. */
export function argumentsOf(text, original) {
  return original && String(text ?? "") === original.join(" ") ? [...original] : splitArguments(text);
}

export function splitLines(text) {
  return String(text ?? "").split(/\r?\n/).map((l) => l.trim()).filter(Boolean);
}

const writablePaths = (form) => (form.writable ?? []).map((p) => p.trim()).filter(Boolean);

// ---- profiles --------------------------------------------------------------------------------------------------------------------

/** A profile row's harness selection, in the shape the harness rules read. */
export const selectionOf = (p) => ({ harness: p.harness ?? null, model: p.model ?? "", customModel: p.customModel ?? "", reasoning: p.reasoning ?? "" });

/** How a loaded model that the harness does not list is shown: as the exact name it is, under "Other model". Null when the row needs no such change. */
export function adoptedModel(catalog, profile) {
  const capability = capabilityOf(catalog, profile.harness);
  const model = profile.model;
  if (!model || model === CUSTOM_MODEL || !capability?.available || !capability.customModelAllowed) return null;
  return (capability.models ?? []).some((m) => m.id === model) ? null : { model: CUSTOM_MODEL, customModel: model };
}

/** Whether a loaded profile still says what it said: it is then written back exactly, whether or not this computer can run it now. */
export function isUnchangedProfile(profile) {
  const o = profile.original;
  if (!o) return false;
  const selection = selectionOf(profile);
  return profile.harness === o.harness && (chosenModel(selection) ?? null) === o.model && (selection.reasoning || null) === o.reasoning;
}

/**
 * Whether a row is the proposal exactly as setup made it, on a harness this computer cannot run, with no role on it. Such a row holds nothing back: what setup needs is
 * that every chosen role runs under a usable profile. It stays in the form, marked unavailable, and is saved only as the person leaves it there.
 */
function isIdleUnusableProposal(form, catalog, p) {
  const proposed = ["key", "name", "harness", "model", "reasoning"].every((part) => String(p[part] ?? "") === STARTER_PROFILE[part]);
  return proposed && catalog?.status === "ready" && capabilityOf(catalog, p.harness)?.available === false && !ROLES.some((role) => form[role] === rowRef(p.key));
}

function profileErrors(inspection, catalog, form) {
  const profiles = form.profiles ?? [];
  const errors = [];
  const seen = new Set();
  for (const p of profiles) {
    const at = (part) => `profile:${p.key}:${part}`;
    const name = String(p.name ?? "").trim();
    const id = idFromName(name);
    if (!name) errors.push(error(at("name"), "Name this profile, for example 'pi local' (or remove it)."));
    else if (!id) errors.push(error(at("name"), `The name needs at least one letter or digit; it is saved as an id of ${ID_RULE}.`));
    else if (seen.has(id)) errors.push(error(at("name"), `Two profiles are saved as '${id}'.`));
    else seen.add(id);

    if (!isUnchangedProfile(p) && !isIdleUnusableProposal(form, catalog, p)) {
      if (catalog) {
        for (const [part, message] of Object.entries(selectionErrors(catalog, selectionOf(p)))) errors.push(error(at(part), message));
      } else if (!p.harness || !(inspection?.harnesses ?? []).includes(p.harness)) {
        errors.push(error(at("harness"), `Choose a supported harness (${(inspection?.harnesses ?? []).join(", ")}).`));
      }
    }

    if (String(descriptionOf(p) ?? "").length > MAX_DESCRIPTION) errors.push(error(at("description"), `A description is limited to ${MAX_DESCRIPTION} characters.`));
  }
  return errors;
}

/** A profile's description: the one typed, else the typed name when the saved id differs from it. */
function descriptionOf(p) {
  const typed = String(p.description ?? "").trim();
  if (typed) return typed;
  const name = String(p.name ?? "").trim();
  return !p.original && name && !isId(name) ? name : undefined;
}

function profileChoice(p) {
  const id = idFromName(String(p.name).trim());
  if (isUnchangedProfile(p)) {
    const { harness, model, reasoning } = p.original;
    return { id, harness, model: model ?? undefined, reasoning: reasoning ?? undefined, description: descriptionOf(p) };
  }
  const selection = selectionOf(p);
  return { id, harness: p.harness, model: chosenModel(selection), reasoning: selection.reasoning || undefined, description: descriptionOf(p) };
}

// ---- validation --------------------------------------------------------------------------------------------------------------------

/** A check the person did not touch. `aw` keeps such a check however it was written. */
const isKeptCheck = (c) => !!c.original && idFromName(c.name) === c.original.id && c.executable === c.original.executable && c.arguments.join("\n") === c.original.arguments.join("\n");

function checkErrors(checks) {
  const errors = [];
  const seen = new Set();
  for (const c of checks) {
    const at = (part) => `check:${c.key}:${part}`;
    const name = String(c.name ?? "").trim();
    const id = idFromName(name);
    if (!name) errors.push(error(at("name"), "Name this check, for example 'unit tests' (or remove it)."));
    else if (!id) errors.push(error(at("name"), `The name needs at least one letter or digit; it is saved as an id of ${ID_RULE}.`));
    else if (RESERVED_CHECK_IDS.includes(id)) errors.push(error(at("name"), `'${id}' is reserved for the controller's own check. Use another name.`));
    else if (seen.has(id)) errors.push(error(at("name"), `Two checks are called '${id}'.`));
    else seen.add(id);

    const executable = String(c.executable ?? "").trim();
    if (!executable) errors.push(error(at("executable"), "Name the program the check runs, for example dotnet."));
    else if (INTERPRETERS.includes(programName(executable)) && !isKeptCheck(c)) errors.push(error(at("executable"), `'${executable}' runs other programs from text, so it cannot be a check. Name the program the check runs.`));

    const timeout = String(c.timeout ?? c.timeoutSeconds ?? "").trim();
    if (timeout && !(/^\d+$/.test(timeout) && Number(timeout) >= 1 && Number(timeout) <= MAX_TIMEOUT_SECONDS))
      errors.push(error(at("timeout"), `A whole number of seconds from 1 to ${MAX_TIMEOUT_SECONDS}, or empty for the default.`));
  }
  return errors;
}

/**
 * Everything wrong with the form. What is neither suggested in it nor decided is reported as missing instead of defaulted: the toolchain, the verification checks (which only a
 * custom project may leave empty, and only when a person accepts every result), the writable scope, the Primary's profile and the acceptance requirement. The other roles'
 * default profiles are optional.
 * @param catalog the harness catalog (lib/harness.js); when omitted, new and changed profiles are checked against the inspection's harness names only
 */
export function validateProject(inspection, form, catalog) {
  const errors = profileErrors(inspection, catalog, form);
  if (form.executionStrategy !== undefined && !isStrategy(form.executionStrategy)) errors.push(error("executionStrategy", "Choose the execution strategy."));

  if (!form.primary) errors.push(error("primary", "Choose the profile the Primary runs under."));
  for (const role of ROLES) {
    if (form[role] && !profileIdOf(form, form[role])) errors.push(error(role, `The ${roleLabel(role)}'s profile was removed or has no name. Choose again.`));
  }

  if (!form.toolchain) errors.push(error("toolchain", "Choose the toolchain."));
  else if (!(inspection?.toolchains ?? []).includes(form.toolchain)) errors.push(error("toolchain", `'${form.toolchain}' is not a supported toolchain.`));

  const checks = form.checks ?? [];
  const noChecks = checks.length === 0;
  if (noChecks && form.toolchain !== CUSTOM_TOOLCHAIN) errors.push(error("checks", "Add at least one verification check: a command that proves the work is right. None is invented for you."));
  errors.push(...checkErrors(checks));

  if (writablePaths(form).length === 0) errors.push(error("writable", "Say which folders the agent may change (writable scope), one per line, for example src/**."));

  if (!form.acceptance) errors.push(error("acceptance", "Choose whether you must ACCEPT the result (human) or the controller completes it once verified (none)."));
  else if (!(inspection?.acceptance ?? []).includes(form.acceptance)) errors.push(error("acceptance", `'${form.acceptance}' is not a valid acceptance choice.`));
  else if (noChecks && form.toolchain === CUSTOM_TOOLCHAIN && form.acceptance !== "human")
    errors.push(error("acceptance", "With no verification check, nothing can judge the work but you: choose 'I decide', or add a check."));

  const turns = String(form.maxTurns ?? "").trim();
  if (turns && !(/^\d+$/.test(turns) && Number(turns) >= 1 && Number(turns) <= MAX_TURNS)) errors.push(error("maxTurns", `A whole number from 1 to ${MAX_TURNS}, or empty for the default.`));

  return errors;
}

/** Turns the confirmed form into the complete typed configuration `aw` takes, or every reason it cannot yet. */
export function projectChoices(inspection, form, catalog) {
  const errors = validateProject(inspection, form, catalog);
  if (errors.length) return { ok: false, errors, problems: errors.map((e) => e.message) };

  const profiles = (form.profiles ?? []).map(profileChoice);
  const turns = Number.parseInt(form.maxTurns, 10);
  return {
    ok: true,
    choices: {
      toolchain: form.toolchain,
      profiles: profiles.length ? profiles : undefined,
      roles: Object.fromEntries(ROLES.map((role) => [role, profileIdOf(form, form[role]) ?? undefined])),
      executionStrategy: form.executionStrategy || undefined,
      verification: (form.checks ?? []).map((c) => {
        const timeout = Number.parseInt(c.timeout ?? c.timeoutSeconds, 10);
        return { id: idFromName(c.name), executable: String(c.executable).trim(), arguments: c.arguments?.length ? c.arguments : undefined, timeoutSeconds: timeout || undefined, description: c.description };
      }),
      writable: writablePaths(form),
      protected: (form.protectedPaths ?? []).length ? form.protectedPaths : undefined,
      acceptance: form.acceptance,
      maxTurns: turns || undefined,
      allowCommands: form.allowCommands?.length ? form.allowCommands : undefined,
      operatingNotes: form.operatingNotes,
    },
  };
}

// ---- what aw refuses ---------------------------------------------------------------------------------------------------------------

const CHECK_PART = { id: "name", executable: "executable", arguments: "executable", timeoutSeconds: "timeout" };
const PROFILE_PART = { harness: "harness", model: "model", reasoning: "reasoning", description: "description" };

/** The field one of `aw`'s problems is about, or null when it is about the request as a whole. */
function fieldOfProblem(form, problem) {
  const check = (find, part) => {
    const row = find(form.checks ?? []);
    return row ? `check:${row.key}:${part}` : "checks";
  };
  const checkById = (id) => (rows) => rows.find((c) => idFromName(c.name) === id);
  const profile = (id, part) => {
    const row = (form.profiles ?? []).find((p) => idFromName(p.name) === id);
    return row ? `profile:${row.key}:${part}` : null;
  };
  let m;
  if ((m = /^'verification\[(\d+)\]\.(\w+)/.exec(problem))) return check((rows) => rows[Number(m[1])], CHECK_PART[m[2]] ?? "name");
  if ((m = /^Verification check '([^']*)': '/.exec(problem))) return check(checkById(m[1]), "executable");
  if ((m = /^Verification check id '([^']*)'/.exec(problem))) return check(checkById(m[1]), "name");
  if ((m = /^'profiles\.([a-z0-9_.:-]+?)(?:\.(harness|model|reasoning|description))?'/.exec(problem))) return profile(m[1], PROFILE_PART[m[2]] ?? "name");
  if ((m = /^Profile id '([^']*)'/.exec(problem))) return profile(m[1], "name");
  if (/^'verification' is empty/.test(problem) || /^'acceptance'/.test(problem)) return "acceptance";
  if (/^'verification'/.test(problem)) return "checks";
  if (/^'scope\.writable/.test(problem)) return "writable";
  if (/^'scope\.protected/.test(problem)) return "protected";
  if (/^'maxTurns'/.test(problem)) return "maxTurns";
  if (/^'executionStrategy'/.test(problem)) return "executionStrategy";
  if ((m = /^(?:(Primary|Worker|Reviewer|Prover) profile |'roles\.(primary|worker|reviewer|prover)')/.exec(problem))) return (m[1] ?? m[2]).toLowerCase();
  if (/the Primary runs under/.test(problem)) return "primary";
  if (/toolchain/i.test(problem)) return "toolchain";
  return null;
}

/** What `aw` refused, split into messages that belong beside a field and the rest. */
export function placeProblems(form, problems) {
  const errors = [];
  const general = [];
  for (const problem of problems) {
    const field = fieldOfProblem(form, problem);
    if (field) errors.push(error(field, problem));
    else general.push(problem);
  }
  return { errors, general };
}

// ---- what a save means -------------------------------------------------------------------------------------------------------------

export const EDIT_SCOPE = "These are the defaults for new tasks. Tasks already created keep their own settings, roles and execution strategy.";

/** What to say after a save. */
export function savedText({ changed }) {
  if (!changed) return "Nothing changed, so nothing was written.";
  return "The project configuration was saved. It applies to new tasks; tasks already created keep their own settings, roles and execution strategy.";
}
