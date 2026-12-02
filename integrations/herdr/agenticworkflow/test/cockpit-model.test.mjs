// What a task selects and how it is executed, editing a project's configuration, listing one project's tasks, and changing a role's profile to repair a task.

import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync, readdirSync } from "node:fs";
import { AwClient, KIND, explain } from "../lib/aw.js";
import { bindRequest, canChangeProfile } from "../lib/commands.js";
import { recoveryPanel } from "../lib/controls.js";
import { newTaskContext, newTaskDefaults, newTaskRequest, roleOptions, validateNewTask } from "../lib/forms.js";
import { CUSTOM_MODEL, catalogFrom, loadingCatalog } from "../lib/harness.js";
import { detailOf } from "../lib/model.js";
import { adoptedModel, argumentsOf, editDraft, isUnchangedProfile, placeProblems, projectChoices, rowRef, savedText, validateProject } from "../lib/project-form.js";
import { listedFolder } from "../lib/project.js";
import { profileChoices, rolesOf } from "../lib/roles.js";
import { ROLE_HELP, STRATEGIES, blockText } from "../lib/text.js";
import { FormState } from "../lib/validation.js";
import { binding, blockedTask, task } from "./fixtures.js";

const ROLES = ["primary", "worker", "reviewer", "prover"];

const profiles = (broken = []) =>
  [
    { id: "claude-default", harness: "claude-code", model: null, reasoning: null },
    { id: "claude-sonnet", harness: "claude-code", model: "sonnet", reasoning: "high" },
    { id: "pi-local", harness: "pi", model: "local/qwen", reasoning: "low" },
  ].map((p) => ({ ...p, usable: !broken.includes(p.id), problems: broken.includes(p.id) ? [`${p.harness} is not available`] : [] }));

const ALL = { primary: "claude-sonnet", worker: "pi-local", reviewer: "claude-default", prover: "claude-sonnet" };

const inspection = ({ roles = ALL, executionStrategy, broken } = {}) => ({
  workspace: "C:/proj",
  workspaceExists: true,
  configState: "ready",
  problems: [],
  project: { toolchain: "custom", acceptance: "human", checks: [], roles, executionStrategy },
  profiles: profiles(broken),
  prerequisites: [],
  harnesses: ["claude-code", "pi"],
  toolchains: ["dotnet", "custom"],
  acceptance: ["none", "human"],
});

const context = (options) => newTaskContext(inspection(options));
const form = (ctx, o = {}) => ({ objective: "do", ...newTaskDefaults(ctx), ...o });
const wrong = (ctx, o) => validateNewTask(ctx, form(ctx, o)).map((e) => e.field);

// ---- New Task ---------------------------------------------------------------------------------------------------------------------

test("the project's defaults populate all four roles", () => {
  const defaults = newTaskDefaults(context());
  assert.deepEqual(ROLES.map((r) => defaults[r]), ["claude-sonnet", "pi-local", "claude-default", "claude-sonnet"]);
});

test("choosing other profiles for a task changes the request and leaves the project's defaults alone", () => {
  const source = inspection();
  const ctx = newTaskContext(source);
  const built = newTaskRequest(ctx, form(ctx, { primary: "pi-local", worker: "claude-sonnet", reviewer: "pi-local", prover: "pi-local" }));
  assert.deepEqual(built.request.bindings, { primary: "pi-local", worker: "claude-sonnet", reviewer: "pi-local", prover: "pi-local" });
  assert.deepEqual(source.project.roles, ALL);
  assert.deepEqual(newTaskDefaults(ctx).primary, "claude-sonnet");
});

test("the execution strategy is Adaptive unless the project says otherwise, and the three are offered in order", () => {
  assert.equal(newTaskDefaults(context()).executionStrategy, "adaptive");
  assert.equal(newTaskDefaults(context({ executionStrategy: "primary_only" })).executionStrategy, "primary_only");
  assert.deepEqual(STRATEGIES.map((s) => [s.id, s.label]), [["adaptive", "Adaptive"], ["primary_only", "Primary only"], ["delegate_execution", "Delegate execution"]]);
  assert.doesNotMatch(STRATEGIES.map((s) => s.help).join(" "), /complex|review|prove/i, "a strategy claims no complexity detection and says nothing about the stages");
});

