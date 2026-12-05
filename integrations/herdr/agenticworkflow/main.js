// AgenticWorkflow cockpit: a Herdr app mod.
//
// Only this file, ui.js and screens/ touch Herdr. This one owns navigation, inputs, timers and every Herdr call (spaces, tabs, agents); the project configuration and New Task
// screens are in screens/, and every decision about WHAT to show or send lives in lib/ (pure, unit-tested). The cockpit reaches AgenticWorkflow in exactly one way: short-lived
// `aw` commands (argument lists, never a shell string) that talk to the controller over its local IPC. It never reads SQLite or run files, never reproduces projection logic,
// never answers an agent's own permission prompt, and never approves anything on the person's behalf.

import { View, div } from "gpui-kit";
import { v_flex, h_flex, InputState, TextareaState, ScrollHandle } from "gpui-base";
import { exec, writeTextFile, readTextFile, appHome, home, run, notify, props, closeOverlay, spaces, panes, terminals, agents, focused, pickFolder, theme, nextCommand, checking } from "herdr";
import { randomUUID } from "crypto";

import { AwClient, explain, KIND } from "./lib/aw.js";
import { rowsOf, needsYou, detailOf, movedBackNotices, executionLine } from "./lib/model.js";
import { NOT_AUTHORITATIVE_TEXT, authorityNoticeOf, authorityTitleOf, blockedRecoveryOf, recordedOutcome, recoveryLine, recoveryNotice } from "./lib/finalization.js";
import { DEFAULT_TAB, HISTORY_PAGE, TABS, artifactsOf, actorLabel, assignmentOf, assuranceOf, attentionOf, diagnosticsOf, findingsOf, historyOf, historyWindow, implementationSummary, nowLineOf, placeOf, stamped, standingText, titleOf, whyOf } from "./lib/supervision.js";
import { decisionPanel, buildFromPanel, actionAvailability, recoveryPanel, bindingCards, blockedAgentNote, RESUME_HELP } from "./lib/controls.js";
import { fileSections } from "./lib/specification.js";
import { CONTEXT_PARTS, newContext, pageSections, readContextPage, readLabel, staleContext } from "./lib/task-context.js";
import { bindRequest, withDisplay } from "./lib/commands.js";
import { agentsOfTask, jumpCommand, renamePlan } from "./lib/agents.js";
import { newTaskContext, newTaskRequest, validateNewTask } from "./lib/forms.js";
import { placeProblems, projectChoices, savedText, validateProject } from "./lib/project-form.js";
import { catalogFrom, loadingCatalog } from "./lib/harness.js";
import { profileChoices, rolesOf } from "./lib/roles.js";
import { belongsTo, displayFor, listedFolder, placeFolder, projectOfSpace, projectRootOf, samePath, CONFIG_FILE } from "./lib/project.js";
import { nativeCard, startupHint, attachArgv } from "./lib/native.js";
import { Poller, PendingCommand } from "./lib/poll.js";
import { newNotifications, controllerNotice } from "./lib/notify.js";
import { displayPath, folderName, oneLine, roleLabel, shortId } from "./lib/text.js";
import { body, button, chip, heading, para, markdown, card, cardSection, choices, field, notice, pressable, row, toneColor, resetRegistry } from "./ui.js";
import { applyContext, createNewTaskForm, newTaskRows, newTaskValues } from "./screens/new-task.js";
import { trustRows } from "./screens/trust.js";
import { needsTrust } from "./lib/trust.js";
import { EDIT, INIT, adoptModels, createProjectForm, projectRows, projectValues } from "./screens/project.js";
import { COCKPIT_VERSION } from "./lib/version.js";
import { identityNotice, controllerVersionOf } from "./lib/identity.js";

const POLL_MS = 3000;
const NATIVE_MS = 6000;
const SPACE_WAIT_MS = 250;
const SPACE_WAIT_TRIES = 20;
const MOD_NAME = "agenticworkflow";

export default class Cockpit extends View {
  init(_props, cx) {
    this.cx = cx;
    this.screen = "list";
    // The project whose tasks are listed: the current space's, or the other folder that space points at when the person asks for it (`preferred`).
    this.scope = { resolving: true, project: null, workspace: null, configured: false };
    this.preferred = null;
    this.scoping = null;
    this.rows = [];
    // A specification recovery that needs the person and that no listed task carries.
    this.unlistedRecovery = null;
    // Objectives of the tasks seen so far, to name their tabs, and the folders any task ran in, offered by New Task.
    this.intents = new Map();
    this.recent = [];
    this.loaded = false;
    this.controllerError = null;
    this.controllerKind = null;
    this.taskId = null;
    this.task = null;
    this.described = null;
    this.nativeSince = 0;
    this.flash = null;
    this.seen = new Map();
    this.firstList = true;
    this.pending = new PendingCommand();
    this.newForm = null;
    this.projectForm = null;
    // The review of a project's commands that is on screen.
    this.trust = null;
    // The open task's project profiles, and the role whose profile is being changed.
    this.taskProfiles = null;
    this.profilePicker = null;
    // The files of the WHAT the person opened to read: {gateId, sections}, sections null while they are being read.
    this.specification = null;
    // What has been read of the task context the person opened (lib/task-context.js).
    this.taskContext = null;
    // Which of Current / Work / History is shown, how much history, and whether the full task text and the technical details are open.
    this.tab = DEFAULT_TAB;
    this.historyShown = HISTORY_PAGE;
    this.fullTask = false;
    this.diagnostics = false;
    this.catalog = loadingCatalog();
    this.scroll = ScrollHandle.new();
    // The inputs on screen by field key, and the fields of each row of the scroll area: where a failed submit takes the person.
    this.focusables = new Map();
    this.rowFields = [];
    // Task tabs and panes this copy has seen named, so a name the person clears stays cleared.
    this.named = new Set();
    this.gateInputKey = null;
    this.answerInput = TextareaState.new({ placeholder: "Your answer", rows: 4 });
    this.feedbackInput = TextareaState.new({ placeholder: "What should change?", rows: 4 });
    this.awPath = "aw";
    this.client = null;
    this.identity = null;
    // `herdr-app check` loads the view only: no program is started and nothing is written.
    if (checking()) return;

    cx.spawn(async (cx) => {
      await this.configure();
      // Opened to start a task, or the person asked for one before the settings were read.
      if (props()?.start === "new") this.openNew(cx);
      else if (this.screen === "new") {
        this.loadRecentProjects(cx);
        this.resolveSpaceProject(cx);
      }
      this.bindProject(cx);
      cx.notify();
    });
    cx.timer.every(POLL_MS, (cx) => {
      cx.spawn(async (cx) => {
        await this.poll(cx);
        cx.notify();
      });
    });
    cx.spawn(async (cx) => {
      for (;;) {
        const command = await nextCommand();
        if (command === "refresh") this.runRefresh();
        if (command === "new-task") this.openNew(cx);
        cx.notify();
      }
    });
  }

  // ---- wiring --------------------------------------------------------------------------------------------------------------------

  async configure() {
    const appDir = appHome();
    let awPath = "aw";
    let config = null;
    try {
      const text = await readTextFile(`${appDir}/agenticworkflow/config.json`);
      config = text ? JSON.parse(text) : null;
      if (config && typeof config.aw === "string" && config.aw.trim()) awPath = config.aw.trim();
    } catch {
      // No (or unreadable) install config: `aw` is looked up on PATH.
    }
    this.awPath = awPath;
    this.client = new AwClient({
      exec,
      writeFile: (path, text) => writeTextFile(path, text, null),
      awPath,
      requestDir: `${appDir}/agenticworkflow/requests`,
      newId: () => randomUUID(),
    });
    this.poller = new Poller({
      fetchList: () => this.listProjectTasks(),
      fetchTask: (id) => this.client.readTask(id),
      onChange: (change) => this.applyChange(change),
    });
    if (this.taskId) this.poller.openTask(this.taskId);
    // The acceptance driver is a development file that a release does not contain; it is loaded only when the install settings ask for it.
    if (config?.driver === true) {
      try {
        const { startDriver } = await import("./driver.js");
        startDriver(this, this.cx, { home: appDir, readTextFile, writeTextFile });
      } catch {
        // No driver in this copy: nothing to start.
      }
    }
    this.checkIdentity();
  }

  /** Compares the version this cockpit was installed with to the one the controller reports, once, and remembers a notice if they differ. */
  async checkIdentity() {
    if (!COCKPIT_VERSION || !this.client) return;
    const res = await this.client.health();
    this.identity = res.ok ? identityNotice(COCKPIT_VERSION, controllerVersionOf(res.value)) : null;
    this.cx.notify();
  }

  async poll(cx) {
    if (!this.poller) return;
    await this.poller.tick();
    this.nameTaskTabs();
    if (this.screen === "task" && this.task && Date.now() - this.nativeSince > NATIVE_MS) await this.refreshNative();
  }

