// First-use behaviour of the cockpit: field-level validation, harness selectors, the space's project, task agents, configured defaults and projects without checks.

import test from "node:test";
import assert from "node:assert/strict";
import { agentsOfTask, jumpCommand, renamePlan } from "../lib/agents.js";
import { withDisplay } from "../lib/commands.js";
import { decisionPanel } from "../lib/controls.js";
import { newTaskContext, newTaskDefaults, newTaskRequest, roleNote, roleOptions, validateNewTask, workerRequired } from "../lib/forms.js";
import { editDraft, initDraft, placeProblems, projectChoices, rowRef, validateProject } from "../lib/project-form.js";
import { CUSTOM_MODEL, capabilityOf, catalogFrom, harnessOptions, loadingCatalog, modelOptions, reasoningOptions, selectionErrors } from "../lib/harness.js";
import { idFromName, isId } from "../lib/ids.js";
import { detailOf } from "../lib/model.js";
import { displayFor, placeFolder, projectOfSpace, projectRootOf, samePath } from "../lib/project.js";
import { failureSummary, FormState } from "../lib/validation.js";
import { TASK_ID, task } from "./fixtures.js";

const inspection = (o = {}) => ({
  workspace: "C:/proj",
  workspaceExists: true,
  configState: "ready",
  problems: [],
  project: { toolchain: "custom", acceptance: "human", maxTurns: 3, configVersion: 2, roles: { primary: "pi-local", reviewer: "claude-default" }, executionStrategy: "adaptive", checks: [], writable: ["src"], protected: [] },
  profiles: [
    { id: "claude-default", harness: "claude-code", model: null, reasoning: null, usable: true, problems: [] },
    { id: "pi-local", harness: "pi", model: "local/qwen", reasoning: "low", usable: true, problems: [] },
  ],
  suggestions: { toolchain: "custom", evidence: [], checks: [] },
  prerequisites: [],
  harnesses: ["claude-code", "pi"],
  toolchains: ["dotnet", "custom"],
  acceptance: ["none", "human"],
  ...o,
});

const harnesses = [
  { harness: "claude-code", name: "Claude Code", available: true, problems: [], modelDiscovery: "named", modelNote: "", models: [{ id: "opus", reasoning: ["low", "high"] }], customModelAllowed: true, reasoning: ["low", "high"] },
  { harness: "pi", name: "Pi", available: true, problems: [], modelDiscovery: "listed", modelNote: "", models: [{ id: "local/qwen", reasoning: ["off", "low"] }, { id: "local/tiny", reasoning: ["off"] }], customModelAllowed: false, reasoning: ["off", "low"] },
  { harness: "gone", name: "Gone", available: false, problems: ["not installed"], modelDiscovery: "none", modelNote: "", models: [], customModelAllowed: false, reasoning: [] },
];
const catalog = catalogFrom({ ok: true, value: { harnesses } });

const check = (o = {}) => ({ key: "c1", name: "tests", executable: "dotnet", arguments: ["test"], timeout: "", ...o });
const profile = (o = {}) => ({ key: "p1", name: "pi local", harness: "pi", model: "local/qwen", customModel: "", reasoning: "low", ...o });
const initForm = (o = {}) => ({ toolchain: "dotnet", checks: [check()], writable: ["src/**"], protectedPaths: [], acceptance: "human", profiles: [profile()], primary: rowRef("p1"), worker: "", reviewer: "", prover: "", ...o });

// ---- field validation ---------------------------------------------------------------------------------------------------------------

test("an invalid field gets its own error once the person leaves it, and correcting it clears the error", () => {
  const state = new FormState();
  const bad = validateProject(inspection(), initForm({ checks: [check({ timeout: "soon" })] }), catalog);
  assert.equal(state.errorFor("check:c1:timeout", bad), null, "nothing is said while the person has not left the field");
  state.touch("check:c1:timeout");
  assert.match(state.errorFor("check:c1:timeout", bad), /whole number of seconds/);
  const good = validateProject(inspection(), initForm({ checks: [check({ timeout: "600" })] }), catalog);
  assert.equal(state.errorFor("check:c1:timeout", good), null);
});

test("an error is replaced by the one that now applies", () => {
  const state = new FormState();
  state.touch("check:c1:executable");
  const empty = validateProject(inspection(), initForm({ checks: [check({ executable: "" })] }), catalog);
  const shell = validateProject(inspection(), initForm({ checks: [check({ executable: "pwsh" })] }), catalog);
  assert.match(state.errorFor("check:c1:executable", empty), /Name the program/);
  assert.match(state.errorFor("check:c1:executable", shell), /runs other programs/);
});

