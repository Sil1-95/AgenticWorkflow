// Polling the authoritative read model. Pure and clock-free: the caller supplies time and the fetchers.
//
// The cockpit never keeps its own copy of workflow state. It asks `aw ctl` for the list (and, for the open task, the task) on an interval, and re-renders only when a task's
// `streamVersion` (monotonic) moved or something it shows changed. Commands do not update state optimistically; after a command the view is simply re-read.

/** A recovery that needs a person is not workflow history, so no stream version moves with it. */
const conflictPrint = (conflict) => (conflict ? `!${conflict.owner}:${conflict.conflictPath ?? ""}` : "");

/** Every recovery conflict the project's list reports: any of them changes what each of its tasks may do. */
const projectConflicts = (tasks, unlistedRecovery) => tasks.map((t) => conflictPrint(t.recoveryConflict)).join("") + conflictPrint(unlistedRecovery);

/** A cheap fingerprint of a list: ids with their stream versions and recovery conflicts. Equal fingerprints mean nothing a row shows has changed on the controller. */
export function listFingerprint(tasks, unlistedRecovery = null) {
  const rows = (tasks ?? []).map((t) => `${t.taskId}:${t.readable ? (t.streamVersion ?? "?") : "unreadable"}${conflictPrint(t.recoveryConflict)}`);
  return rows.join("|") + conflictPrint(unlistedRecovery);
}

export class Poller {
  /**
   * @param {object} o
   * @param {()=>Promise<{ok:boolean, value?:any, error?:any}>} o.fetchList
   * @param {(taskId:string)=>Promise<{ok:boolean, value?:any, error?:any}>} o.fetchTask
   * @param {(change:object)=>void} o.onChange  called with {list?, task?, error?, recovered?}; only when something changed
   */
  constructor({ fetchList, fetchTask, onChange }) {
    this.fetchList = fetchList;
    this.fetchTask = fetchTask;
    this.onChange = onChange;
    this.listPrint = null;
    this.openTaskId = null;
    this.taskVersion = null;
    this.taskConflict = "";
    this.failing = false;
    // Moved whenever what a running poll is reading stops being what is wanted; the poll then reads again instead of reporting.
    this.epoch = 0;
    this.running = null;
  }

  openTask(taskId) {
    this.openTaskId = taskId;
    this.taskVersion = null;
    this.epoch++;
  }

  closeTask() {
    this.openTaskId = null;
    this.taskVersion = null;
    this.epoch++;
  }

  /** Drop what is remembered so the next poll reports everything again, and discard what a poll already running has read (after a command, or when the person asks to refresh). */
  invalidate() {
    this.listPrint = null;
    this.taskVersion = null;
    this.epoch++;
  }

  /**
   * Polls, and resolves once what was reported is no older than this call's own view of things. A call that arrives while a poll is running joins it, so a slow `aw` never stacks
   * calls; when that poll was overtaken (a command was sent, another task was opened) it reads again before anyone waiting for it goes on.
   */
  tick() {
    this.running ??= this.#readUntilCurrent().finally(() => {
      this.running = null;
    });
    return this.running;
  }

  async #readUntilCurrent() {
    while (await this.#read()) {
      // overtaken while reading: what was read is dropped, never shown
    }
  }

  /** One read of the list and the open task; true when it was overtaken and nothing of it may be reported. */
  async #read() {
    const epoch = this.epoch;
    const open = this.openTaskId;
    const list = await this.fetchList();
    if (epoch !== this.epoch) return true;
    if (!list.ok) {
      this.#fail(list.error);
      return false;
    }
    const tasks = list.value?.tasks ?? [];
    const unlistedRecovery = list.value?.unlistedRecovery ?? null;
    const print = listFingerprint(tasks, unlistedRecovery);
    const change = {};

    let version = this.taskVersion;
    let conflict = this.taskConflict;
    if (open) {
      const row = tasks.find((t) => t.taskId === open);
      conflict = projectConflicts(tasks, unlistedRecovery);
      const moved = !row || !row.readable || row.streamVersion == null || row.streamVersion !== this.taskVersion || conflict !== this.taskConflict;
      if (moved) {
        const read = await this.fetchTask(open);
        if (epoch !== this.epoch) return true;
        if (read.ok) {
          const model = read.value?.task ?? read.value;
          version = model?.streamVersion ?? null;
          change.task = model;
        } else {
          change.error = read.error;
        }
      }
    }

    const recovered = this.failing;
    this.failing = false;
    if (print !== this.listPrint || recovered) {
      this.listPrint = print;
      change.list = tasks;
      change.unlistedRecovery = unlistedRecovery;
    }
    if (recovered) change.recovered = true;
    this.taskVersion = version;
    this.taskConflict = conflict;
    if (Object.keys(change).length) this.onChange(change);
    return false;
  }

  #fail(error) {
    // Report an outage once, not on every tick; a recovery is reported when it ends.
    if (!this.failing) {
      this.failing = true;
      this.onChange({ error });
    }
  }
}

/** The current-or-failed state of a command the person issued: shown while it runs, replaced by the authoritative state afterwards. */
export class PendingCommand {
  constructor() {
    this.running = null;
  }

  get active() {
    return this.running !== null;
  }

  /** Runs one command at a time (a second press while one is running is ignored), then calls `after` whatever the outcome so the view is re-read. */
  async run(label, work, after) {
    if (this.running) return { ok: false, ignored: true };
    this.running = label;
    try {
      return await work();
    } finally {
      this.running = null;
      await after?.();
    }
  }
}
