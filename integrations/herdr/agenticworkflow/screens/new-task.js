// The New Task screen: which project (the current space's), what to do, how it is executed and under which profiles. Presentation and form state only; the rules are in
// lib/forms.js, Herdr and `aw` are the view's.

import { div } from "gpui-kit";
import { v_flex, h_flex } from "gpui-base";
import { newTaskDefaults, roleNote, roleOptions, strategyOf, validateNewTask, workerRequired } from "../lib/forms.js";
import { NO_CHECKS_TITLE } from "../lib/project-form.js";
import { samePath } from "../lib/project.js";
import { displayPath, folderName, roleLabel, ROLE_HELP, ROLES, STRATEGIES, strategyHelp } from "../lib/text.js";
import { failureSummary, FormState } from "../lib/validation.js";
import { button, card, choices, group, heading, notice, para, row, selector, toggle } from "../ui.js";
import { trustCard } from "./trust.js";

const RECENT_PROJECTS = 6;
const REQUIREMENTS = [["what", "WHAT (approve what will be built first)"], ["how", "HOW (approve the approach first)"], ["review", "REVIEW (an independent reviewer)"], ["prove", "PROVE (an independent prover)"]];

/**
 * The state of one New Task form.
 * `project` is the current space's project (lib/project.js), `workspace` the folder the task is for, `away` a chosen folder that belongs to another space.
 */
export function createNewTaskForm(view) {
  const form = { state: new FormState(), resolving: true, project: null, workspace: null, away: null, ctx: null, checking: false, objective: null, executionStrategy: null, primary: null, worker: null, reviewer: null, prover: null, acceptance: null, require: { what: false, how: false, review: false, prove: false }, open: null, filter: null };
  form.objective = view.textarea(form.state, "objective", { placeholder: "What should be done?", rows: 5 });
  form.filter = view.input(form.state, "filter", { placeholder: "type to filter" });
  return form;
}

/** Takes a fresh inspection's context into the form: the project's defaults are selected, for the person to change. */
export function applyContext(form, ctx) {
  Object.assign(form, { ctx, open: null, ...newTaskDefaults(ctx) });
}

export const newTaskValues = (form) => ({ objective: form.objective.value(), executionStrategy: form.executionStrategy, primary: form.primary, worker: form.worker, reviewer: form.reviewer, prover: form.prover, acceptance: form.acceptance, requireWhat: form.require.what, requireHow: form.require.how, requireReview: form.require.review, requireProve: form.require.prove });

export function newTaskRows(view) {
  const f = view.newForm;
  const rows = [row(div().text_size(16).font_semibold().child("New task")), row(projectCard(view, f), "project")];
  if (f.away || !f.workspace) return rows;
  if (f.checking) return [...rows, row(para("Reading the project's configuration…", { dim: true }))];
  const ctx = f.ctx;
  if (!ctx) return rows;
  if (!ctx.ready) return [...rows, row(notReady(view, ctx))];

  const values = newTaskValues(f);
  const errors = validateNewTask(ctx, values);
  const errorOf = (key) => f.state.errorFor(key, errors);
  const pick = (key, value) => {
    f[key] = value;
    f.state.touch(key);
    f.open = null;
    // What a choice makes necessary is said at once, beside the field it is about.
    if (key === "executionStrategy" && value === "delegate_execution") f.state.touch("worker");
    view.cx.notify();
  };
  const dropDown = (key, label, options, selected, help) =>
    row(selector(`task-${key}`, { label, options, selected, open: f.open === `task-${key}`, filter: f.filter, error: errorOf(key), help, onToggle: () => view.toggleSelector(f, `task-${key}`), onPick: (id) => pick(key, id || null) }), key);

  const commands = trustCard(view, ctx.commands, f.workspace, "new");
  if (commands) rows.push(row(group(null, commands, { error: errorOf("commands") }), "commands"));

  rows.push(row(view.field(f.objective, "objective", "What should be done?", { multiline: true, error: errorOf("objective") }), "objective"));
  const strategy = strategyOf(ctx, values);
  rows.push(dropDown("executionStrategy", "Execution strategy", STRATEGIES, strategy, strategyHelp(strategy)));

  rows.push(row(v_flex().gap(2).child(heading("Roles")).child(para("A selected profile starts nothing by itself; only the Primary is sure to run.", { dim: true, size: 11.5 }))));
  for (const role of ROLES) rows.push(dropDown(role, roleTitle(ctx, values, role), roleOptions(ctx, values, role), f[role] ?? "", roleHelp(ctx, values, role)));

  const acceptance = [{ id: "human", label: "I decide: the work waits for my ACCEPT" }, { id: "none", label: "No ACCEPT: it completes once the controller has verified it", disabled: ctx.checkCount === 0, note: ctx.checkCount === 0 ? "needs a verification check" : null }];
  const noChecks = ctx.checkCount === 0 ? `${NO_CHECKS_TITLE}: nothing is run automatically, so the work is never reported as verified. You judge it at ACCEPT.` : null;
  rows.push(row(group("ACCEPT", choices("acceptance", acceptance, f.acceptance, (id) => pick("acceptance", id)), { error: errorOf("acceptance"), help: noChecks }), "acceptance"));

  const require = v_flex().w_full().gap(4).child(heading("Require"));
  for (const [key, label] of REQUIREMENTS) {
    require.child(toggle(`req-${key}`, label, f.require[key], (on) => {
      f.require[key] = on;
      if (on && key === "review") f.state.touch("reviewer");
      if (on && key === "prove") f.state.touch("prover");
      view.cx.notify();
    }));
  }
  rows.push(row(require));

  const footer = v_flex().w_full().gap(8);
  for (const m of ctx.prerequisitesMissing) footer.child(notice(m, "attention"));
  if (f.state.submitted && errors.length) footer.child(notice(failureSummary("The task was not started", errors), "blocked"));
  footer.child(h_flex().child(button("start-task", view.pending.active ? "Starting…" : "Start task", { style: "primary", disabled: view.pending.active, onClick: () => view.startTask(view.cx) })));
  rows.push(row(footer));
  return rows;
}