  async refreshNow() {
    if (!this.poller) return;
    this.poller.invalidate();
    await this.poller.tick();
    if (this.screen === "task") await this.refreshNative();
  }

  async refreshNative() {
    this.nativeSince = Date.now();
    if (!this.taskId) return;
    const live = this.task?.operational?.liveness === "live";
    if (!live) {
      this.described = null;
      return;
    }
    const res = await this.client.describeNativeSession(this.taskId);
    this.described = res.ok ? res.value : { available: false, reason: explain(res.error) };
  }

  applyChange(change) {
    if (change.error) {
      this.controllerError = change.error;
      this.notifyController(change.error);
    }
    if (change.recovered) {
      this.controllerError = null;
      this.notifyController(null);
    }
    if (change.list) {
      this.loaded = true;
      this.controllerError = null;
      for (const t of change.list) if (t.intent) this.intents.set(t.taskId, t.intent);
      this.rows = rowsOf(change.list, change.unlistedRecovery);
      this.unlistedRecovery = change.unlistedRecovery ?? null;
      for (const n of newNotifications(this.seen, change.list, this.firstList)) notify({ title: n.title, body: n.body, level: n.level });
      this.firstList = false;
    }
    if (change.task) {
      this.task = change.task;
      this.syncGateInputs();
    }
  }

  notifyController(error) {
    const n = controllerNotice(this.controllerKind, error);
    if (!n) return;
    this.controllerKind = n.kind;
    notify({ title: n.title, body: n.body, level: n.level });
  }

  /** The answer/feedback boxes belong to one gate; a different gate (or none) starts them empty so text never carries over to another decision. */
  syncGateInputs() {
    const key = this.task?.pendingRequest?.gateId ?? null;
    if (key === this.gateInputKey) return;
    this.gateInputKey = key;
    this.answerInput.set_value("");
    this.feedbackInput.set_value("");
  }

  say(tone, text) {
    this.flash = { tone, text };
  }

  // ---- the listed project --------------------------------------------------------------------------------------------------------

  /** Takes the project of the space the person is in as the one whose tasks are listed. Only opening the cockpit or pressing one of its own controls re-binds it. */
  bindProject(cx) {
    const space = this.currentSpace();
    const token = (this.binding = {});
    this.scoping = (async () => {
      const project = await this.projectOf(space);
      const workspace = listedFolder(project, this.preferred);
      const configured = workspace ? (await this.probeFolder(workspace)).config : false;
      if (token !== this.binding) return;
      const moved = this.scope.resolving || !(workspace === this.scope.workspace || samePath(workspace, this.scope.workspace));
      this.scope = { resolving: false, project, workspace, configured };
      if (moved) {
        // Nothing of another project stays on screen, and a read already under way for it is dropped.
        this.rows = [];
        this.unlistedRecovery = null;
        this.loaded = false;
        this.firstList = true;
        this.poller?.invalidate();
      }
    })();
    cx.spawn(async (cx) => {
      await this.scoping;
      cx.notify();
      await this.refreshNow();
      cx.notify();
    });
  }

  /** The tasks of the listed project and no other. With no project there is nothing to list, and only the controller's health is asked. */
  async listProjectTasks() {
    await this.scoping;
    const { workspace } = this.scope;
    if (workspace) return this.client.listTasks(100, workspace);
    const health = await this.client.health();
    return health.ok ? { ok: true, value: { tasks: [] } } : health;
  }

  /** The folders tasks have run in, anywhere: places New Task offers to go to, never a list of their tasks. */
  loadRecentProjects(cx) {
    if (!this.client) return;
    cx.spawn(async (cx) => {
      const res = await this.client.listTasks(100);
      if (res.ok) this.recent = [...new Set((res.value?.tasks ?? []).map((t) => t.workspace).filter(Boolean))];
      cx.notify();
    });
  }

  // ---- navigation ----------------------------------------------------------------------------------------------------------------

  openTask(cx, id) {
    this.screen = "task";
    this.taskId = id;
    this.task = null;
    this.described = null;
    this.taskProfiles = null;
    this.profilePicker = null;
    this.specification = null;
    this.taskContext = null;
    this.resetTaskView();
    this.taskOpenedAt = Date.now();
    this.flash = null;
    this.gateInputKey = null;
    this.scroll.scroll_to_item(0);
    this.poller?.openTask(id);
    cx.spawn(async (cx) => {
      await this.refreshNow();
      cx.notify();
    });
  }

  toList(cx) {
    this.screen = "list";
    this.taskId = null;
    this.task = null;
    this.specification = null;
    this.taskContext = null;
    this.resetTaskView();
    this.poller?.closeTask();
    this.flash = null;
    this.scroll.scroll_to_item(0);
    this.bindProject(cx);
    cx.notify();
  }

  /** A task opens on Current, with a short history and nothing technical showing. */
  resetTaskView() {
    this.tab = DEFAULT_TAB;
    this.historyShown = HISTORY_PAGE;
    this.fullTask = false;
    this.diagnostics = false;
  }

  recentProjects() {
    return this.recent;
  }

  /** Over other work, the cockpit gets out of the way of what it just showed. */
  leaveOverlay() {
    if (props()?.overlay) closeOverlay(props().overlay);
  }

  // ---- commands ------------------------------------------------------------------------------------------------------------------

  /**
   * Runs a decision built from the task as currently shown. One at a time; the view is re-read from the controller afterwards, whatever happened. When the person is in the task's
   * project space, the request also says to show the agents there.
   */
  perform(cx, label, build, done = `${label}: recorded.`) {
    if (!this.client || this.pending.active) return;
    const built = build(this.task);
    if (!built.ok) {
      this.say("attention", built.reason);
      cx.notify();
      return;
    }
    const workspace = this.task?.operational?.project?.workspace;
    const space = this.currentSpace();
    this.say("muted", `${label}…`);
    cx.notify();
    cx.spawn(async (cx) => {
      await this.pending.run(
        label,
        async () => {
          const display = workspace ? displayFor(await this.projectOf(space), workspace) : null;
          const res = await this.client.send(withDisplay(built.request, display));
          if (res.ok) {
            const outcome = recordedOutcome(done, res.value);
            this.say(outcome.tone, outcome.text);
          } else this.say(res.error.kind === KIND.stale ? "attention" : "blocked", explain(res.error));
        },
        async () => {
          await this.refreshNow();
          cx.notify();
        },
      );
      cx.notify();
    });
  }

  /** Opens the session of a task whose agents are not shown (`aw attach`) in a tab of its own, in the project's space when there is one. */
  openSession(cx) {
    const taskId = this.taskId;
    const workspace = this.task?.operational?.project?.workspace;
    cx.spawn(async (cx) => {
      try {
        const argv = attachArgv(this.awPath, taskId);
        const name = `agent ${shortId(taskId)}`;
        const existing = spaces().flatMap((s) => s.tabs).find((t) => t.named && t.name === name);
        if (existing) run("tab.select", { id: existing.id });
        else {
          const own = (await this.localProjects()).find((p) => belongsTo(p, workspace));
          run("tab.new", own ? { name, argv, space: own.space.id } : { name, argv });
        }
        this.say("muted", "The agent's session is open in its own tab. Answer anything it asks there.");
        this.leaveOverlay();
      } catch (e) {
        this.say("blocked", `The session could not be opened: ${String(e?.message ?? e)}`);
      }
      cx.notify();
    });
  }

  // ---- spaces and agents -----------------------------------------------------------------------------------------------------------

  /** The space the person is in, or null. */
  currentSpace() {
    const at = focused();
    return at ? (spaces().find((s) => s.id === at.space) ?? null) : null;
  }

  /** Whether a folder holds a configuration or a repository, read through Herdr (no program is run). */
  async probeFolder(folder) {
    const base = folder.replace(/[\\/]+$/, "");
    const exists = async (name) => {
      try {
        return (await readTextFile(`${base}/${name}`)) != null;
      } catch {
        return false;
      }
    };
    // A repository's `.git` is a folder holding HEAD, or (in a worktree) a file.
    const config = await exists(CONFIG_FILE);
    return { config, repository: (await exists(".git/HEAD")) || (await exists(".git")) };
  }

  get folders() {
    return { home: home(), probe: (folder) => this.probeFolder(folder) };
  }

  projectOf(space) {
    return projectOfSpace(space, panes(), this.folders);
  }

  async localProjects() {
    return Promise.all(spaces().filter((s) => !s.machine).map((s) => this.projectOf(s)));
  }