test("a failed submit shows every message and names the first field on screen to go to", () => {
  const state = new FormState();
  const errors = validateProject(inspection(), initForm({ writable: [], acceptance: "", primary: null }), catalog);
  const result = state.submit(errors);
  assert.deepEqual(result, { ok: false, first: "primary", count: 3 });
  for (const e of errors) assert.ok(state.errorFor(e.field, errors), `${e.field} shows its message`);
  assert.match(failureSummary("Nothing was created", errors), /^Nothing was created: 3 fields need attention\./);
});

test("a valid form submits", () => {
  const errors = validateProject(inspection(), initForm(), catalog);
  assert.deepEqual(errors, []);
  assert.deepEqual(new FormState().submit(errors), { ok: true });
});

test("what aw refuses is shown beside its field until that field is edited", () => {
  const form = initForm({ profiles: [profile()] });
  const placed = placeProblems(form, [
    "'verification[0].executable' is required.",
    "'profiles.pi-local.model' must be one of the listed models.",
    "'scope.writable[0]' leaves the project.",
    "The project folder is read-only.",
  ]);
  assert.deepEqual(placed.errors.map((e) => e.field), ["check:c1:executable", "profile:p1:model", "writable"]);
  assert.deepEqual(placed.general, ["The project folder is read-only."]);

  const state = new FormState();
  state.refuse(placed.errors);
  assert.match(state.errorFor("writable", []), /leaves the project/);
  state.edited("writable");
  assert.equal(state.errorFor("writable", []), null);
});

// ---- names and identifiers ----------------------------------------------------------------------------------------------------------

test("a typed name is saved as a restricted id, and an id is kept exactly", () => {
  assert.equal(idFromName("Unit Tests"), "unit-tests");
  assert.equal(idFromName("  Revue très Précise! "), "revue-tres-precise");
  assert.equal(idFromName("pi-local.v2"), "pi-local.v2");
  assert.equal(idFromName("***"), null);
  assert.ok(isId(idFromName("x".repeat(200))));
});

test("the choices written carry the saved id and keep the typed name as the description", () => {
  const form = initForm({ checks: [check({ name: "Unit tests" })], profiles: [profile({ name: "Pi Local" })], primary: rowRef("p1") });
  const built = projectChoices(inspection(), form, catalog);
  assert.equal(built.ok, true, built.problems?.join());
  assert.equal(built.choices.verification[0].id, "unit-tests");
  assert.deepEqual(built.choices.profiles[0], { id: "pi-local", harness: "pi", model: "local/qwen", reasoning: "low", description: "Pi Local" });
  assert.equal(built.choices.roles.primary, "pi-local");
});

test("two names that would be saved as one id are refused rather than merged", () => {
  const errors = validateProject(inspection(), initForm({ profiles: [profile({ name: "Pi local" }), profile({ key: "p2", name: "pi-local" })] }), catalog);
  assert.deepEqual(errors.map((e) => e.field), ["profile:p2:name"]);
});

// ---- harness, model and reasoning selectors -----------------------------------------------------------------------------------------

test("the models a harness lists populate its selector, and the levels follow the chosen model", () => {
  const pi = capabilityOf(catalog, "pi");
  assert.deepEqual(modelOptions(pi).map((o) => o.id), ["", "local/qwen", "local/tiny"]);
  assert.deepEqual(reasoningOptions(pi, "local/qwen").map((o) => o.id), ["", "off", "low"]);
  assert.deepEqual(reasoningOptions(pi, "local/tiny").map((o) => o.id), ["", "off"]);
});

test("a model is shown with where its name came from, and with the harness's own name for it when it gives one", () => {
  const capability = { available: true, modelDiscovery: "offered", customModelAllowed: true, models: [{ id: "haiku", name: "Haiku", reasoning: ["low"] }, { id: "older", reasoning: [] }] };
  const options = modelOptions(capability);
  assert.deepEqual(options.slice(1).map((o) => [o.label, o.note]), [["haiku", "Haiku"], ["older", "offered by the harness"], ["Other model…", "type an exact name or alias · not verified"]]);
  assert.deepEqual(reasoningOptions(capability, "older").map((o) => o.id), [""], "a model without reasoning levels offers none");
  assert.equal(modelOptions({ ...capability, modelDiscovery: "named" })[2].note, "named in the harness's help");
});

