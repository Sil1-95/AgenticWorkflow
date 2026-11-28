// The project configuration screen, to set a project up and to edit it. Presentation and form state only; the rules are in lib/project-form.js and lib/harness.js, Herdr and
// `aw` are the view's. Nothing here touches the configuration file: the view hands the confirmed choices to `aw`.

import { div } from "gpui-kit";
import { v_flex, h_flex } from "gpui-base";
import { CUSTOM_TOOLCHAIN, EDIT_SCOPE, MAX_TURNS, NO_CHECKS_TITLE, adoptedModel, argumentsOf, editDraft, initDraft, isUnchangedProfile, rowRef, selectionOf, splitLines, validateProject } from "../lib/project-form.js";
import { CUSTOM_MODEL, capabilityOf, harnessOptions, modelOptions, reasoningOptions } from "../lib/harness.js";
import { ID_RULE, idFromName, isId } from "../lib/ids.js";
import { displayPath, harnessLabel, roleLabel, ROLE_HELP, ROLES, STRATEGIES, strategyHelp } from "../lib/text.js";
import { failureSummary, FormState } from "../lib/validation.js";
import { button, card, choices, group, heading, notice, para, row, selector } from "../ui.js";
import { trustCard } from "./trust.js";

export const INIT = "init";
export const EDIT = "edit";

let nextKey = 1;

function checkRow(view, state, check = {}) {
  const key = `c${nextKey++}`;
  const at = (part) => `check:${key}:${part}`;
  return {
    key,
    original: check.original ?? null,
    description: check.description,
    name: view.input(state, at("name"), { placeholder: "e.g. unit tests", value: check.name ?? "" }),
    executable: view.input(state, at("executable"), { placeholder: "e.g. dotnet", value: check.executable ?? "" }),
    args: view.input(state, at("arguments"), { placeholder: "e.g. test App.sln", value: (check.arguments ?? []).join(" ") }),
    timeout: view.input(state, at("timeout"), { placeholder: "default 600", value: check.timeoutSeconds ? String(check.timeoutSeconds) : "" }),
  };
}

function profileRow(view, state, profile = {}) {
  const key = profile.key ?? `p${nextKey++}`;
  const at = (part) => `profile:${key}:${part}`;
  return {
    key,
    original: profile.original ?? null,
    name: view.input(state, at("name"), { placeholder: "e.g. pi local", value: profile.name ?? "" }),
    harness: profile.harness ?? null,
    model: profile.model ?? "",
    customModel: view.input(state, at("customModel"), { placeholder: "exact model name or alias", value: profile.model ?? "" }),
    reasoning: profile.reasoning ?? "",
    description: view.input(state, at("description"), { placeholder: "optional", value: profile.description ?? "" }),
  };
}

/**
 * @param target {mode, workspace, spaceId, inspection, document?, from}  the space-bound project being set up or edited; `document` is what `aw project config` loaded
 */
export function createProjectForm(view, target) {
  const { mode, inspection, document } = target;
  const draft = mode === EDIT ? editDraft(document.config) : initDraft(inspection);
  const state = new FormState();
  const form = {
    ...target,
    state,
    toolchain: draft.toolchain || null,
    evidence: draft.toolchainEvidence,
    checks: draft.checks.map((c) => checkRow(view, state, c)),
    acceptance: draft.acceptance || null,
    executionStrategy: draft.executionStrategy,
    profiles: draft.profiles.map((p) => profileRow(view, state, p)),
    ...Object.fromEntries(ROLES.map((role) => [role, draft[role] || null])),
    allowCommands: draft.allowCommands,
    operatingNotes: draft.operatingNotes,
    removed: new Map(),
    conflict: null,
    open: null,
  };
  form.writable = view.textarea(state, "writable", { placeholder: "one per line: src/**, a file, or ** for anywhere not protected", rows: 3, value: draft.writable.join("\n") });
  form.protectedPaths = view.textarea(state, "protected", { placeholder: "one path per line", rows: 2, value: draft.protectedPaths.join("\n") });
  form.maxTurns = view.input(state, "maxTurns", { placeholder: "default 3", value: draft.maxTurns });
  form.filter = view.input(state, "filter", { placeholder: "type to filter" });
  return form;
}