test("the request carries the strategy shown, and the strategy changes no stage", () => {
  const ctx = context();
  for (const { id } of STRATEGIES) {
    const built = newTaskRequest(ctx, form(ctx, { executionStrategy: id, requireReview: true }));
    assert.equal(built.request.executionStrategy, id);
    assert.equal(built.request.requireReview, true);
    assert.equal("requireProve" in built.request, false);
    assert.deepEqual(built.request.bindings, ALL);
  }
});

test("Delegate execution without a Worker is refused beside the Worker, and nothing is selected in its place", () => {
  const ctx = context({ roles: { primary: "claude-sonnet" } });
  const values = form(ctx, { executionStrategy: "delegate_execution" });
  assert.deepEqual(validateNewTask(ctx, values).map((e) => e.field), ["worker"]);
  const state = new FormState();
  state.touch("worker");
  assert.match(state.errorFor("worker", validateNewTask(ctx, values)), /Delegate execution needs a Worker/);
  assert.equal(newTaskRequest(ctx, values).ok, false);
  assert.equal(values.worker, null);
  assert.equal(values.executionStrategy, "delegate_execution");
  assert.equal(roleOptions(ctx, values, "worker").some((o) => o.id === ""), false, "a required role offers no None");
});

test("an unavailable Worker holds back only the task that delegates", () => {
  const ctx = context({ broken: ["pi-local"] });
  assert.deepEqual(wrong(ctx, { executionStrategy: "adaptive" }), []);
  assert.deepEqual(wrong(ctx, { executionStrategy: "primary_only" }), []);
  assert.deepEqual(wrong(ctx, { executionStrategy: "delegate_execution" }), ["worker"]);
  assert.equal(newTaskRequest(ctx, form(ctx)).request.bindings.worker, "pi-local", "the selection is kept, not replaced");
});

test("an unavailable profile is refused only for a role the task requires", () => {
  const ctx = context({ broken: ["claude-default"] });
  assert.deepEqual(wrong(ctx, {}), []);
  assert.deepEqual(wrong(ctx, { requireReview: true }), ["reviewer"]);
  assert.deepEqual(wrong(ctx, { primary: "claude-default" }), ["primary"]);
  assert.deepEqual(wrong(ctx, { worker: "ghost", executionStrategy: "primary_only" }), ["worker"], "a profile that does not exist is wrong whether used or not");
});

test("None is offered only for an optional role the project has no default for", () => {
  const ctx = context({ roles: { primary: "claude-sonnet", worker: "pi-local" } });
  const values = form(ctx);
  assert.equal(roleOptions(ctx, values, "primary")[0].id, "claude-default");
  assert.notEqual(roleOptions(ctx, values, "worker")[0].id, "", "a project default applies unless another profile is named");
  assert.equal(roleOptions(ctx, values, "reviewer")[0].id, "");
  assert.equal("reviewer" in newTaskRequest(ctx, values).request.bindings, false);
});

test("any harness's profile can be the Primary or the Worker", () => {
  const ctx = context();
  const built = newTaskRequest(ctx, form(ctx, { primary: "pi-local", worker: "claude-sonnet" }));
  assert.equal(built.ok, true);
  assert.deepEqual([built.request.bindings.primary, built.request.bindings.worker], ["pi-local", "claude-sonnet"]);
  assert.equal(ctx.profiles.find((p) => p.id === "pi-local").label, "pi-local → Pi → local/qwen → low");
});

// ---- selected is not started --------------------------------------------------------------------------------------------------------

const bound = (extra = {}) =>
  task({
    bindings: [binding("primary", "claude-sonnet", "claude-code", "sonnet"), binding("worker", "pi-local", "pi", "local/qwen"), binding("reviewer", "claude-default", "claude-code"), binding("prover", "claude-sonnet", "claude-code")],
    roles: ROLES.map((role, i) => ({ role, profile: ["claude-sonnet", "pi-local", "claude-default", "claude-sonnet"][i], materialized: role === "primary", session: role === "primary" ? "abcdef1234567890" : null })),
    executionStrategy: "adaptive",
    executor: "primary",
    delegations: [],
    ...extra,
  });

const statuses = (t, agents) => rolesOf(t, agents).map((r) => r.status);