test("only a harness that cannot list account models offers a typed one, marked as unverified", () => {
  const custom = modelOptions(capabilityOf(catalog, "claude-code")).find((o) => o.id === CUSTOM_MODEL);
  assert.equal(custom.label, "Other model…");
  assert.match(custom.note, /not verified/);
  assert.equal(modelOptions(capabilityOf(catalog, "pi")).some((o) => o.id === CUSTOM_MODEL), false);
  assert.match(selectionErrors(catalog, { harness: "claude-code", model: CUSTOM_MODEL, customModel: "", reasoning: "" }).customModel, /Type the model name/);
});

test("an unavailable harness cannot be picked and says why", () => {
  const option = harnessOptions(catalog).find((o) => o.id === "gone");
  assert.equal(option.disabled, true);
  assert.equal(option.note, "not installed");
  assert.deepEqual(modelOptions(capabilityOf(catalog, "gone")), []);
  assert.match(selectionErrors(catalog, { harness: "gone" }).harness, /not installed/);
});

test("a Pi with no model offers no choice, its own default included, and cannot be saved until it lists one", () => {
  // How `aw harnesses` reports a Pi that lists no model, and then the same Pi once a provider is configured.
  const none = { harness: "pi", name: "Pi", available: false, problems: ["Pi lists no model; configure a provider or log in with Pi, then refresh"], modelDiscovery: "none", modelNote: "", models: [], customModelAllowed: false, reasoning: [] };
  const withPi = (pi) => catalogFrom({ ok: true, value: { harnesses: harnesses.map((h) => (h.harness === "pi" ? pi : h)) } });
  const onPi = setUp({ profiles: [profile({ model: "", reasoning: "" })], primary: rowRef("p1") });

  const before = withPi(none);
  assert.equal(harnessOptions(before).find((o) => o.id === "pi").disabled, true);
  assert.deepEqual(modelOptions(capabilityOf(before, "pi")), []);
  assert.deepEqual(reasoningOptions(capabilityOf(before, "pi"), ""), []);
  const refused = validateProject(unconfigured, onPi, before);
  assert.deepEqual(refused.map((e) => e.field), ["profile:p1:harness"]);
  assert.match(refused[0].message, /configure a provider or log in with Pi, then refresh/);
  assert.equal(projectChoices(unconfigured, onPi, before).ok, false);

  // Refresh reads the harnesses again: the same form is now complete, with Pi's own default among the choices.
  assert.equal(modelOptions(capabilityOf(catalog, "pi"))[0].label, "Harness default");
  assert.deepEqual(written(onPi, catalog).profiles.map((p) => [p.harness, p.model]), [["pi", undefined]]);

  // Another harness keeps its own default.
  assert.equal(modelOptions(capabilityOf(before, "claude-code"))[0].label, "Harness default");
});

test("changing the harness or model marks the earlier choices invalid and substitutes nothing", () => {
  const form = initForm({ profiles: [profile({ harness: "claude-code" })] });
  const errors = validateProject(inspection(), form, catalog);
  assert.deepEqual(errors.map((e) => e.field), ["profile:p1:model"]);
  assert.equal(form.profiles[0].model, "local/qwen", "the choice stays what the person picked");
  assert.equal(projectChoices(inspection(), form, catalog).ok, false);
  assert.match(selectionErrors(catalog, { harness: "pi", model: "local/tiny", reasoning: "low" }).reasoning, /Choose again/);
});

test("while models are loading or cannot be read, the form says so and cannot be submitted with a profile", () => {
  assert.match(selectionErrors(loadingCatalog(), { harness: "pi" }).harness, /Still reading/);
  const failed = catalogFrom({ ok: false, error: { message: "pi did not answer" } });
  assert.equal(failed.status, "error");
  assert.equal(failed.message, "pi did not answer");
  assert.equal(catalogFrom({ ok: true, value: {} }).status, "error");
  assert.equal(projectChoices(inspection(), initForm({ profiles: [profile()] }), failed).ok, false);
});

test("the harness's own settings write no model and no reasoning", () => {
  const built = projectChoices(inspection(), initForm({ profiles: [profile({ model: "", reasoning: "" })] }), catalog);
  const written = JSON.parse(JSON.stringify(built.choices.profiles[0]));
  assert.equal("model" in written, false);
  assert.equal("reasoning" in written, false);
});

// ---- the space's project ------------------------------------------------------------------------------------------------------------

const probeOf = (found) => async (folder) => {
  const at = found[folder.replace(/\\/g, "/")];
  return { config: !!at?.config, repository: !!at?.repository };
};
const space = (o = {}) => ({ id: "s1", name: "app", folder: "C:/work/app", machine: null, tabs: [{ id: "t1" }], ...o });
const at = (cwd, tab = "t1") => [{ pane: "p1", tab, terminal: "term1", cwd }];
const where = { home: "C:/Users/me", probe: probeOf({ "C:/work/app": { repository: true }, "C:/work/other": { config: true } }) };