/** Shows the loaded models the harness list does not name as exact names, once that list is there. */
export function adoptModels(form, catalog) {
  for (const p of form.profiles) {
    const adopted = adoptedModel(catalog, p);
    if (adopted) p.model = adopted.model;
  }
}

/** The form's values as the rules read them. */
export function projectValues(f) {
  return {
    toolchain: f.toolchain ?? "",
    checks: f.checks.map((c) => ({ key: c.key, original: c.original, description: c.description, name: c.name.value().trim(), executable: c.executable.value().trim(), arguments: argumentsOf(c.args.value(), c.original?.arguments), timeout: c.timeout.value().trim() })),
    writable: splitLines(f.writable.value()),
    protectedPaths: splitLines(f.protectedPaths.value()),
    acceptance: f.acceptance ?? "",
    executionStrategy: f.executionStrategy,
    maxTurns: f.maxTurns.value().trim(),
    profiles: f.profiles.map((p) => ({ key: p.key, original: p.original, name: p.name.value().trim(), harness: p.harness, model: p.model, customModel: p.customModel.value().trim(), reasoning: p.reasoning, description: p.description.value().trim() })),
    ...Object.fromEntries(ROLES.map((role) => [role, f[role] ?? ""])),
    allowCommands: f.allowCommands,
    operatingNotes: f.operatingNotes,
  };
}

/** Where a name is saved under, said before anything is written. */
function savedAs(name) {
  const text = String(name ?? "").trim();
  if (!text) return `Any name. It is saved as an id of ${ID_RULE}.`;
  const id = idFromName(text);
  if (!id) return `Saved as an id of ${ID_RULE}.`;
  return isId(text) ? `Saved as the id '${id}'.` : `Saved as the id '${id}' (ids use ${ID_RULE}).`;
}

export function projectRows(view) {
  const f = view.projectForm;
  const insp = f.inspection;
  const values = projectValues(f);
  const errors = validateProject(insp, values, view.catalog);
  const errorOf = (key) => f.state.errorFor(key, errors);
  const change = (key, apply) => {
    apply();
    f.state.touch(key);
    f.state.edited(key);
    view.cx.notify();
  };
  const dropDown = (id, key, label, options, selected, help, onPick) =>
    selector(id, { label, options, selected, open: f.open === id, filter: f.filter, error: errorOf(key), help, onToggle: () => view.toggleSelector(f, id), onPick: (choice) => change(key, () => { onPick(choice); f.open = null; }) });

  const rows = [row(header(f))];
  // The saved configuration's commands, not what is being typed below.
  const commands = trustCard(view, insp.commands, f.workspace, "project");
  if (commands) rows.push(row(commands));
  profileRows(view, f, values, errorOf, change, dropDown, rows);
  defaultRows(f, values, dropDown, rows);

  rows.push(row(heading("Project")));
  rows.push(row(dropDown("cfg-toolchain", "toolchain", "Toolchain", insp.toolchains.map((id) => ({ id, label: id, note: id === CUSTOM_TOOLCHAIN ? "anything else; nothing is assumed" : null })), f.toolchain ?? "", f.evidence.length ? `Detected from: ${f.evidence.join(", ")}` : null, (id) => { f.toolchain = id; }), "toolchain"));
  checkRows(view, f, values, errorOf, rows);
  rows.push(row(view.field(f.writable, "writable", "Folders the agent may change (writable paths)", { multiline: true, error: errorOf("writable"), help: "One per line, relative to the project, for example src/** or Assets/**." }), "writable"));
  rows.push(row(view.field(f.protectedPaths, "protected", "Protected paths (never changed by a task; the project configuration always is protected)", { multiline: true, error: errorOf("protected") }), "protected"));
  const acceptance = [{ id: "human", label: "I decide: work waits for my ACCEPT" }, { id: "none", label: "No ACCEPT: it completes once verified" }];
  rows.push(row(group("ACCEPT", choices("cfg-accept", acceptance, f.acceptance, (id) => change("acceptance", () => { f.acceptance = id; })), { error: errorOf("acceptance") }), "acceptance"));
  rows.push(row(view.field(f.maxTurns, "maxTurns", "Agent turn limit", { error: errorOf("maxTurns"), help: `From 1 to ${MAX_TURNS}.` }), "maxTurns"));

  rows.push(row(footer(view, f, errors)));
  return rows;
}