test("a selected role that never started is not shown as running", () => {
  assert.deepEqual(statuses(bound()), ["Active", "Not started", "Not required", "Not required"]);
  assert.equal(rolesOf(bound())[0].session, "abcdef12");
  assert.equal(statuses(bound({ executionStrategy: "primary_only" }))[1], "Not used (Primary only)");
  const required = bound({ requirements: { ...task().requirements, review: { origin: "human", satisfied: false } } });
  assert.deepEqual(statuses(required).slice(2), ["Not started", "Not required"]);
  assert.deepEqual(statuses(bound({ state: "completed" })).slice(0, 2), ["Finished", "Never started"]);
  assert.deepEqual(statuses(task({ roles: [] })).slice(1), ["Not selected", "Not selected", "Not selected"]);
});

test("an agent shown in Herdr says what it is doing", () => {
  const agents = [{ role: "primary", state: "idle" }, { role: "worker", state: "working" }, { role: "reviewer", state: "blocked" }];
  // the Primary holds the work, but its own terminal is idle: it is the current role, not claimed to be running
  assert.deepEqual(statuses(bound(), agents).slice(0, 3), ["Current", "Active", "Waiting for you"]);
  assert.deepEqual(statuses(bound({ stage: "review", stageReason: "review_due" }), agents).slice(0, 3), ["Resting", "Active", "Waiting for you"]);
});

test("the role Now names is the current role in Roles, whichever stage holds the work", () => {
  const live = { state: "running", operational: { liveness: "live" } };
  const roles = (t) => Object.fromEntries(rolesOf(t).map((r) => [r.role, r.status]));
  // implementing: the Primary
  assert.deepEqual(roles(bound({ ...live, stage: "implement", stageReason: "implementation_owed" })), { primary: "Active", worker: "Not started", reviewer: "Not required", prover: "Not required" });
  // the Primary is current but nothing is live: Current claims no process
  assert.equal(roles(bound({ state: "running", operational: { liveness: "not_live" }, stage: "what" })).primary, "Current");
  // delegated: the Worker holds the work, so the Primary rests
  const delegated = { ...live, stage: "implement", delegations: [{ isActive: true, brief: "do it" }], roles: bound().roles.map((r) => (r.role === "worker" ? { ...r, materialized: true, session: "w1" } : r)) };
  assert.deepEqual([roles(bound(delegated)).primary, roles(bound(delegated)).worker], ["Resting", "Active"]);
  // review: the Reviewer is current (not started yet) and the Worker is not Active any more
  const reviewing = { ...delegated, delegations: [], executor: "worker", stage: "review", requirements: { ...task().requirements, review: { origin: "human", satisfied: false } } };
  const during = roles(bound(reviewing));
  assert.equal(during.reviewer, "Current · not started");
  assert.equal(during.worker, "Resting");
  assert.equal(during.primary, "Resting");
  // the Reviewer's session is live and it is the one at work
  const started = { ...reviewing, roles: reviewing.roles.map((r) => (r.role === "reviewer" ? { ...r, materialized: true, session: "r1" } : r)) };
  assert.deepEqual([roles(bound(started)).reviewer, roles(bound(started)).worker], ["Active", "Resting"]);
  // proof
  const proving = { ...started, stage: "prove", requirements: { ...task().requirements, review: { origin: "human", satisfied: true }, prove: { origin: "human", satisfied: false } }, roles: started.roles.map((r) => (r.role === "prover" ? { ...r, materialized: true, session: "p1" } : r)) };
  assert.deepEqual(["reviewer", "prover"].map((r) => roles(bound(proving))[r]), ["Resting", "Active"]);
  // waiting for the person, or finished: nobody is current
  assert.equal(roles(bound({ state: "awaiting_human", operational: { liveness: "not_live" }, stage: "what", pendingRequest: { kind: "what_approval" } })).primary, "Resting");
  assert.equal(roles(bound({ state: "completed" })).primary, "Finished");
});

test("the task shows its execution strategy by name", () => {
  assert.equal(detailOf(bound({ executionStrategy: "delegate_execution" })).strategy, "Delegate execution");
});

// ---- changing a role's profile ------------------------------------------------------------------------------------------------------

/** No process holds the task: nobody is working on it. */
const idle = (liveness = "not_live") => ({ ...task().operational, liveness });

const unavailable = (extra = {}) =>
  blockedTask({
    ...bound(),
    state: "blocked",
    block: { kind: "recoverable_continuation", reason: "worker_unavailable: the Worker (profile 'pi-local') could not be started, so no delegation was recorded" },
    recovery: { actions: ["continue", "abort"], pendingWork: null },
    operational: idle(),
    ...extra,
  });

const withStarted = (t, started) => ({ ...t, roles: t.roles.map((r) => (r.role === started ? { ...r, materialized: true } : r)) });