test("the focused space supplies the project, from where its terminal is", async () => {
  const project = await projectOfSpace(space(), at("C:\\work\\app\\src\\deep"), where);
  assert.ok(samePath(project.root, "C:/work/app"), project.root);
  assert.equal(project.source, "terminal");
});

test("a space whose terminals moved elsewhere offers both folders and picks the terminal's", async () => {
  const project = await projectOfSpace(space(), at("C:/work/other"), where);
  assert.equal(project.root, "C:/work/other");
  assert.equal(project.alternative, "C:/work/app");
});

test("the home folder never becomes a project, and a remote space has none", async () => {
  const home = await projectOfSpace(space({ folder: "C:/Users/me" }), at("C:/Users/me"), where);
  assert.equal(home.root, null);
  assert.match(home.reason, /not in a project folder/);
  assert.match((await projectOfSpace(space({ machine: "box" }), [], where)).reason, /this computer/);
  assert.equal((await projectOfSpace(null, [], where)).root, null);
  assert.equal(await projectRootOf("C:/Users/me/notes", { home: "C:/Users/me", probe: probeOf({ "C:/Users/me": { repository: true } }) }), "C:/Users/me/notes");
});

test("another folder is never run inside this space: it is switched to or given a new space", async () => {
  const current = await projectOfSpace(space(), at("C:/work/app"), where);
  const other = await projectOfSpace(space({ id: "s2", name: "other", folder: "C:/work/other", tabs: [] }), [], where);
  assert.equal(placeFolder(current, [current, other], "c:\\work\\APP").kind, "here");
  const switched = placeFolder(current, [current, other], "C:/work/other");
  assert.equal(switched.kind, "switch");
  assert.deepEqual(switched.spaces.map((s) => s.id), ["s2"]);
  assert.equal(placeFolder(current, [current, other], "C:/work/new").kind, "new_space");
  assert.equal(displayFor(current, "C:/work/other"), null);
  assert.deepEqual(displayFor(current, "C:/work/app"), { space: "s1" });
});

test("only requests that start agent work say where to show it", () => {
  assert.deepEqual(withDisplay({ operation: "start_task" }, { space: "s1" }), { operation: "start_task", display: { space: "s1" } });
  for (const operation of ["accept", "abort", "bind_role"]) assert.deepEqual(withDisplay({ operation }, { space: "s1" }), { operation });
  assert.deepEqual(withDisplay({ operation: "approve" }, null), { operation: "approve" });
});

// ---- task agents --------------------------------------------------------------------------------------------------------------------

const terminal = (address, role, o = {}) => ({ address, state: "live", status: "working", labels: { aw_run: TASK_ID, aw_role: role, "herdr.space": "s1", "herdr.tab": "t9" }, ...o });

test("a task's agents are exactly the live terminals labelled with it, the Primary first", () => {
  const list = [terminal("b", "reviewer"), terminal("a", "primary"), terminal("c", "prover", { state: "exited" }), terminal("d", "primary", { labels: { aw_run: "other" } }), { address: "e", state: "live" }];
  assert.deepEqual(agentsOfTask(list, TASK_ID).map((a) => [a.terminal, a.role]), [["a", "primary"], ["b", "reviewer"]]);
  const delegated = agentsOfTask([terminal("w", "worker"), terminal("p", "primary")], TASK_ID);
  assert.deepEqual(delegated.map((a) => a.roleName), ["Primary", "Worker"]);
});

test("a task tab and its panes are named once and never over the person's own names", () => {
  const inputs = { terminals: [terminal("a", "primary")], spaces: [{ tabs: [{ id: "t9", named: false }] }], panes: [{ pane: "p9", terminal: "a", tab: "t9" }], intentOf: () => "Add a retry", done: new Set() };
  const { renames } = renamePlan(inputs);
  assert.deepEqual(renames.map((c) => c.command), ["tab.rename", "pane.rename"]);
  assert.equal(renames[0].args.name, "AW: Add a retry");
  assert.deepEqual(renamePlan({ ...inputs, done: new Set(renames.flatMap((c) => c.keys)) }).renames, []);
  assert.deepEqual(renamePlan({ ...inputs, intentOf: () => null }).renames.map((c) => c.command), ["pane.rename"], "a tab is not named before its task's objective is known");
  assert.deepEqual(renamePlan({ ...inputs, spaces: [{ tabs: [{ id: "t9", named: true }] }], panes: [{ pane: "p9", terminal: "a", tab: "t9", name: "mine" }] }).renames, []);
});