function header(f) {
  const editing = f.mode === EDIT;
  const el = v_flex().gap(4)
    .child(div().text_size(16).font_semibold().child(editing ? "Edit project configuration" : "Set up AgenticWorkflow"))
    .child(para(displayPath(f.workspace), { dim: true }))
    .child(para(editing ? EDIT_SCOPE : "Nothing below is applied until you press Create. Detected values and the starter profile are suggestions you confirm or change; no command, model or approval requirement is invented for you.", { dim: true }));
  return el;
}

function profileRows(view, f, values, errorOf, change, dropDown, rows) {
  rows.push(row(v_flex().gap(4).child(heading("Profiles")).child(para("Each role runs under one of these profiles. A model or reasoning left on the harness default is the harness's own setting.", { dim: true, size: 11.5 }))));
  const status = harnessStatus(view);
  if (status) rows.push(row(status, ...f.profiles.map((p) => `profile:${p.key}:harness`)));
  f.profiles.forEach((p, i) => rows.push(profileBox(view, f, p, i, values.profiles[i], errorOf, dropDown)));
  rows.push(row(h_flex().child(button("add-profile", "Add a profile", { onClick: () => { f.profiles.push(profileRow(view, f.state)); view.cx.notify(); } }))));
}

function defaultRows(f, values, dropDown, rows) {
  rows.push(row(heading("Defaults for new tasks")));
  rows.push(row(dropDown("cfg-strategy", "executionStrategy", "Execution strategy", STRATEGIES, f.executionStrategy, strategyHelp(f.executionStrategy), (id) => { f.executionStrategy = id; }), "executionStrategy"));
  const options = [
    ...values.profiles.map((p) => ({ id: rowRef(p.key), label: idFromName(p.name) ?? "(unnamed profile)" })),
    // A removed profile stays shown where it was chosen, so no default changes unseen.
    ...[...f.removed].map(([id, name]) => ({ id, label: `${name} (removed)`, disabled: true })),
  ];
  for (const role of ROLES) {
    const required = role === "primary";
    const needed = role === "worker" && f.executionStrategy === "delegate_execution" && !f.worker ? " Without a default, each delegating task has to choose one." : "";
    rows.push(row(dropDown(`cfg-${role}`, role, required ? `${roleLabel(role)} (required)` : roleLabel(role), required ? options : [{ id: "", label: "None" }, ...options], f[role] ?? "", `${ROLE_HELP[role]}${needed}`, (id) => { f[role] = id || null; }), role));
  }
}

function checkRows(view, f, values, errorOf, rows) {
  rows.push(row(para("Verification checks (commands that prove the work is right)", { dim: true, size: 11.5 })));
  f.checks.forEach((c, i) => {
    const at = (part) => `check:${c.key}:${part}`;
    const value = values.checks[i];
    const box = v_flex().w_full().gap(6).p(10).rounded(8).border_1().border_color(view.theme.border)
      .child(h_flex().gap(8).items_start()
        .child(div().flex_1().child(view.field(c.name, at("name"), "Name", { error: errorOf(at("name")), help: savedAs(value.name) })))
        .child(div().flex_1().child(view.field(c.executable, at("executable"), "Program", { error: errorOf(at("executable")), help: "A program name or path, not a shell command." }))))
      .child(h_flex().gap(8).items_start()
        .child(div().flex_1().child(view.field(c.args, at("arguments"), "Arguments", { error: errorOf(at("arguments")), help: "Split on spaces; no quoting or shell expansion." })))
        .child(div().w(160).child(view.field(c.timeout, at("timeout"), "Timeout (seconds)", { error: errorOf(at("timeout")) }))))
      .child(h_flex().child(button(`rm-check-${i}`, "Remove check", { onClick: () => { f.checks.splice(i, 1); view.cx.notify(); } })));
    rows.push(row(box, at("name"), at("executable"), at("arguments"), at("timeout")));
  });
  const more = v_flex().w_full().gap(6);
  if (f.checks.length === 0 && f.toolchain === CUSTOM_TOOLCHAIN) {
    more.child(card("no-checks", { title: NO_CHECKS_TITLE, children: [para("This is allowed for a custom project. Nothing is run automatically and no work is ever reported as verified: you judge each result at ACCEPT.", { dim: true })] }));
  }
  more.child(group(null, h_flex().child(button("add-check", "Add a check", { onClick: () => { f.checks.push(checkRow(view, f.state)); view.cx.notify(); } })), { error: errorOf("checks") }));
  rows.push(row(more, "checks"));
}