  /** Names new task tabs and agent panes after their task and role. */
  nameTaskTabs() {
    if (!this.loaded) return;
    const plan = renamePlan({ terminals: terminals(), spaces: spaces(), panes: panes(), intentOf: (id) => this.intents.get(id) ?? null, done: this.named });
    for (const key of plan.seen) this.named.add(key);
    for (const change of plan.renames) {
      try {
        run(change.command, change.args);
        for (const key of change.keys) this.named.add(key);
      } catch {
        // The layout is not available right now: the next poll tries again.
      }
    }
  }

  jumpTo(cx, agent) {
    try {
      const target = jumpCommand(agent, agents());
      run(target.command, target.args);
      this.leaveOverlay();
    } catch (e) {
      this.say("blocked", `That agent could not be shown: ${String(e?.message ?? e)}`);
      cx.notify();
    }
  }

  // ---- forms -----------------------------------------------------------------------------------------------------------------------

  /** A text input whose field is checked when the person leaves it and re-checked as they type. */
  input(form, key, options, State = InputState) {
    const state = State.new(options);
    state.on("blur", (_event, cx) => {
      form.touch(key);
      cx.notify();
    });
    state.on("change", (_event, cx) => {
      form.edited(key);
      cx.notify();
    });
    return state;
  }

  textarea(form, key, options) {
    return this.input(form, key, options, TextareaState);
  }

  /** `field`, remembered under its key so a failed submit can put the keyboard there. */
  field(input, key, label, options = {}) {
    this.focusables.set(key, input);
    return field(label, input, { ...options, key });
  }

  /** Takes the person to a field: scrolls its row into view and puts the keyboard there. */
  reveal(key) {
    const at = this.rowFields.findIndex((fields) => fields.includes(key));
    if (at >= 0) this.scroll.scroll_to_item(at);
    this.focusables.get(key)?.focus();
  }

  /** Opens one selector of a form (closing any other), with an empty filter. */
  toggleSelector(form, id) {
    form.open = form.open === id ? null : id;
    form.filter.set_value("");
    this.cx.notify();
  }

  // ---- New Task ------------------------------------------------------------------------------------------------------------------

  openNew(cx) {
    this.screen = "new";
    this.flash = null;
    this.newForm = createNewTaskForm(this);
    this.scroll.scroll_to_item(0);
    this.loadRecentProjects(cx);
    this.resolveSpaceProject(cx);
  }

  /** Back to the New Task form as it was left. `reload` reads the project's configuration again, taking its defaults anew and keeping what was typed. */
  returnToNew(cx, { reload = false } = {}) {
    const f = this.newForm;
    if (!f) return this.openNew(cx);
    this.screen = "new";
    this.flash = null;
    this.scroll.scroll_to_item(0);
    if (reload && f.workspace) this.useProject(cx, f.workspace);
    else cx.notify();
  }

  /** The list's way to set a project up: New Task reads the folder, then the setup form opens. */
  setUp(cx) {
    this.openNew(cx);
    this.newForm.setUp = true;
  }

  /** The project of the space the person is in: the default, never typed. */
  resolveSpaceProject(cx) {
    const f = this.newForm;
    const space = this.currentSpace();
    f.resolving = true;
    f.away = null;
    cx.notify();
    // Until the settings are read there is nothing to ask; init() comes back to this.
    if (!this.client) return;
    cx.spawn(async (cx) => {
      const project = await this.projectOf(space);
      if (f !== this.newForm) return;
      f.resolving = false;
      f.project = project;
      if (project.root) this.useProject(cx, listedFolder(project, this.preferred));
      else {
        f.workspace = null;
        f.ctx = null;
      }
      cx.notify();
    });
  }

  /** Takes a folder of the current space as the task's project and reads its configuration. */
  useProject(cx, workspace) {
    const f = this.newForm;
    f.workspace = workspace;
    f.away = null;
    f.ctx = null;
    f.checking = true;
    cx.notify();
    cx.spawn(async (cx) => {
      const res = await this.client.inspectProject(workspace);
      if (f !== this.newForm || f.workspace !== workspace) return;
      f.checking = false;
      if (!res.ok) this.say("blocked", explain(res.error));
      else {
        f.inspection = res.value;
        applyContext(f, newTaskContext(res.value));
        if (f.setUp && f.ctx.state === "needs_init" && this.screen === "new") this.openInit(cx);
        f.setUp = false;
      }
      cx.notify();
    });
  }

  chooseFolder(cx) {
    cx.spawn(async (cx) => {
      try {
        const picked = await pickFolder({ prompt: "Choose the project folder" });
        // Cancelled: everything stays as it was.
        if (picked) await this.useFolder(cx, picked);
      } catch (e) {
        this.say("blocked", `The folder picker could not be used: ${String(e?.message ?? e)}`);
        cx.notify();
      }
    });
  }

  /** A folder the person named: used here when it is this space's project, otherwise offered in its own space. */
  async useFolder(cx, folder) {
    const f = this.newForm;
    const root = await projectRootOf(folder, this.folders);
    const current = await this.projectOf(this.currentSpace());
    const others = await this.localProjects();
    if (f !== this.newForm) return;
    if (samePath(root, home())) {
      this.say("attention", "Choose a project folder, not your home folder.");
    } else {
      this.flash = null;
      f.resolving = false;
      f.project = current;
      const placement = placeFolder(current, others, root);
      if (placement.kind === "here") this.useProject(cx, root);
      else f.away = placement;
    }
    cx.notify();
  }

  switchToSpace(cx, space) {
    try {
      const cockpit = panes().find((p) => p.mod === MOD_NAME && space.tabs.some((t) => t.id === p.tab));
      run("space.select", { id: space.id });
      if (cockpit) run("tab.select", { id: cockpit.tab });
      else this.openCockpitIn(space.id);
      // This copy stays what it was: the project of the space it was opened in.
      this.newForm.away = null;
      this.say("muted", `Continue in the space '${space.name}'.`);
      this.leaveOverlay();
    } catch (e) {
      this.say("blocked", `The space could not be shown: ${String(e?.message ?? e)}`);
    }
    cx.notify();
  }

  openCockpitIn(space) {
    run("tab.new", { space, name: "AgenticWorkflow", mod: MOD_NAME, props: { start: "new" } });
  }

  /** Creates a space for a folder, only ever on the person's explicit button, and opens the cockpit there. */
  openSpaceFor(cx, folder) {
    const f = this.newForm;
    if (f.creatingSpace) return;
    const before = new Set(spaces().map((s) => s.id));
    try {
      run("space.new", { folder, machine: "" });
    } catch (e) {
      this.say("blocked", `The space could not be created: ${String(e?.message ?? e)}`);
      cx.notify();
      return;
    }
    f.creatingSpace = true;
    cx.notify();
    cx.spawn(async (cx) => {
      let created = null;
      for (let i = 0; i < SPACE_WAIT_TRIES && !created; i++) {
        await new Promise((resolve) => cx.timer.after(SPACE_WAIT_MS, () => resolve()));
        created = spaces().find((s) => !before.has(s.id) && !s.machine && samePath(s.folder, folder)) ?? null;
      }
      f.creatingSpace = false;
      f.away = null;
      try {
        if (created) {
          this.openCockpitIn(created.id);
          this.say("muted", `Continue in the new space '${created.name}'.`);
        } else this.say("attention", `A space was asked for ${displayPath(folder)}. Open AgenticWorkflow there from the command palette.`);
      } catch (e) {
        this.say("attention", `The space was created, but the cockpit could not be opened in it: ${String(e?.message ?? e)}`);
      }
      cx.notify();
    });
  }

  startTask(cx) {
    const f = this.newForm;
    if (!f.ctx?.ready || this.pending.active) return;
    const values = newTaskValues(f);
    const checked = f.state.submit(validateNewTask(f.ctx, values));
    if (!checked.ok) {
      this.reveal(checked.first);
      cx.notify();
      return;
    }
    const built = newTaskRequest(f.ctx, values);
    if (!built.ok) {
      this.say("attention", built.reason);
      cx.notify();
      return;
    }
    const space = this.currentSpace();
    this.say("muted", "Starting the task…");
    cx.notify();
    cx.spawn(async (cx) => {
      await this.pending.run(
        "start",
        async () => {
          // Checked at the moment of starting: a task is never started from another project's space.
          const display = displayFor(await this.projectOf(space), f.workspace);
          if (!display) {
            this.say("attention", "This is not the task's project space, so nothing was started. Check the project above.");
            return;
          }
          const res = await this.client.send(withDisplay(built.request, display));
          if (!res.ok) {
            this.say("blocked", `The task was not started. ${explain(res.error)}`);
            // The commands changed or their trust was withdrawn since the folder was read: show where they stand now, keeping every choice.
            if (res.error.code === "commands_not_trusted") await this.refreshCommands(f);
            return;
          }
          const id = res.value?.task?.taskId;
          // The list follows the task, which may be for the space's other folder.
          this.preferred = f.workspace;
          if (id) {
            this.openTask(cx, id);
            this.bindProject(cx);
          } else this.toList(cx);
        },
        async () => {
          await this.refreshNow();
          cx.notify();
        },
      );
      cx.notify();
    });
  }