/** A Herdr app with one space, as far as naming a task tab can see it, and a cockpit that applies its plans to it. */
function cockpitOnHerdr(intent = "Add a retry") {
  const app = { tabs: new Map(), panes: new Map(), terminals: new Map(), next: 0 };
  const done = new Set();
  return {
    /** An agent is started in the task's tab, which Herdr makes (unnamed) when it has no tab of that id. */
    start(role) {
      const id = `x${++app.next}`;
      if (!app.tabs.has("t9")) app.tabs.set("t9", { id: "t9", named: false, name: null });
      app.terminals.set(id, terminal(id, role));
      app.panes.set(id, { pane: `p-${id}`, terminal: id, tab: "t9", name: null });
      return id;
    },
    /** The pane of an agent at rest is closed; a tab goes with its last pane. */
    close(id) {
      app.terminals.delete(id);
      app.panes.delete(id);
      if (app.panes.size === 0) app.tabs.delete("t9");
    },
    clearName() {
      Object.assign(app.tabs.get("t9"), { named: false, name: null });
    },
    poll() {
      const plan = renamePlan({ terminals: [...app.terminals.values()], spaces: [{ tabs: [...app.tabs.values()] }], panes: [...app.panes.values()], intentOf: () => intent, done });
      for (const key of plan.seen) done.add(key);
      for (const change of plan.renames) {
        if (change.command === "tab.rename") Object.assign(app.tabs.get(change.args.id), { named: true, name: change.args.name });
        else [...app.panes.values()].find((p) => p.pane === change.args.pane).name = change.args.name;
        for (const key of change.keys) done.add(key);
      }
    },
    title: () => app.tabs.get("t9")?.name ?? null,
  };
}

test("a task tab keeps its title through Resume and Request changes, which reopen the Primary in a tab Herdr makes anew", () => {
  const herdr = cockpitOnHerdr();
  let primary = herdr.start("primary");
  herdr.poll();
  assert.equal(herdr.title(), "AW: Add a retry");

  for (const transition of ["resume after a block", "request changes"]) {
    herdr.close(primary);
    // The cockpit may or may not look while the tab is gone: here it does not.
    primary = herdr.start("primary");
    assert.equal(herdr.title(), null, transition);
    herdr.poll();
    assert.equal(herdr.title(), "AW: Add a retry", transition);
  }
});

test("a task tab has its title again after a Worker recovery, with the Worker started beside the reopened Primary", () => {
  const herdr = cockpitOnHerdr();
  const first = herdr.start("primary");
  herdr.poll();
  herdr.close(first);
  const primary = herdr.start("primary");
  herdr.poll();
  herdr.start("worker");
  herdr.poll();
  assert.equal(herdr.title(), "AW: Add a retry");
  herdr.close(primary);
  herdr.start("primary");
  herdr.poll();
  assert.equal(herdr.title(), "AW: Add a retry", "a tab that stayed keeps its name");
});

test("a title the person clears stays cleared while the tab lasts, whoever joins it", () => {
  const herdr = cockpitOnHerdr();
  const primary = herdr.start("primary");
  herdr.poll();
  herdr.poll();
  herdr.clearName();
  herdr.poll();
  assert.equal(herdr.title(), null);
  herdr.start("worker");
  herdr.poll();
  herdr.close(primary);
  herdr.start("primary");
  herdr.poll();
  assert.equal(herdr.title(), null);
});

test("going to an agent uses Herdr's agent focus when Herdr lists it, else the pane", () => {
  assert.equal(jumpCommand({ terminal: "a" }, [{ address: "a" }]).command, "agent.focus");
  assert.equal(jumpCommand({ terminal: "a" }, []).command, "pane.focus");
});

// ---- configured defaults ------------------------------------------------------------------------------------------------------------

const withProject = (project, o = {}) => newTaskContext(inspection({ project: { ...inspection().project, ...project }, ...o }));

test("a project that selects only a Primary and a reviewer preselects no Worker and needs none", () => {
  const ctx = newTaskContext(inspection());
  const defaults = newTaskDefaults(ctx);
  assert.deepEqual([defaults.primary, defaults.worker, defaults.reviewer, defaults.prover, workerRequired(ctx)], ["pi-local", null, "claude-default", null, false]);
});