test("a Worker that could not start and never did can be given another profile", () => {
  const t = unavailable();
  assert.equal(recoveryPanel(t).changeRole, "worker");
  assert.equal(rolesOf(t).find((r) => r.role === "worker").changeable, true);
  assert.match(blockText(t.block), /Worker could not be started/);
  assert.match(detailOf(t).block.text, /change it, then resume/);
});

test("the choice is of the project's profiles, the current one marked and unusable ones refused", () => {
  const choices = profileChoices(profiles(["pi-local"]), "claude-sonnet");
  assert.deepEqual(choices.map((c) => [c.id, c.disabled, c.note]), [["claude-default", false, null], ["claude-sonnet", true, "selected now"], ["pi-local", true, "pi is not available"]]);
});

test("changing it is one binding of this task, and resumes nothing", () => {
  const t = unavailable();
  const built = bindRequest(t, "worker", "claude-sonnet");
  assert.deepEqual(built.request, { operation: "bind_role", taskId: t.taskId, role: "worker", profile: "claude-sonnet" });
  const resume = recoveryPanel(t).actions.find((a) => a.id === "continue");
  assert.equal(resume.disabled, false);
  assert.equal(resume.build(t).request.operation, "continue_task");
});

test("a role that started keeps its profile, whichever it is", () => {
  for (const role of ["worker", "reviewer", "prover"]) {
    assert.equal(canChangeProfile(unavailable(), role), true, role);
    const started = withStarted(unavailable(), role);
    assert.equal(canChangeProfile(started, role), false, role);
    assert.match(bindRequest(started, role, "claude-sonnet").reason, /already started/);
  }
  assert.equal(recoveryPanel(withStarted(unavailable(), "worker")).changeRole, null);
});

test("the Primary is never changed, and nothing is changed while the task is being worked on or after it ended", () => {
  assert.equal(canChangeProfile(unavailable(), "primary"), false);
  assert.equal(bindRequest(unavailable(), "primary", "pi-local").ok, false);
  for (const state of ["running", "completed", "cancelled"]) assert.equal(canChangeProfile(unavailable({ state }), "worker"), false, state);
  assert.equal(canChangeProfile(unavailable({ state: "awaiting_human" }), "reviewer"), true);
  const atNativePrompt = unavailable({ state: "awaiting_human", operational: idle("live") });
  assert.equal(canChangeProfile(atNativePrompt, "worker"), false, "an agent at its own prompt is still being worked with");
  const alone = unavailable({ executionStrategy: "primary_only" });
  assert.deepEqual([canChangeProfile(alone, "worker"), canChangeProfile(alone, "reviewer")], [false, true]);
});

test("a change the controller refuses because the role started meanwhile is shown in its words", async () => {
  const said = "Role 'worker' has already materialized for this task and its binding is immutable.";
  const aw = new AwClient({ exec: async () => ({ code: 18, stdout: JSON.stringify({ error: { code: "already_bound", message: said } }), stderr: "" }), writeFile: async () => {}, awPath: "aw", requestDir: "C:/r", newId: () => "1" });
  const res = await aw.send(bindRequest(unavailable(), "worker", "claude-sonnet").request);
  assert.equal(res.error.kind, KIND.refused);
  assert.match(explain(res.error), /binding is immutable/);
});

// ---- one project's tasks ------------------------------------------------------------------------------------------------------------

test("the list is the space's project, its other folder only on request, and nothing without a project", () => {
  const project = { root: "C:/work/app", alternative: "C:/work/other" };
  assert.equal(listedFolder(project), "C:/work/app");
  assert.equal(listedFolder(project, "c:\\work\\OTHER\\"), "c:\\work\\OTHER\\");
  assert.equal(listedFolder(project, "C:/elsewhere"), "C:/work/app", "a folder of another space is never listed here");
  assert.equal(listedFolder({ root: null }, "C:/elsewhere"), null);
});

function client(answer) {
  const calls = [];
  const files = new Map();
  const aw = new AwClient({
    exec: async (program, args) => {
      calls.push(args);
      const out = answer(args);
      return { code: out.code ?? 0, stdout: JSON.stringify(out.body), stderr: "" };
    },
    writeFile: async (path, text) => files.set(path, text),
    awPath: "aw",
    requestDir: "C:/state/requests",
    newId: () => "id1",
  });
  return { aw, calls, files };
}