  // ---- project commands ----------------------------------------------------------------------------------------------------------

  /** Reads where the New Task form's project commands stand, changing nothing else of the form. */
  async refreshCommands(f) {
    const res = await this.client.inspectProject(f.workspace);
    if (res.ok && f.ctx?.ready) f.ctx = { ...f.ctx, commands: res.value.commands ?? null };
  }

  /**
   * Shows what a project's commands are, for the person to trust or not. Opening it trusts nothing.
   * @param from where it returns to: "new", "project" or "list"
   * @param reload the project's configuration was just written, so the New Task form reads it again
   */
  openTrust(cx, workspace, from, { reload = false } = {}) {
    if (!this.client) return;
    const review = (this.trust = { workspace, from, reload, commands: null });
    this.screen = "trust";
    this.flash = null;
    this.scroll.scroll_to_item(0);
    cx.notify();
    this.readTrust(cx, review);
  }

  readTrust(cx, review) {
    cx.spawn(async (cx) => {
      const res = await this.client.inspectProject(review.workspace);
      if (review !== this.trust || this.screen !== "trust") return;
      if (res.ok && res.value.commands) review.commands = res.value.commands;
      else {
        this.leaveTrust(cx);
        this.say("blocked", res.ok ? "The project's configuration cannot be read, so there is nothing to review." : explain(res.error));
      }
      cx.notify();
    });
  }

  /** Records the person's trust in exactly what the review shows. */
  confirmTrust(cx) {
    const review = this.trust;
    if (!review?.commands || this.pending.active) return;
    this.say("muted", "Recording your trust…");
    cx.notify();
    cx.spawn(async (cx) => {
      await this.pending.run(
        "trust",
        async () => {
          const res = await this.client.trustCommands(review.workspace, review.commands.fingerprint);
          // The person went elsewhere meanwhile: what they confirmed is recorded or not, and nothing else moves.
          if (review !== this.trust || this.screen !== "trust") return;
          if (res.ok) {
            this.leaveTrust(cx, res.value.commands);
            this.say("good", "The project's commands are trusted on this machine.");
          } else if (res.error.code === "commands_changed") {
            review.commands = null;
            this.say("attention", res.error.message);
            this.readTrust(cx, review);
          } else this.say("blocked", `Nothing was trusted. ${explain(res.error)}`);
        },
        async () => {},
      );
      cx.notify();
    });
  }

  /** Back to where the review was opened from. `commands` is where they stand after a decision. */
  leaveTrust(cx, commands = null) {
    const review = this.trust;
    if (!review) return;
    this.trust = null;
    this.flash = null;
    if (review.from === "project" && this.projectForm) {
      if (commands) this.projectForm.inspection = { ...this.projectForm.inspection, commands };
      this.screen = "project";
      this.scroll.scroll_to_item(0);
    } else if (review.from === "new" && this.newForm) {
      if (commands && this.newForm.ctx?.ready) this.newForm.ctx = { ...this.newForm.ctx, commands };
      this.returnToNew(cx, { reload: review.reload });
    } else this.toList(cx);
    cx.notify();
  }

  // ---- project configuration -----------------------------------------------------------------------------------------------------

  /** Opens the setup form for the New Task form's project, which is this space's. */
  openInit(cx) {
    const f = this.newForm;
    if (!f?.inspection || !f.project?.space) return;
    this.showProjectForm(cx, createProjectForm(this, { mode: INIT, workspace: f.inspection.workspace, spaceId: f.project.space.id, inspection: f.inspection, from: "new" }));
  }

  /**
   * Loads a project's configuration through `aw` and opens it for editing. Also what Reload does.
   * @param from where Save and Cancel return to: "new" or "list"
   */
  openConfig(cx, workspace, from = this.screen === "new" ? "new" : "list") {
    if (!this.client) return;
    const token = (this.configOpening = {});
    const space = this.currentSpace();
    this.screen = "project";
    this.projectForm = null;
    this.flash = null;
    this.scroll.scroll_to_item(0);
    cx.notify();
    cx.spawn(async (cx) => {
      const [inspected, loaded] = await Promise.all([this.client.inspectProject(workspace), this.client.projectConfig(workspace)]);
      // The person went elsewhere, or asked again, while it was loading.
      if (token !== this.configOpening || this.screen !== "project") return;
      const failed = [loaded, inspected].find((r) => !r.ok);
      if (failed) {
        this.leaveProjectForm(cx, from);
        this.say("blocked", `The configuration could not be loaded.\n${explain(failed.error)}`);
      } else {
        this.showProjectForm(cx, createProjectForm(this, { mode: EDIT, workspace, spaceId: space?.id, inspection: inspected.value, document: loaded.value, from }));
      }
      cx.notify();
    });
  }

  showProjectForm(cx, form) {
    this.projectForm = form;
    this.screen = "project";
    this.flash = null;
    this.scroll.scroll_to_item(0);
    this.loadCatalog(cx);
  }

  leaveProjectForm(cx, from = this.projectForm?.from) {
    this.projectForm = null;
    if (from === "new") this.returnToNew(cx);
    else this.toList(cx);
  }

  loadCatalog(cx) {
    this.catalog = loadingCatalog();
    cx.notify();
    cx.spawn(async (cx) => {
      this.catalog = catalogFrom(await this.client.harnesses(), explain);
      if (this.projectForm) adoptModels(this.projectForm, this.catalog);
      cx.notify();
    });
  }

  /** Creates or saves the project's configuration from the form, through `aw`. Only ever from the project's own space. */
  submitProject(cx) {
    const f = this.projectForm;
    if (!f || this.pending.active) return;
    const values = projectValues(f);
    const checked = f.state.submit(validateProject(f.inspection, values, this.catalog));
    if (!checked.ok) {
      this.flash = null;
      this.reveal(checked.first);
      cx.notify();
      return;
    }
    const built = projectChoices(f.inspection, values, this.catalog);
    if (!built.ok) return;
    const editing = f.mode === EDIT;
    const space = this.currentSpace();
    this.say("muted", editing ? "Saving the project configuration…" : "Creating the project configuration…");
    cx.notify();
    cx.spawn(async (cx) => {
      await this.pending.run(
        f.mode,
        async () => {
          if (space?.id !== f.spaceId) {
            this.say("attention", "You are in another space than this project's, so nothing was written. Go back to its space, or cancel.");
            return;
          }
          const res = editing ? await this.client.updateProject(f.workspace, f.document.fingerprint, built.choices) : await this.client.initProject(f.workspace, built.choices);
          if (!res.ok) {
            this.refuseProject(f, values, res.error);
            return;
          }
          const written = editing ? savedText(res.value) : "The project is set up.";
          const inspected = await this.client.inspectProject(f.workspace);
          this.projectForm = null;
          // Writing a configuration trusts nothing. Commands that need it are offered for review at once; the person decides there.
          if (inspected.ok && needsTrust(inspected.value.commands)) {
            this.openTrust(cx, f.workspace, f.from, { reload: true });
            this.say("attention", `${written} Its commands are not trusted on this machine: nothing of them runs unless you trust them.`);
            return;
          }
          if (f.from === "new") this.returnToNew(cx, { reload: true });
          else this.toList(cx);
          this.say("good", written);
        },
        async () => {},
      );
      cx.notify();
    });
  }

  /** What `aw` refused goes beside its field; a conflict keeps the form as typed and offers to reload; anything else is said above the form. */
  refuseProject(f, values, error) {
    const nothing = f.mode === EDIT ? "Nothing was saved." : "Nothing was created.";
    if (error.code === "config_conflict") {
      f.conflict = error.message;
      this.say("attention", `The configuration changed since you opened it. ${nothing}`);
      return;
    }
    if (error.code !== "init_refused" && error.code !== "update_refused") {
      this.say("blocked", `${nothing} ${explain(error)}`);
      return;
    }
    const placed = placeProblems(values, error.message.split("\n").filter(Boolean));
    f.state.refuse(placed.errors);
    this.say("blocked", [nothing, ...(placed.general.length ? placed.general : ["See the marked fields."])].join("\n"));
    if (placed.errors.length) this.reveal(placed.errors[0].field);
  }

  // ---- render --------------------------------------------------------------------------------------------------------------------

  render() {
    resetRegistry();
    const t = theme();
    return v_flex()
      .id("aw-cockpit")
      .size_full()
      .bg(t.background)
      .text_color(t.foreground)
      .child(this.renderBar(t))
      .child(this.renderBody(t));
  }