test("the configured Primary and Worker are preselected, and choosing another Primary leaves the Worker alone", () => {
  const ctx = withProject({ roles: { primary: "claude-default", worker: "pi-local" } });
  const defaults = newTaskDefaults(ctx);
  assert.deepEqual([defaults.primary, defaults.worker], ["claude-default", "pi-local"]);
  assert.equal(roleOptions(ctx, defaults, "primary").find((o) => o.id === "claude-default").note, "project default");

  const asConfigured = newTaskRequest(ctx, { objective: "do", ...defaults, acceptance: "human" });
  assert.deepEqual(asConfigured.request.bindings, { primary: "claude-default", worker: "pi-local" });

  const changed = newTaskRequest(ctx, { objective: "do", ...defaults, primary: "pi-local", acceptance: "human" });
  assert.deepEqual(changed.request.bindings, { primary: "pi-local", worker: "pi-local" });
});

test("without a usable configured profile nothing is selected for the role and one must be chosen", () => {
  const none = withProject({ roles: {} });
  assert.deepEqual([newTaskDefaults(none).primary, newTaskDefaults(none).worker], [null, null]);
  assert.deepEqual(validateNewTask(none, { objective: "do" }).map((e) => e.field), ["primary"]);

  const delegating = withProject({ executionStrategy: "delegate_execution" });
  assert.equal(workerRequired(delegating), true);
  assert.deepEqual(validateNewTask(delegating, { objective: "do", primary: "pi-local" }).map((e) => e.field), ["worker"]);

  const noPrimary = withProject({ roles: { primary: "ghost", worker: "pi-local" } });
  assert.deepEqual([newTaskDefaults(noPrimary).primary, newTaskDefaults(noPrimary).worker], [null, "pi-local"], "a Primary that cannot be used is never replaced by the Worker");
});

const withBrokenPi = (project) => withProject(project, { profiles: [{ id: "claude-default", harness: "claude-code", usable: true, problems: [] }, { id: "pi-local", harness: "pi", usable: false, problems: ["pi is not installed"] }] });
const fieldsWrong = (ctx, form) => validateNewTask(ctx, { objective: "do", acceptance: "human", ...form }).map((e) => e.field);

test("an optional default Worker that cannot run stays selected, says so and does not hold up the task", () => {
  for (const executionStrategy of ["adaptive", "primary_only"]) {
    const ctx = withBrokenPi({ executionStrategy, roles: { primary: "claude-default", worker: "pi-local" } });
    const defaults = newTaskDefaults(ctx);
    assert.deepEqual([defaults.worker, workerRequired(ctx)], ["pi-local", false]);
    assert.match(roleNote(ctx, defaults, "worker"), /pi is not installed/);
    assert.equal(roleOptions(ctx, defaults, "worker").find((o) => o.id === "pi-local").disabled, false);

    const started = newTaskRequest(ctx, { objective: "do", ...defaults, acceptance: "human" });
    assert.deepEqual(started.request.bindings, { primary: "claude-default", worker: "pi-local" });
  }
});

test("a role the task cannot start without must be able to run", () => {
  const delegating = withBrokenPi({ executionStrategy: "delegate_execution", roles: { primary: "claude-default", worker: "pi-local" } });
  const asked = newTaskDefaults(delegating);
  assert.equal(asked.worker, "pi-local", "the default stays shown, never silently replaced");
  assert.equal(roleOptions(delegating, asked, "worker").find((o) => o.id === "pi-local").disabled, true);
  assert.match(validateNewTask(delegating, { objective: "do", acceptance: "human", ...asked }).find((e) => e.field === "worker").message, /pi is not installed/);

  const ctx = withBrokenPi({ roles: { primary: "pi-local" } });
  assert.equal(newTaskDefaults(ctx).primary, null);
  assert.match(roleNote(ctx, newTaskDefaults(ctx), "primary"), /pi is not installed/);
  assert.deepEqual(fieldsWrong(ctx, { primary: "pi-local" }), ["primary"]);

  const judges = { primary: "claude-default", reviewer: "pi-local", prover: "pi-local" };
  assert.deepEqual(fieldsWrong(ctx, judges), []);
  assert.deepEqual(fieldsWrong(ctx, { ...judges, requireReview: true }), ["reviewer"]);
  assert.deepEqual(fieldsWrong(ctx, { ...judges, requireProve: true }), ["prover"]);
});