test("a project's tasks are asked for by its folder", async () => {
  const { aw, calls } = client(() => ({ body: { tasks: [] } }));
  await aw.listTasks(100, "C:/work/app");
  await aw.listTasks(100, null);
  assert.deepEqual(calls, [["ctl", "tasks", "--workspace", "C:/work/app", "--limit", "100"], ["ctl", "tasks", "--limit", "100"]]);
});

// ---- editing the project configuration ----------------------------------------------------------------------------------------------

const catalog = catalogFrom({
  ok: true,
  value: {
    harnesses: [
      { harness: "claude-code", name: "Claude Code", available: true, problems: [], modelDiscovery: "offered", models: [{ id: "sonnet", reasoning: ["low", "high"] }], customModelAllowed: true, reasoning: ["low", "high"] },
      { harness: "pi", name: "Pi", available: false, problems: ["not installed"], modelDiscovery: "none", models: [], customModelAllowed: false, reasoning: [] },
    ],
  },
});

const loaded = () => ({
  toolchain: "custom",
  profiles: [
    { id: "strong", harness: "claude-code", model: "claude-exact-name", reasoning: "high", description: "Strong one" },
    { id: "pi-local", harness: "pi", model: "local/qwen", reasoning: "low", description: null },
  ],
  roles: { primary: "strong", worker: "pi-local", reviewer: "strong", prover: null },
  executionStrategy: "adaptive",
  verification: [{ id: "tests", executable: "runner", arguments: ["--filter", "Category=A B"], timeoutSeconds: 120, description: "the tests" }],
  writable: ["src/**", "tests/**"],
  protected: ["docs"],
  acceptance: "human",
  maxTurns: 5,
  allowCommands: ["tool restore"],
  operatingNotes: "Line one.\nLine two.",
});

/** The edit form's values as the screen reads them when the person has changed nothing. */
const untouched = (config) => {
  const draft = editDraft(config);
  return { ...draft, checks: draft.checks.map((c, i) => ({ ...c, key: `c${i}` })), profiles: draft.profiles.map((p) => ({ ...p, customModel: p.model })) };
};

const wire = (value) => JSON.parse(JSON.stringify(value));
const withoutNulls = (value) => JSON.parse(JSON.stringify(value, (_k, v) => (v === null ? undefined : v)));

test("saving an untouched configuration sends it back exactly, whatever this computer can run", () => {
  for (const harnesses of [catalog, loadingCatalog()]) {
    const built = projectChoices(inspection(), untouched(loaded()), harnesses);
    assert.equal(built.ok, true, built.problems?.join());
    assert.deepEqual(wire(built.choices), withoutNulls(loaded()));
  }
});

test("a model the harness does not list is shown as the exact name it is", () => {
  const values = untouched(loaded());
  const adopted = adoptedModel(catalog, values.profiles[0]);
  assert.deepEqual(adopted, { model: CUSTOM_MODEL, customModel: "claude-exact-name" });
  assert.equal(isUnchangedProfile({ ...values.profiles[0], ...adopted }), true);
  assert.equal(adoptedModel(catalog, { harness: "claude-code", model: "sonnet" }), null);
});

test("a changed or new profile is held to what its harness offers; an untouched one is not", () => {
  const values = untouched(loaded());
  values.profiles[1] = { ...values.profiles[1], reasoning: "high" };
  assert.deepEqual(validateProject(inspection(), values, catalog).map((e) => e.field), [`profile:${values.profiles[1].key}:harness`]);
});

test("changed defaults, strategy and profiles are what is saved", () => {
  const values = untouched(loaded());
  values.executionStrategy = "delegate_execution";
  values.worker = values.primary;
  values.prover = values.reviewer;
  values.profiles.push({ key: "p9", name: "Quick One", harness: "claude-code", model: "sonnet", reasoning: "low" });
  const built = projectChoices(inspection(), values, catalog);
  assert.deepEqual(wire(built.choices.roles), { primary: "strong", worker: "strong", reviewer: "strong", prover: "strong" });
  assert.equal(built.choices.executionStrategy, "delegate_execution");
  assert.deepEqual(wire(built.choices.profiles[2]), { id: "quick-one", harness: "claude-code", model: "sonnet", reasoning: "low", description: "Quick One" });
});