  renderBar(t) {
    const cx = this.cx;
    const needs = needsYou(this.rows, this.unlistedRecovery);
    return h_flex()
      .w_full()
      .h(44)
      .px(14)
      .gap(10)
      .items_center()
      .flex_none()
      .border_b_1()
      .border_color(t.border)
      .child(div().text_size(14).font_semibold().child("AgenticWorkflow"))
      .child(this.controllerError ? chip(this.controllerError.kind === KIND.exeNotFound ? "aw not found" : "controller problem", "blocked") : this.loaded ? chip("controller ready", "good") : chip("connecting…", "muted"))
      .when(needs > 0, (el) => el.child(chip(`${needs} need${needs === 1 ? "s" : ""} you`, "attention")))
      .child(div().flex_1())
      .child(button("bar-tasks", "Tasks", { onClick: () => this.cx && this.toList(this.cx) }))
      .child(button("bar-new", "New task", { style: "primary", onClick: () => this.cx && this.openNew(this.cx) }))
      .child(button("bar-refresh", "Refresh", { onClick: () => this.cx && this.runRefresh() }))
      .when(Boolean(props()?.overlay), (el) => el.child(button("bar-close", "Close", { onClick: () => closeOverlay(props().overlay) })));
  }

  /** Reads everything again, taking the project of the space the person is in; on the setup form that includes what the installed harnesses offer. */
  runRefresh() {
    this.taskProfiles = null;
    this.bindProject(this.cx);
    if (this.screen === "project" && this.projectForm) this.loadCatalog(this.cx);
  }

  renderBody(t) {
    this.theme = t;
    this.focusables.clear();
    const rows =
      this.controllerError && !this.loaded ? [row(this.renderControllerError(t))]
      : this.screen === "task" ? [row(this.renderTask(t))]
      : this.screen === "new" ? newTaskRows(this)
      : this.screen === "project" ? (this.projectForm ? projectRows(this) : [row(para("Loading the project configuration…", { dim: true }))])
      : this.screen === "trust" && this.trust ? trustRows(this)
      : [row(this.renderList(t))];
    this.rowFields = rows.map((r) => r.fields);

    // Messages about the last action stay in view above the scroll area; what is wrong with a field is said beside the field.
    const notices = v_flex()
      .w_full()
      .flex_none()
      .px(16)
      .gap(8)
      .when(Boolean(this.identity), (el) => el.child(div().pt(10).child(notice(this.identity.text, "attention"))))
      .when(Boolean(this.flash), (el) => el.child(div().pt(10).child(notice(this.flash.text, this.flash.tone))));
    // Every row is a direct child of the scroll area, which is what lets a failed submit scroll to one.
    const body = v_flex()
      .id("aw-body")
      .flex_1()
      .min_h(0)
      .w_full()
      .p(16)
      .gap(10)
      .overflow_y_scrollbar()
      .track_scroll(this.scroll)
      .children(rows.map((r) => v_flex().w_full().flex_none().child(r.element)));
    return v_flex().flex_1().min_h(0).w_full().child(notices).child(body);
  }

  renderControllerError(t) {
    return card("ctl-error", {
      tone: "blocked",
      title: "AgenticWorkflow is not available",
      children: [para(explain(this.controllerError)), button("ctl-retry", "Try again", { onClick: () => this.runRefresh() })],
    });
  }

  // ---- list ----------------------------------------------------------------------------------------------------------------------

  renderList(t) {
    const out = v_flex().w_full().gap(10).child(this.renderProject());
    if (this.controllerError) out.child(notice(explain(this.controllerError), "blocked"));
    const { workspace } = this.scope;
    // Without a project there is no list: another project's tasks never stand in.
    if (!workspace) return out;
    if (!this.loaded) return out.child(para("Reading this project's tasks…", { dim: true }));
    if (this.unlistedRecovery) out.child(this.renderUnlistedRecovery(this.unlistedRecovery));
    if (this.rows.length === 0) return out.child(para(`No tasks in ${folderName(workspace)} yet.`, { dim: true }));
    return out.child(this.renderRows(t));
  }

  /** The project whose tasks are listed, with what can be done with it. */
  renderProject() {
    const { resolving, project, workspace, configured } = this.scope;
    if (resolving) return card("scope", { title: "Project", children: [para("Looking at this space…", { dim: true })] });
    if (!workspace) {
      const choose = button("scope-choose", "Choose a project folder…", { onClick: () => { this.openNew(this.cx); this.chooseFolder(this.cx); } });
      return card("scope", { tone: "attention", title: "No project here", children: [para(project?.reason ?? "This space has no project."), para("Tasks are listed per project: open the cockpit in a project's space, or choose a folder.", { dim: true, size: 11.5 }), h_flex().child(choose)] });
    }
    const actions = h_flex().gap(6).flex_wrap();
    if (configured) {
      actions.child(button("scope-new", "New task", { style: "primary", onClick: () => this.openNew(this.cx) }));
      actions.child(button("scope-config", "Edit project configuration", { onClick: () => this.openConfig(this.cx, workspace, "list") }));
    } else {
      actions.child(button("scope-init", "Set up AgenticWorkflow", { style: "primary", onClick: () => this.setUp(this.cx) }));
    }
    const other = [project.root, project.alternative].find((p) => p && !samePath(p, workspace));
    if (other) actions.child(button("scope-other", `Show ${folderName(other)} (${displayPath(other)})`, { onClick: () => { this.preferred = other; this.bindProject(this.cx); this.cx.notify(); } }));
    return card("scope", { title: `Project: ${folderName(workspace)}`, children: [para(displayPath(workspace), { dim: true, size: 11.5 }), actions] });
  }

  /** A recovery no listed task carries: said once for the project, with the owning task a press away when the record names one. */
  renderUnlistedRecovery(recovery) {
    const kids = [para(recoveryLine(recovery)), para(NOT_AUTHORITATIVE_TEXT), para(`Owner: ${recovery.owner}`, { dim: true, size: 11.5 })];
    if (recovery.owner !== "unknown") kids.push(h_flex().child(button("recovery-owner", "Open the owning task", { onClick: () => this.openTask(this.cx, recovery.owner) })));
    return card("unlisted-recovery", { tone: "attention", title: "Needs you — specification recovery", children: kids });
  }

  renderRows(t) {
    return v_flex().w_full().gap(8).children(this.rows.map((r) => this.renderRow(t, r)));
  }

  renderRow(t, r) {
    const color = toneColor(t, r.tone);
    return pressable(`row-${r.id}`, () => this.openTask(this.cx, r.id))
      .w_full()
      .items_stretch()
      .gap(10)
      .p(10)
      .rounded(9)
      .border_color(r.tone === "attention" ? t.blocked : t.border)
      .bg(t.surface)
      .hover((s) => s.bg(t.hover))
      .child(div().w(4).rounded(2).bg(color).flex_none())
      .child(
        v_flex()
          .flex_1()
          .min_w(0)
          .gap(3)
          .child(div().text_size(13.5).font_medium().truncate().child(r.intent))
          .child(div().text_size(11.5).text_color(t.dim).truncate().child([r.project, r.agents].filter(Boolean).join("   ")))
          .when(Boolean(r.blocked), (el) => el.child(div().text_size(11.5).text_color(t.blocked).truncate().child(r.blocked)))
          .when(Boolean(r.recovery), (el) => el.child(div().text_size(11.5).text_color(t.blocked).truncate().child(r.recovery))),
      )
      .child(
        v_flex()
          .gap(4)
          .items_end()
          .flex_none()
          .child(h_flex().gap(6).when(Boolean(r.pending), (el) => el.child(chip(r.pending, "attention"))).child(chip(r.status, r.tone)).when(Boolean(r.stage), (el) => el.child(chip(r.stage, "muted"))))
          .child(div().text_size(11).text_color(t.dim).child(r.lastActivity)),
      );
  }

  // ---- task ----------------------------------------------------------------------------------------------------------------------