test("a new project writes a Worker only when one was chosen", () => {
  const alone = projectChoices(inspection(), initForm(), catalog);
  assert.equal(alone.choices.roles.worker, undefined);
  const claude = profile({ key: "p2", name: "claude-strong", harness: "claude-code", model: "", reasoning: "" });
  const both = projectChoices(inspection(), initForm({ profiles: [claude, profile()], primary: rowRef("p2"), worker: rowRef("p1") }), catalog);
  assert.deepEqual([both.choices.roles.primary, both.choices.roles.worker], ["claude-strong", "pi-local"]);
  const refused = placeProblems(initForm(), ["Worker profile 'x' is not defined.", "'roles.primary' is required.", "Choose the profile the Primary runs under."]);
  assert.deepEqual(refused.errors.map((e) => e.field), ["worker", "primary", "primary"]);
});

// ---- the starter profile -----------------------------------------------------------------------------------------------------------

const unconfigured = inspection({ configState: "missing", project: null, profiles: [] });
/** The setup form with the project filled in and the profiles and roles as setup proposes them. */
const setUp = (o = {}) => ({ ...initDraft(unconfigured), toolchain: "dotnet", checks: [check()], writable: ["src/**"], acceptance: "human", ...o });
const starter = (o = {}) => ({ ...initDraft(unconfigured).profiles[0], ...o });
const written = (form, harnessCatalog = catalog) => {
  const built = projectChoices(unconfigured, form, harnessCatalog);
  assert.equal(built.ok, true, built.problems?.join());
  const { profiles, roles } = JSON.parse(JSON.stringify(built.choices));
  return { profiles, roles };
};

test("setup visibly proposes claude-default, left on the harness's own model and reasoning, for the Primary only", () => {
  const draft = initDraft(unconfigured);
  assert.deepEqual(draft.profiles, [{ key: "starter", name: "claude-default", harness: "claude-code", model: "", reasoning: "" }]);
  assert.deepEqual([draft.primary, draft.worker, draft.reviewer, draft.prover], [rowRef("starter"), "", "", ""]);

  draft.profiles[0].name = "mine";
  assert.equal(initDraft(unconfigured).profiles[0].name, "claude-default", "a form's changes stay its own");
});

test("saving setup writes the proposed profile as an ordinary one", () => {
  assert.deepEqual(written(setUp()), { profiles: [{ id: "claude-default", harness: "claude-code" }], roles: { primary: "claude-default" } });
});

test("the proposed profile can be renamed, changed or removed like any other", () => {
  assert.deepEqual(written(setUp({ profiles: [starter({ name: "lead" })] })), { profiles: [{ id: "lead", harness: "claude-code" }], roles: { primary: "lead" } });

  const changed = written(setUp({ profiles: [starter({ harness: "pi", model: "local/qwen", reasoning: "low" })] }));
  assert.deepEqual(changed.profiles, [{ id: "claude-default", harness: "pi", model: "local/qwen", reasoning: "low" }]);

  const replaced = written(setUp({ profiles: [profile()], primary: rowRef("p1") }));
  assert.deepEqual([replaced.profiles.map((p) => p.id), replaced.roles], [["pi-local"], { primary: "pi-local" }]);

  const stillChosen = validateProject(unconfigured, setUp({ profiles: [profile()] }), catalog);
  assert.deepEqual(stillChosen.map((e) => e.field), ["primary"], "removing the profile a role is on is not silently repaired");
  assert.deepEqual(validateProject(unconfigured, setUp({ profiles: [], primary: "" }), catalog).map((e) => e.field), ["primary"]);
});

test("where Claude Code cannot be used, the proposal says so and nothing stands in for it", () => {
  const without = catalogFrom({ ok: true, value: { harnesses: harnesses.map((h) => (h.harness === "claude-code" ? { ...h, available: false, problems: ["not installed"] } : h)) } });
  assert.deepEqual(validateProject(unconfigured, setUp(), without).map((e) => e.field), ["profile:starter:harness"]);
  assert.deepEqual(written(setUp({ profiles: [profile()], primary: rowRef("p1") }), without).roles, { primary: "pi-local" });
});

test("without Claude Code setup is complete once every chosen role runs under a usable profile", () => {
  const without = catalogFrom({ ok: true, value: { harnesses: harnesses.map((h) => (h.harness === "claude-code" ? { ...h, available: false, problems: ["not installed"] } : h)) } });
  const onPi = { harness: "pi", model: "local/qwen", reasoning: "low" };

  // The proposal changed to Pi, removed in favour of a new profile, or left where it is with no role on it.
  assert.deepEqual(written(setUp({ profiles: [starter(onPi)] }), without).profiles, [{ id: "claude-default", ...onPi }]);
  assert.deepEqual(written(setUp({ profiles: [profile()], primary: rowRef("p1") }), without).profiles.map((p) => p.harness), ["pi"]);
  const left = written(setUp({ profiles: [starter(), profile()], primary: rowRef("p1") }), without);
  assert.deepEqual([left.profiles.map((p) => p.id), left.roles], [["claude-default", "pi-local"], { primary: "pi-local" }]);

  // Any role still on it, or anything the person typed into it that cannot run, is said.
  assert.deepEqual(validateProject(unconfigured, setUp({ profiles: [starter(), profile()], primary: rowRef("p1"), reviewer: rowRef("starter") }), without).map((e) => e.field), ["profile:starter:harness"]);
  assert.deepEqual(validateProject(unconfigured, setUp({ profiles: [starter({ name: "mine" }), profile()], primary: rowRef("p1") }), without).map((e) => e.field), ["profile:starter:harness"]);
});