test("renaming a profile keeps the roles on it; removing one leaves them to be chosen again", () => {
  const renamed = untouched(loaded());
  renamed.profiles[0] = { ...renamed.profiles[0], name: "stronger" };
  assert.equal(projectChoices(inspection(), renamed, catalog).choices.roles.primary, "stronger");

  const removed = untouched(loaded());
  removed.profiles.splice(1, 1);
  const refused = projectChoices(inspection(), removed, catalog);
  assert.equal(refused.ok, false);
  assert.deepEqual(refused.errors.map((e) => e.field), ["worker"]);
  assert.equal(removed.worker, rowRef("e1"), "the choice is not changed unseen");
});

test("arguments with spaces survive an edit that leaves them alone", () => {
  const original = ["--filter", "Category=A B"];
  assert.deepEqual(argumentsOf("--filter Category=A B", original), original);
  assert.deepEqual(argumentsOf("--filter Category=C", original), ["--filter", "Category=C"]);
});

test("an existing check the product would not create is kept while untouched", () => {
  const config = { ...loaded(), verification: [{ id: "script", executable: "pwsh", arguments: ["-File", "check.ps1"] }] };
  const values = untouched(config);
  assert.equal(projectChoices(inspection(), values, catalog).ok, true);
  values.checks[0] = { ...values.checks[0], arguments: ["-Command", "x"] };
  assert.deepEqual(validateProject(inspection(), values, catalog).map((e) => e.field), ["check:c0:executable"]);
});

test("the turn limit is checked and what aw refuses lands beside its field", () => {
  const values = { ...untouched(loaded()), maxTurns: "99" };
  assert.deepEqual(validateProject(inspection(), values, catalog).map((e) => e.field), ["maxTurns"]);
  const placed = placeProblems(values, ["'maxTurns' must be a whole number.", "'executionStrategy' must be one of x, not 'y'.", "'profiles.strong.reasoning' is odd."]);
  assert.deepEqual(placed.errors.map((e) => e.field), ["maxTurns", "executionStrategy", "profile:e0:reasoning"]);
});

test("the configuration is loaded and replaced only through aw, naming what was edited", async () => {
  const { aw, calls, files } = client((args) => (args[1] === "config" ? { body: { ok: true, fingerprint: "abc", config: loaded() } } : { body: { ok: true, changed: true } }));
  const document = await aw.projectConfig("C:/proj");
  assert.equal(document.value.fingerprint, "abc");
  await aw.updateProject("C:/proj", "abc", { toolchain: "custom" });
  assert.deepEqual(calls, [["project", "config", "--workspace", "C:/proj"], ["project", "update", "--workspace", "C:/proj", "--request-file", "C:/state/requests/config-id1.json"]]);
  assert.deepEqual(JSON.parse(files.get("C:/state/requests/config-id1.json")), { expectedFingerprint: "abc", config: { toolchain: "custom" } });
});

test("a conflict and a refusal are told apart", async () => {
  const conflict = client(() => ({ code: 13, body: { ok: false, conflict: true, problems: ["It changed since it was loaded."] } }));
  const first = await conflict.aw.updateProject("C:/proj", "abc", {});
  assert.deepEqual([first.error.code, first.error.kind, first.error.message], ["config_conflict", KIND.stale, "It changed since it was loaded."]);

  const refused = client(() => ({ code: 2, body: { ok: false, conflict: false, problems: ["a", "b"] } }));
  const second = await refused.aw.updateProject("C:/proj", "abc", {});
  assert.deepEqual([second.error.code, second.error.message], ["update_refused", "a\nb"]);
  assert.equal((await refused.aw.projectConfig("C:/proj")).error.code, "config_unavailable");
});

test("a save says that tasks already created keep what they started with", () => {
  assert.match(savedText({ changed: false }), /Nothing changed/);
  assert.match(savedText({ changed: true }), /new tasks; tasks already created keep their own settings, roles and execution strategy.$/);
});

// ---- vocabulary ---------------------------------------------------------------------------------------------------------------------

test("the cockpit speaks of Primary, Worker, Reviewer and Prover only", () => {
  assert.deepEqual(Object.keys(ROLE_HELP), ROLES);
  const root = new URL("../", import.meta.url);
  const sources = ["main.js", "ui.js", "mod.json", ...["lib", "screens"].flatMap((dir) => readdirSync(new URL(`${dir}/`, root)).map((name) => `${dir}/${name}`))];
  for (const source of sources) assert.doesNotMatch(readFileSync(new URL(source, root), "utf8"), /\b(lead|implementer)s?\b/i, source);
});