  renderTask(t) {
    const task = this.task;
    if (!task) return para(this.controllerError ? explain(this.controllerError) : "Reading the task…", { dim: true });
    const d = detailOf(task);
    const head = titleOf(task.intent);
    const attention = attentionOf(task);

    const out = v_flex().w_full().gap(10);
    out.child(
      h_flex().gap(10).items_center().flex_wrap().child(button("task-back", "← Tasks", { onClick: () => this.toList(this.cx) })).child(chip(d.status, d.tone)).when(Boolean(d.stage), (el) => el.child(chip(d.stage, "muted"))).child(div().text_size(11.5).text_color(t.dim).child(placeOf(task))),
    );
    // A short title; the whole task, which may be long, is open only when asked for.
    out.child(div().text_size(15).font_semibold().whitespace_normal().child(head.title));
    if (head.hasMore) {
      out.child(h_flex().child(button("task-full-toggle", this.fullTask ? "Hide the full task" : "Show the full task", { onClick: () => this.toggle("fullTask") })));
      if (this.fullTask) out.child(card("task-full", { title: "The task as it was given", children: [markdown("task-full-text", head.full)] }));
    }
    out.child(this.renderTabs());
    const stopped = blockedRecoveryOf(task) ? recoveryNotice(task) : null;
    if (stopped && this.tab !== "current") {
      out.child(
        card("recovery-pointer", {
          tone: stopped.tone ?? "attention",
          title: stopped.title,
          children: [para("Specification recovery is blocked; Current says where and what to do."), h_flex().child(button("recovery-go", "Go to Current", { style: "primary", onClick: () => this.showTab("current") }))],
        }),
      );
    }
    if (attention && this.tab !== "current") {
      out.child(
        card("attention-pointer", {
          tone: "attention",
          title: `Needs you — ${attention.title}`,
          children: [para(attention.why), h_flex().child(button("attention-go", "Go to Current", { style: "primary", onClick: () => this.showTab("current") }))],
        }),
      );
    }
    out.child(this.tab === "work" ? this.renderWork(t, task, d) : this.tab === "history" ? this.renderHistory(t, task) : this.renderCurrent(t, task, d, attention));
    out.child(this.renderDiagnostics(t, task));
    return out;
  }

  toggle(key) {
    this[key] = !this[key];
    this.cx.notify();
  }

  showTab(id) {
    this.tab = id;
    this.cx.notify();
  }

  renderTabs() {
    return h_flex()
      .gap(6)
      .children(TABS.map((tab) => button(`tab-${tab.id}`, tab.label, { style: this.tab === tab.id ? "primary" : "secondary", onClick: () => this.showTab(tab.id) })));
  }

  // ---- Current ---------------------------------------------------------------------------------------------------------------

  /** What a person needs first: a required action, then why the workflow is here and what is authoritative now. */
  renderCurrent(t, task, d, attention) {
    const panel = decisionPanel(task);
    const recovery = recoveryPanel(task);
    const roles = rolesOf(task, this.shownAgents(task));
    const cards = bindingCards(task, this.profilesOf(d.workspace));
    if (cards.length && d.workspace && this.taskProfiles?.workspace !== d.workspace) this.loadProfiles(d.workspace);

    const out = v_flex().w_full().gap(10);
    // A blocked specification recovery comes before everything else the task says: nothing proceeds until it is resolved.
    const stopped = blockedRecoveryOf(task) ? recoveryNotice(task) : null;
    if (stopped) out.child(this.renderNotice(stopped));
    if (d.block && !recovery) out.child(card("block", { tone: "blocked", title: "BLOCKED", children: [para(d.block.text), para(d.block.reason, { dim: true })] }));
    if (recovery) out.child(this.renderRecovery(t, task, recovery, d, roles.find((r) => r.role === recovery.changeRole), attention));
    for (const c of cards) out.child(this.renderBindingCard(t, task, c));
    if (panel) out.child(this.renderDecision(t, task, panel, attention));
    else if (attention?.kind === "native_agent_interaction") out.child(this.renderNativeAttention(t, task, attention));

    const now = nowLineOf(task);
    if (now) out.child(div().text_size(13).font_medium().whitespace_normal().child(now));
    out.child(this.renderWhy(t, task));
    out.child(this.renderAuthority(t, task, panel));
    const findings = findingsOf(task);
    if (findings.length) out.child(this.renderFindings(t, findings));
    // Assurance results are told once, in "Authoritative now"; what else moved the task back is told here.
    const covered = new Set(["verification_failed", "verification_unavailable", "review_changes", "proof_not_passed"]);
    if (stopped) covered.add(stopped.id);
    for (const n of movedBackNotices(task).filter((x) => !covered.has(x.id))) out.child(this.renderNotice(n));
    if (d.unavailable.length) out.child(para(`Not available right now: ${d.unavailable.join(", ")}`, { dim: true, size: 11.5 }));
    return out;
  }

  renderNotice(n) {
    return card(`notice-${n.id}`, { tone: n.tone ?? "attention", title: n.title, children: [para(n.text)] });
  }

  renderWhy(t, task) {
    const why = whyOf(task);
    const kids = [para(why.headline)];
    for (const f of why.facts) {
      kids.push(h_flex().gap(8).items_start().child(div().w(10).flex_none().text_size(12.5).text_color(toneColor(t, f.tone)).child("●")).child(div().flex_1().min_w(0).text_size(12.5).whitespace_normal().child(f.text)));
    }
    return card("why", { title: "Why is the workflow here?", children: kids });
  }

  /** One labelled status line: its label, a chip with the state, and the detail under it. */
  statusRow(t, id, s) {
    const row = v_flex().id(id).w_full().gap(2).child(h_flex().gap(8).items_center().flex_wrap().child(div().w(96).flex_none().text_size(12.5).font_medium().child(s.label)).child(chip(s.text, s.tone)));
    for (const line of String(s.detail ?? "").split("\n").filter(Boolean)) row.child(div().pl(104).text_size(11.5).text_color(t.dim).whitespace_normal().child(line));
    return row;
  }

  /** What is authoritative now: the approved WHAT and HOW, the implementation, and the assurance results. */
  renderAuthority(t, task, panel) {
    const kids = [];
    const authority = authorityNoticeOf(task);
    if (authority) kids.push(notice(authority.text, authority.tone));
    for (const a of artifactsOf(task)) {
      const row = v_flex().id(`authority-${a.stage}`).w_full().gap(2).child(h_flex().gap(8).items_center().flex_wrap().child(div().w(96).flex_none().text_size(12.5).font_medium().child(a.name)).child(chip(a.text, a.tone)));
      if (a.summary) row.child(div().pl(104).text_size(12).whitespace_normal().child(oneLine(a.summary, 200)));
      for (const f of a.files.slice(0, 3)) row.child(div().pl(104).text_size(11).text_color(t.dim).whitespace_normal().child(`${f.path} — ${f.role}`));
      if (a.files.length > 3) row.child(div().pl(104).text_size(11).text_color(t.dim).child(`and ${a.files.length - 3} more file${a.files.length - 3 === 1 ? "" : "s"}`));
      if (a.note) row.child(div().pl(104).child(notice(a.note, "attention")));
      kids.push(row);
      // The decision card already offers the files of the proposal it is about.
      if (a.spec && !(panel?.specifications ?? []).some((s) => s.gateId === a.spec.gateId)) kids.push(...this.renderSpecification(task, a.spec));
    }
    kids.push(this.statusRow(t, "authority-implementation", implementationSummary(task)));
    for (const s of assuranceOf(task)) kids.push(this.statusRow(t, `authority-${s.label.toLowerCase()}`, s));
    return card("authority", { title: authorityTitleOf(task), children: kids });
  }

  renderFindings(t, findings) {
    const kids = findings.map((f, i) =>
      v_flex()
        .id(`finding-${i}`)
        .w_full()
        .gap(1)
        .child(div().text_size(12.5).font_medium().whitespace_normal().child(`${f.source}${f.verdict ? ` · ${f.verdict}` : ""}: ${f.title}${f.location ? ` (${f.location})` : ""}`))
        .when(Boolean(f.detail), (el) => el.child(div().text_size(11.5).text_color(t.dim).whitespace_normal().child(f.detail))),
    );
    return card("findings", { tone: "attention", title: `Open findings (${findings.length})`, children: kids });
  }

  renderNativeAttention(t, task, attention) {
    const agent = this.shownAgents(task).find((a) => a.state === "blocked") ?? this.shownAgents(task)[0];
    const go = agent ? button("attention-agent", "Go to agent", { style: "primary", onClick: () => this.jumpTo(this.cx, agent) }) : button("attention-session", "Open the agent's session", { style: "primary", onClick: () => this.openSession(this.cx) });
    return card("attention", { tone: "attention", title: `Needs you — ${attention.title}`, children: [para(attention.why), para(`Applies to: ${attention.appliesTo}`, { dim: true, size: 11.5 }), h_flex().child(go)] });
  }

  // ---- Work ------------------------------------------------------------------------------------------------------------------

  /** Who has the work, what they may change, and the evidence it rests on. */
  renderWork(t, task, d) {
    const roles = rolesOf(task, this.shownAgents(task));
    const now = assignmentOf(task);
    const kids = [para(now.role ? `${actorLabel(now.role)}: ${now.doing}` : now.doing)];
    if (now.authority) kids.push(para(`Write authority: ${now.authority}`, { dim: true, size: 11.5 }));
    const execution = executionLine(task);
    if (execution) kids.push(body("work-execution", execution));

    const out = v_flex().w_full().gap(10);
    out.child(card("assignment", { title: "Now", children: kids }));
    out.child(this.renderRoles(t, task, d, roles, null));
    if (!this.shownAgents(task).length) out.child(this.renderNative(t, task));
    for (const s of d.sections) out.child(v_flex().w_full().gap(4).child(heading(s.title)).child(body(`sec-${s.id}`, s.markdown)));
    return out;
  }

