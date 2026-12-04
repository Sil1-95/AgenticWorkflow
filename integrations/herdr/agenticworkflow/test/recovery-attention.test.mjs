// A specification recovery that needs the person, as the list, the header count and the notifications tell it. Anything the controller recovers by itself stays quiet.
import test from "node:test";
import assert from "node:assert/strict";
import { decisionPanel } from "../lib/controls.js";
import { movedBackNotices, needsYou, rowOf, sortRows, detailOf } from "../lib/model.js";
import { newNotifications, signalOf } from "../lib/notify.js";
import { Poller, listFingerprint } from "../lib/poll.js";
import { recoveryLine } from "../lib/finalization.js";
import { whyOf } from "../lib/supervision.js";
import { TASK_ID, acceptTask, summary, task } from "./fixtures.js";

const SPEC = "openspec/specs/a/spec.md";
const CONFLICT = { owner: TASK_ID, conflictPath: SPEC };

const accepted = (o = {}) => summary({ state: "running", stage: "accept", stageReason: "accepted_awaiting_completion", ...o });

test("a recovery conflict makes its task need the person, with a short reason", () => {
  const row = rowOf(accepted({ recoveryConflict: CONFLICT }));

  assert.equal(row.tone, "attention");
  assert.equal(row.status, "Accepted — recovery needs you");
  assert.equal(row.recovery, `Specification recovery stopped at ${SPEC}`);
  assert.equal(needsYou([row]), 1);
});

test("an accepted task that is only finalizing does not need the person", () => {
  const row = rowOf(accepted());

  assert.equal(row.tone, "working");
  assert.equal(row.recovery, null);
  assert.equal(needsYou([row]), 0);
  assert.equal(signalOf(row.recoveryConflict ? row : accepted()), null);
});

test("a conflict that names no file is said to need inspection", () => {
  assert.equal(rowOf(accepted({ recoveryConflict: { owner: TASK_ID, conflictPath: null } })).recovery, "Specification recovery stopped and needs inspection");
});

test("a recovery no row carries is counted once for the project", () => {
  const rows = [rowOf(summary())];

  assert.equal(needsYou(rows), 0);
  assert.equal(needsYou(rows, { owner: "unknown", conflictPath: null }), 1);
  assert.match(recoveryLine({ owner: "unknown", conflictPath: null }), /needs inspection/);
});

test("a task that needs a recovery is sorted with those that need the person", () => {
  const rows = sortRows([rowOf(summary({ taskId: "a" })), rowOf(accepted({ taskId: "b", recoveryConflict: CONFLICT }))]);

  assert.equal(rows[0].id, "b");
});

test("a recovery conflict is announced once", () => {
  const seen = new Map();
  const stuck = accepted({ recoveryConflict: CONFLICT });

  assert.equal(newNotifications(seen, [accepted()]).length, 0);
  assert.equal(newNotifications(seen, [stuck])[0].title, "Specification recovery needs you");
  assert.equal(newNotifications(seen, [stuck]).length, 0);
});

test("a conflict that appears or goes moves no stream version and is still reported", async () => {
  const lists = [
    { tasks: [accepted()] },
    { tasks: [accepted({ recoveryConflict: CONFLICT })] },
    { tasks: [accepted()], unlistedRecovery: { owner: "unknown", conflictPath: null } },
  ];
  let listed = 0;
  let read = 0;
  const changes = [];
  const poller = new Poller({
    fetchList: async () => ({ ok: true, value: lists[Math.min(listed++, lists.length - 1)] }),
    fetchTask: async () => (read++, { ok: true, value: { task: { ...task(), streamVersion: 12 } } }),
    onChange: (c) => changes.push(c),
  });
  poller.openTask(TASK_ID);

  await poller.tick();
  await poller.tick();
  await poller.tick();
  await poller.tick();

  assert.equal(changes.length, 3);
  assert.equal(read, 3, "the open task is read again when its conflict changes, and not otherwise");
  assert.equal(changes[2].unlistedRecovery.owner, "unknown");
  assert.notEqual(listFingerprint([accepted()]), listFingerprint([accepted()], { owner: "unknown" }));
});

test("what a completed recovery leaves behind is cleanup, not a problem", () => {
  const done = acceptTask();
  done.state = "completed";
  done.stageReason = "terminal";
  done.pendingRequest = null;
  done.completion = { ...done.completion, accept: "accepted", acceptGateId: null };
  done.operational.finalization = null;
  done.operational.finalizationRecovery = { owner: TASK_ID, accepted: true, needsPerson: false, completed: true };

  const notice = movedBackNotices(done)[0];

  assert.equal(notice.title, "Finalization cleanup pending");
  assert.equal(notice.tone, "muted");
  assert.doesNotMatch(notice.text, /interrupted|not authoritative/);
  assert.equal(detailOf(done).tone, "done");
  assert.equal(decisionPanel(done), null);
});

test("an accept the task was configured without is still told as required, and its completion as your acceptance", () => {
  const escalated = acceptTask();
  escalated.requirements = { ...escalated.requirements, acceptance: "none" };
  escalated.completion = { ...escalated.completion, accept: "pending" };

  assert.ok(JSON.stringify(detailOf(escalated)).includes("configured without it, but accepting is what finalizes the specifications"));

  escalated.state = "completed";
  escalated.pendingRequest = null;
  escalated.completion = { ...escalated.completion, accept: "accepted" };
  assert.ok(JSON.stringify(whyOf(escalated)).includes("You accepted the result"));
});