test("editing shows exactly the saved profiles: the proposal is never added back", () => {
  const saved = editDraft({ profiles: [{ id: "pi-local", harness: "pi" }], roles: { primary: "pi-local" } });
  assert.deepEqual(saved.profiles.map((p) => p.name), ["pi-local"]);
  assert.equal(saved.primary, rowRef(saved.profiles[0].key));
  assert.deepEqual(editDraft({}).profiles, []);
});

// ---- projects without verification checks -------------------------------------------------------------------------------------------

test("a custom project can be set up with no check when the person judges the work", () => {
  const form = initForm({ toolchain: "custom", checks: [] });
  const built = projectChoices(inspection(), form, catalog);
  assert.equal(built.ok, true, built.problems?.join());
  assert.deepEqual(built.choices.verification, []);
  assert.deepEqual(validateProject(inspection(), { ...form, acceptance: "none" }, catalog).map((e) => e.field), ["acceptance"]);
  assert.deepEqual(validateProject(inspection(), { ...form, toolchain: "dotnet" }, catalog).map((e) => e.field), ["checks"]);
});

test("with no check, a task cannot be started as completing on its own", () => {
  const ctx = newTaskContext(inspection());
  assert.equal(ctx.checkCount, 0);
  assert.deepEqual(validateNewTask(ctx, { objective: "do", primary: "pi-local", acceptance: "none" }).map((e) => e.field), ["acceptance"]);
});

test("an unverified result is never presented as verified", () => {
  const unverified = task({
    stage: "accept",
    stageReason: "awaiting_human_acceptance",
    verification: { currency: "current", outcome: "unavailable", currentRunId: "r", runs: [{ id: "r", outcome: "unavailable", checks: [] }] },
  });
  const detail = detailOf(unverified);
  assert.ok(detail.notices.some((n) => n.id === "verification_unavailable"));
  assert.match(detail.stageReason, /not been verified/);
  assert.equal(decisionPanel(task()), null, "no decision is offered without a gate");
});

test("only a result that passed is said to be verified while it waits for ACCEPT", () => {
  const waiting = (verification) => detailOf(task({ stage: "accept", stageReason: "awaiting_human_acceptance", verification })).stageReason;
  const run = (outcome, currency = "current") => ({ currency, outcome, currentRunId: "r", runs: [{ id: "r", outcome, checks: [] }] });
  assert.equal(waiting(run("passed")), "The work is verified and waiting for your ACCEPT.");
  assert.equal(waiting(run("passed", "stale")), "The work is waiting for your ACCEPT.");
  assert.equal(waiting({ currency: "none", outcome: null, currentRunId: null, runs: [] }), "The work is waiting for your ACCEPT.");
  assert.doesNotMatch(waiting(run("unavailable")).replace("not been verified", ""), /verified|passed/);
});

test("an accepted unverified task no longer asks to be judged, and still says it was not verified", () => {
  const accepted = detailOf(task({
    state: "completed",
    stage: "none",
    stageReason: "terminal",
    pendingRequest: null,
    requirements: { ...task().requirements, acceptance: "human_required" },
    verification: { currency: "current", outcome: "unavailable", currentRunId: "r", runs: [{ id: "r", outcome: "unavailable", checks: [] }] },
  }));
  assert.deepEqual(accepted.notices.map((n) => [n.title, n.tone]), [["Completed without verification", "muted"]]);
  assert.doesNotMatch(accepted.notices[0].text, /before you ACCEPT/);
  assert.match(accepted.sections.find((s) => s.id === "work").markdown, /not verified/);
});

test("a finished task shows no notice about work still being revised", () => {
  const cancelled = detailOf(task({ state: "cancelled", pendingRequest: null, verification: { currency: "current", outcome: "failed", runs: [] } }));
  assert.deepEqual(cancelled.notices, []);
});