function footer(view, f, errors) {
  const editing = f.mode === EDIT;
  const el = v_flex().w_full().gap(8);
  el.child(para("Saving trusts nothing: new or changed commands run only after you have reviewed and trusted them.", { dim: true, size: 11.5 }));
  if (f.state.submitted && errors.length) el.child(notice(failureSummary(editing ? "Nothing was saved" : "Nothing was created", errors), "blocked"));
  if (f.conflict) {
    el.child(card("config-conflict", {
      tone: "attention",
      title: "The configuration changed since you opened it",
      children: [para(f.conflict), para("Your entries stay here until you reload. Reloading replaces them with the file as it is now.", { dim: true, size: 11.5 }), h_flex().child(button("config-reload", "Reload", { style: "primary", onClick: () => view.openConfig(view.cx, f.workspace, f.from) }))],
    }));
  }
  const submit = editing
    ? button("config-save", view.pending.active ? "Saving…" : "Save configuration", { style: "primary", disabled: view.pending.active || !!f.conflict, onClick: () => view.submitProject(view.cx) })
    : button("init-create", view.pending.active ? "Creating…" : "Create project configuration", { style: "primary", disabled: view.pending.active, onClick: () => view.submitProject(view.cx) });
  return el.child(h_flex().gap(8).child(submit).child(button("config-cancel", "Cancel", { onClick: () => view.leaveProjectForm(view.cx) })));
}

/** Loading, failure and retry for the harness list; null once it is there. */
function harnessStatus(view) {
  const catalog = view.catalog;
  if (catalog.status === "ready") return null;
  if (catalog.status === "loading") return para("Reading the installed harnesses and their models…", { dim: true });
  return v_flex().w_full().gap(6).child(notice(catalog.message, "blocked")).child(h_flex().child(button("harness-retry", "Try again", { onClick: () => view.loadCatalog(view.cx) })));
}

/** A loaded profile in words, shown while its selectors cannot be: it is saved as written unless changed. */
const asWritten = (p) => `${harnessLabel(p.harness)} · ${p.original.model ?? "native default"} · ${p.original.reasoning ?? "native default"} (kept as written)`;

function profileBox(view, f, p, i, value, errorOf, dropDown) {
  const at = (part) => `profile:${p.key}:${part}`;
  const capability = capabilityOf(view.catalog, p.harness);
  const box = v_flex().w_full().gap(8).p(10).rounded(8).border_1().border_color(view.theme.border)
    .child(view.field(p.name, at("name"), "Profile name", { error: errorOf(at("name")), help: savedAs(value.name) }));

  const pick = (part, label, options, help) => dropDown(`${part}-${p.key}`, at(part), label, options, p[part] ?? "", help, (choice) => { p[part] = choice; });

  if (view.catalog.status === "ready") {
    // A harness has no default of its own, so nothing is selected until the person picks one.
    box.child(pick("harness", "Harness", harnessOptions(view.catalog)));
    if (capability?.available) {
      box.child(pick("model", "Model", modelOptions(capability), capability.modelNote || capability.problems?.[0]));
      if (selectionOf(value).model === CUSTOM_MODEL) box.child(view.field(p.customModel, at("customModel"), "Model name (typed by you, not verified)", { error: errorOf(at("customModel")) }));
      box.child(pick("reasoning", "Reasoning", reasoningOptions(capability, p.model), null));
    } else if (capability) {
      box.child(notice(`${capability.name} cannot be used here: ${capability.problems?.[0] ?? "not available"}`, "blocked"));
      if (isUnchangedProfile(value)) box.child(para(asWritten(value), { dim: true, size: 11.5 }));
    }
  } else if (value.original) {
    box.child(para(asWritten(value), { dim: true, size: 11.5 }));
  }
  box.child(view.field(p.description, at("description"), "Description", { error: errorOf(at("description")) }));
  box.child(h_flex().child(button(`rm-prof-${i}`, "Remove profile", { onClick: () => {
    f.profiles.splice(f.profiles.indexOf(p), 1);
    f.removed.set(rowRef(p.key), idFromName(p.name.value().trim()) ?? "unnamed profile");
    view.cx.notify();
  } })));
  return row(box, at("name"), at("harness"), at("model"), at("customModel"), at("reasoning"), at("description"));
}