  // ---- History ---------------------------------------------------------------------------------------------------------------

  /** What changed, newest first, a few entries at a time. */
  renderHistory(t, task) {
    const window = historyWindow(historyOf(task), this.historyShown);
    const kids = window.visible.map((raw) => {
      const e = stamped(raw);
      const label = standingText(e.standing);
      return h_flex()
        .id(`history-${e.id}`)
        .w_full()
        .gap(8)
        .items_start()
        .child(div().w(4).h(30).rounded(2).flex_none().bg(toneColor(t, e.tone)))
        .child(
          v_flex()
            .flex_1()
            .min_w(0)
            .gap(1)
            .child(h_flex().gap(8).items_center().flex_wrap().child(div().text_size(12.5).font_medium().child(e.title)).when(Boolean(label), (el) => el.child(chip(label, e.standing === "current" ? "good" : e.standing === "pending" ? "attention" : "muted"))).child(div().text_size(11).text_color(t.dim).child(e.when)))
            .when(Boolean(e.detail), (el) => el.child(div().text_size(11.5).text_color(t.dim).whitespace_normal().child(e.detail))),
        );
    });
    if (window.more) kids.push(h_flex().child(button("history-more", window.more, { onClick: () => this.showEarlier() })));
    else if (kids.length) kids.push(para("That is everything recorded.", { dim: true, size: 11.5 }));
    return card("history", { title: "History", children: kids });
  }

  showEarlier() {
    this.historyShown += HISTORY_PAGE;
    this.cx.notify();
  }

  // ---- Diagnostics -----------------------------------------------------------------------------------------------------------

  /** Identifiers, hashes and the text the agents read: closed until asked for. */
  renderDiagnostics(t, task) {
    const out = v_flex().w_full().gap(10).child(h_flex().child(button("diag-toggle", this.diagnostics ? "Hide diagnostics" : "Show diagnostics", { onClick: () => this.toggle("diagnostics") })));
    if (!this.diagnostics) return out;
    const rows = diagnosticsOf(task).map(([label, value]) => h_flex().w_full().gap(8).items_start().child(div().w(150).flex_none().text_size(11).text_color(t.dim).child(label)).child(div().flex_1().min_w(0).text_size(11).whitespace_normal().child(value)));
    out.child(card("diagnostics", { title: "Diagnostics", children: rows }));
    out.child(this.renderTaskContext(task));
    return out;
  }

  /** The open task's project profiles, or null while they have not been read. */
  profilesOf(workspace) {
    return this.taskProfiles?.workspace === workspace ? this.taskProfiles.profiles : null;
  }

  loadProfiles(workspace) {
    const reading = (this.taskProfiles = { workspace, profiles: null });
    this.cx.spawn(async (cx) => {
      const res = await this.client.inspectProject(workspace);
      if (reading !== this.taskProfiles) return;
      if (res.ok) reading.profiles = res.value.profiles ?? [];
      else {
        reading.profiles = [];
        this.say("blocked", `The project's profiles could not be read. ${explain(res.error)}`);
      }
      cx.notify();
    });
  }

  /** Opens (or closes) the choice of another profile for one role of the open task, reading the project's profiles afresh. */
  toggleProfilePicker(role, workspace) {
    this.profilePicker = this.profilePicker === role ? null : role;
    if (this.profilePicker) this.loadProfiles(workspace);
    this.cx.notify();
  }

  renderProfilePicker(t, task, r, workspace) {
    const profiles = this.profilesOf(workspace);
    const resume = task.state === "blocked" ? " Nothing resumes until you press Resume workflow." : "";
    const box = v_flex().w_full().gap(6).p(8).rounded(8).border_1().border_color(t.border)
      .child(para(`Selected now: ${r.profile}. A new choice applies to this task only; project defaults stay as they are.${resume}`, { dim: true, size: 11.5 }));
    if (!profiles) box.child(para("Reading the project's profiles…", { dim: true, size: 11.5 }));
    else box.child(choices(`rebind-${r.role}`, profileChoices(profiles, r.profileId), r.profileId, (id) => this.rebind(this.cx, r, id)));
    return box;
  }

  rebind(cx, r, profile) {
    const resume = this.task?.state === "blocked" ? " Press Resume workflow to continue." : "";
    this.profilePicker = null;
    this.perform(cx, `Change ${r.label} profile`, (task) => bindRequest(task, r.role, profile), `${r.label} changed from ${r.profileId} to ${profile} for this task. Project defaults are unchanged.${resume}`);
  }

  changeButton(r, workspace, style = "secondary") {
    const open = this.profilePicker === r.role;
    return button(`change-${r.role}`, open ? "Keep current profile" : `Change ${r.label} profile`, { style, disabled: this.pending.active, onClick: () => this.toggleProfilePicker(r.role, workspace) });
  }

  renderRecovery(t, task, recovery, d, repair, attention) {
    const kids = [para(d.block ? d.block.text : recovery.reason), para(recovery.reason, { dim: true })];
    if (attention?.appliesTo) kids.push(para(`Applies to: ${attention.appliesTo}`, { dim: true, size: 11.5 }));
    if (repair) {
      kids.push(h_flex().gap(8).items_center().child(this.changeButton(repair, d.workspace, "primary")).child(div().flex_1().min_w(0).truncate().text_size(11.5).text_color(t.dim).child(repair.profile)));
      if (this.profilePicker === repair.role) kids.push(this.renderProfilePicker(t, task, repair, d.workspace));
    }
    if (recovery.noActions) kids.push(para("There is no action to take here. The task needs inspection outside the cockpit (aw show).", { dim: true }));
    else
      kids.push(
        h_flex()
          .gap(8)
          .children(
            recovery.actions.map((a) =>
              button(`rec-${a.id}`, a.label, { style: a.style, disabled: a.disabled || this.pending.active, onClick: () => this.perform(this.cx, a.id === "continue" ? "Resume workflow" : "Abort", a.build) }),
            ),
          ),
      );
    const note = blockedAgentNote(task, this.shownAgents(task));
    if (note) kids.splice(1, 0, notice(note, "attention"));
    if (recovery.blocked) kids.push(para(recovery.blocked, { dim: true, size: 11.5 }));
    else if (recovery.actions.some((a) => a.id === "continue")) kids.push(para(RESUME_HELP, { dim: true, size: 11.5 }));
    const stop = attention && attention.title !== "BLOCKED" ? attention.title : null;
    return card("recovery", { tone: "blocked", title: stop ? `BLOCKED — ${stop}` : "BLOCKED — recovery", children: kids });
  }

  renderBindingCard(t, task, c) {
    const kids = [para(c.why), para("Choose the profile this role runs under. Nothing is chosen for you, and no other role's profile is reused.", { dim: true, size: 11.5 })];
    if (!this.profilesOf(task.operational?.project?.workspace)) kids.push(para("Reading the project's profiles…", { dim: true }));
    else if (c.options.length === 0) kids.push(para("This project has no profile that can run here. Add one with Edit project configuration.", { dim: true }));
    for (const o of c.options) {
      kids.push(
        pressable(`bind-${c.role}-${o.id}`, () => this.perform(this.cx, `Choose ${c.roleLabel} profile`, (tk) => c.build(tk, o.id)))
          .w_full()
          .gap(8)
          .px(10)
          .py(7)
          .rounded(7)
          .border_color(t.input)
          .bg(t.raised)
          .text_size(12.5)
          .child(div().flex_1().child(o.label))
          .child(div().text_color(t.accent).child("Use this")),
      );
    }
    return card(`bind-${c.role}`, { tone: "attention", title: `${c.roleLabel} needs a profile`, children: kids });
  }