const roleTitle = (ctx, values, role) => (role === "primary" || (role === "worker" && workerRequired(ctx, values)) ? `${roleLabel(role)} (required)` : roleLabel(role));

function roleHelp(ctx, values, role) {
  if (role === "worker" && strategyOf(ctx, values) === "primary_only") return "Not used with Primary only.";
  return [ROLE_HELP[role], roleNote(ctx, values, role)].filter(Boolean).join(" ");
}

/** The project the task is for, where that came from, and the explicit ways to another one. */
function projectCard(view, f) {
  if (f.resolving) return card("project", { title: "Project", children: [para("Looking at this space…", { dim: true })] });
  if (f.away) return awayCard(view, f);

  const project = f.project;
  const chooser = h_flex().gap(6).flex_wrap().child(button("choose-folder", "Choose another folder…", { onClick: () => view.chooseFolder(view.cx) }));
  view.recentProjects()
    .filter((p) => !samePath(p, f.workspace))
    .slice(0, RECENT_PROJECTS)
    .forEach((p, i) => chooser.child(button(`recent-${i}`, folderName(p), { onClick: () => view.useFolder(view.cx, p) })));

  if (!f.workspace) return card("project", { tone: "attention", title: "No project here", children: [para(project?.reason ?? "This space has no project."), chooser] });

  const spaceMoved = view.currentSpace()?.id !== project.space.id;
  const children = [
    para(displayPath(f.workspace), { dim: true, size: 11.5 }),
    para(samePath(f.workspace, project.root) ? `From the space '${project.space.name}': ${project.sourceText}.` : `The other folder of the space '${project.space.name}'.`, { dim: true, size: 11.5 }),
  ];
  const other = [project.root, project.alternative].find((p) => p && !samePath(p, f.workspace));
  if (other) children.push(h_flex().child(button("other-folder", `Use ${folderName(other)} instead (${displayPath(other)})`, { onClick: () => view.useProject(view.cx, other) })));
  if (spaceMoved) children.push(notice("You are in another space than the one this task was being set up for.", "attention"), h_flex().child(button("this-space", "Use this space's project", { onClick: () => view.resolveSpaceProject(view.cx) })));
  if (f.ctx?.ready) chooser.child(button("edit-config", "Edit project configuration", { onClick: () => view.openConfig(view.cx, f.workspace) }));
  children.push(chooser);
  return card("project", { title: `Project: ${folderName(f.workspace)}`, children });
}

/** A chosen folder that is not this space's project: it is worked on in its own space, never from this one. */
function awayCard(view, f) {
  const away = f.away;
  const buttons = h_flex().gap(6).flex_wrap();
  if (away.kind === "switch") away.spaces.forEach((s, i) => buttons.child(button(`switch-space-${i}`, `Go to space '${s.name}'`, { style: i === 0 ? "primary" : "secondary", onClick: () => view.switchToSpace(view.cx, s) })));
  else buttons.child(button("new-space", `Open a new Herdr space for ${folderName(away.root)}`, { style: "primary", disabled: f.creatingSpace, onClick: () => view.openSpaceFor(view.cx, away.root) }));
  buttons.child(button("away-back", "Back", { onClick: () => view.resolveSpaceProject(view.cx) }));
  const why = away.kind === "switch" ? "That folder is the project of another space." : "No space is about that folder yet. Opening one creates a space with a shell in it.";
  return card("project", { tone: "attention", title: `${folderName(away.root)} is not this space's project`, children: [para(displayPath(away.root), { dim: true, size: 11.5 }), para(`${why} A task runs in its project's space, so it is not started from here.`), buttons] });
}

function notReady(view, ctx) {
  const children = [para(ctx.message)];
  for (const p of ctx.problems ?? []) children.push(para(p, { dim: true, size: 11.5 }));
  if (ctx.state === "needs_init") children.push(h_flex().child(button("init-start", "Set up AgenticWorkflow", { style: "primary", onClick: () => view.openInit(view.cx) })));
  else children.push(h_flex().child(button("recheck-project", "Check again", { onClick: () => view.useProject(view.cx, view.newForm.workspace) })));
  return card("not-ready", { tone: ctx.state === "needs_init" ? "attention" : "blocked", title: ctx.state === "needs_init" ? "Set up this project" : "This project cannot be used yet", children });
}