  renderDecision(t, task, panel, attention) {
    const avail = actionAvailability(task, panel);
    const kids = [];
    // What is asked, why, and what it is about come before the proposal's own detail and the buttons.
    if (attention) kids.push(para(`Why: ${attention.why}`), para(`Applies to: ${attention.appliesTo}`, { dim: true, size: 11.5 }));
    if (panel.staleNote) kids.push(notice(panel.staleNote, "attention"));
    panel.content.forEach((c, i) => kids.push(cardSection(`dec-${i}`, c.heading, c.text)));
    for (const specification of panel.specifications) kids.push(...this.renderSpecification(task, specification));
    const needsAnswer = panel.inputs.some((i) => i.id === "answer");
    const needsFeedback = panel.inputs.some((i) => i.id === "feedback");
    if (needsAnswer) kids.push(field("Your answer", this.answerInput, { multiline: true }));
    if (needsFeedback) kids.push(field("Feedback (needed to request changes)", this.feedbackInput, { multiline: true }));
    const values = () => ({ answer: this.answerInput.value(), feedback: this.feedbackInput.value() });
    kids.push(
      h_flex()
        .gap(8)
        .flex_wrap()
        .children(
          panel.actions.map((a) => {
            const probe = avail[a.id];
            return button(`act-${a.id}`, a.label, {
              style: a.style,
              disabled: !probe.enabled || this.pending.active,
              onClick: () => this.perform(this.cx, a.label, (tk) => buildFromPanel(tk, panel, a.id, values())),
            });
          }),
        ),
    );
    // A blocked recovery disables every action for one reason, which the panel's content already says.
    const why = panel.blocked ? [] : panel.actions.map((a) => (avail[a.id].enabled ? null : `${a.label}: ${avail[a.id].reason}`)).filter(Boolean);
    for (const w of why) kids.push(para(w, { dim: true, size: 11.5 }));
    kids.push(para("This is a workflow decision, made with these buttons. Nothing typed elsewhere counts as approval.", { dim: true, size: 11 }));
    return card("decision", { tone: "attention", title: `Needs you — ${panel.title}`, children: kids });
  }

  /** The files of a WHAT or HOW, closed until the person asks for them. */
  renderSpecification(task, specification) {
    const open = this.specification?.gateId === specification.gateId;
    const { stage, noun } = specification;
    const label = open ? `Hide the ${noun}` : `Read the ${noun}`;
    const kids = [h_flex().child(button(`spec-toggle-${stage}`, label, { style: "secondary", onClick: () => this.toggleSpecification(task.taskId, specification) }))];
    if (!open) return kids;
    if (!this.specification.sections) return [...kids, para(`Reading the ${noun}…`, { dim: true, size: 11.5 })];
    return [...kids, ...this.specification.sections.map((s, i) => cardSection(`spec-${stage}-${i}`, s.heading, s.text))];
  }

  /** Opens (or closes) the files of one WHAT or HOW gate, read afresh from the task's preserved copies. */
  toggleSpecification(taskId, specification) {
    if (this.specification?.gateId === specification.gateId) {
      this.specification = null;
      this.cx.notify();
      return;
    }
    const reading = (this.specification = { gateId: specification.gateId, sections: null });
    this.cx.spawn(async (cx) => {
      const files = [];
      for (const path of specification.paths) {
        if (reading !== this.specification) return;
        const res = await this.client.showSpecification(taskId, specification.gateId, path);
        files.push(res.ok ? { path, text: res.value } : { path, error: explain(res.error) });
      }
      if (reading !== this.specification) return;
      reading.sections = fileSections(files);
      cx.notify();
    });
    this.cx.notify();
  }

  /** The durable task context, closed until the person asks for it. */
  renderTaskContext(task) {
    const open = this.taskContext?.taskId === task.taskId;
    const label = open ? "Hide the agent context" : "Show the agent context";
    const kids = [
      para("The text the task's agents are given and read back from the controller. It is written to them, so it holds instructions for an agent; it is shown here as a record, not as guidance for you.", { dim: true, size: 11.5 }),
      h_flex().child(button("context-toggle", label, { style: "secondary", onClick: () => this.toggleTaskContext(task.taskId) })),
    ];
    if (open) {
      const stale = staleContext(task, this.taskContext);
      if (stale) kids.push(notice(stale, "attention"));
      for (const part of CONTEXT_PARTS) kids.push(...this.contextPart(this.taskContext, part));
    }
    return card("context", { title: "Agent context", children: kids });
  }

  /** The pages read of one part of the task context, and the way to the next one. */
  contextPart(context, part) {
    const { reading, error, restarted } = context.parts[part.id];
    const next = readLabel(context, part);
    const kids = pageSections(context, part).map((s, i) => cardSection(`context-${part.id}-${i}`, s.heading, s.text));
    if (restarted) kids.unshift(notice("The work changed while it was being read, so it was read again from the start.", "attention"));
    if (reading) kids.push(para("Loading…", { dim: true, size: 11.5 }));
    if (error) kids.push(notice(explain(error), "attention"));
    if (next) kids.push(h_flex().child(button(`context-read-${part.id}`, next, { style: "secondary", onClick: () => this.readTaskContext(part.id) })));
    return kids;
  }

  /** Opens (or closes) the task context, read afresh from the task's history: where the task stands first, everything else as the person asks. */
  toggleTaskContext(taskId) {
    if (this.taskContext?.taskId === taskId) {
      this.taskContext = null;
      this.cx.notify();
      return;
    }
    this.taskContext = newContext(taskId);
    this.readTaskContext("current");
  }

  readTaskContext(part) {
    const context = this.taskContext;
    this.cx.spawn(async (cx) => {
      await readContextPage(this.client, context, part);
      if (context === this.taskContext) cx.notify();
    });
    this.cx.notify();
  }

  shownAgents(task) {
    return agentsOfTask(terminals(), task.taskId);
  }

  /**
   * The task's roles: the profile selected for each and whether a session of it ever started, with the agents Herdr shows one click away. A selected profile whose role never
   * started can be changed here while nobody works on the task.
   * @param featured the role whose change is offered by the recovery card instead
   */
  renderRoles(t, task, d, roles, featured) {
    const shown = this.shownAgents(task);
    const native = nativeCard(task, this.described);
    const waiting = shown.length > 0 && (native.needsYou || shown.some((a) => a.state === "blocked"));

    const kids = [];
    if (d.strategy) kids.push(para(`Execution strategy: ${d.strategy}`, { dim: true, size: 11.5 }));
    if (waiting) kids.push(notice("An agent is waiting for you in its terminal. Answer it there; the cockpit never answers it for you.", "attention"));
    const places = new Map(spaces().flatMap((s) => s.tabs.map((tab) => [tab.id, `${s.name} · ${tab.name}`])));
    for (const r of roles) {
      const line = h_flex()
        .w_full()
        .gap(8)
        .items_center()
        .child(div().w(70).flex_none().text_size(12.5).font_medium().child(r.label))
        .child(div().flex_1().min_w(0).truncate().text_size(11.5).text_color(r.profile ? t.foreground : t.dim).child(r.profile ?? "No profile"))
        .child(chip(r.status, r.tone));
      for (const a of r.agents) line.child(button(`agent-${a.terminal}`, "Go to agent", { style: a.state === "blocked" ? "primary" : "secondary", onClick: () => this.jumpTo(this.cx, a) }));
      if (r.changeable && r.role !== featured) line.child(this.changeButton(r, d.workspace));
      kids.push(line);
      for (const a of r.agents) kids.push(para(a.message ? oneLine(a.message, 120) : (places.get(a.tab) ?? ""), { dim: true, size: 11 }));
      if (this.profilePicker === r.role && r.changeable && r.role !== featured) kids.push(this.renderProfilePicker(t, task, r, d.workspace));
    }
    // Terminals labelled with this task whose role the cockpit does not know are still reachable.
    for (const a of shown.filter((a) => !roles.some((r) => r.role === a.role))) {
      kids.push(h_flex().w_full().gap(8).items_center().child(chip(a.roleName, "muted")).child(div().flex_1()).child(button(`agent-${a.terminal}`, "Go to agent", { onClick: () => this.jumpTo(this.cx, a) })));
    }
    if (shown.length) {
      const hint = startupHint(task, this.described, (Date.now() - (this.taskOpenedAt ?? Date.now())) / 1000, shown);
      if (hint) kids.push(para(hint, { dim: true }));
      kids.push(para("You can watch an agent and type to it in its terminal. Nothing typed there approves anything: workflow decisions are made with the buttons here. Between stages an agent has no workflow tools.", { dim: true, size: 11 }));
    }
    return card("roles", { tone: waiting ? "attention" : undefined, title: "Roles", children: kids });
  }

  renderNative(t, task) {
    const n = nativeCard(task, this.described);
    const hint = startupHint(task, this.described, (Date.now() - (this.taskOpenedAt ?? Date.now())) / 1000);
    const kids = [
      h_flex().gap(8).items_center().child(chip(n.harness, "muted")).child(chip(n.status, n.needsYou ? "attention" : n.available ? "working" : "muted")),
    ];
    if (n.needsYouText) kids.push(notice(n.needsYouText, "attention"));
    if (hint) kids.push(para(hint, { dim: true }));
    if (n.message) kids.push(para(`Agent says: ${oneLine(n.message, 200)}`, { dim: true, size: 11.5 }));
    kids.push(
      n.canOpen ? button("native-open", "Open the agent's session", { style: n.needsYou ? "primary" : "secondary", onClick: () => this.openSession(this.cx) }) : para(n.unavailableReason, { dim: true }),
    );
    kids.push(para(n.note, { dim: true, size: 11 }));
    return card("native", { tone: n.needsYou ? "attention" : undefined, title: "Agent session", children: kids });
  }
}
