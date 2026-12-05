// A specification recovery that needs the person, as the list, the header count and the notifications tell it. Anything the controller recovers by itself stays quiet.
import test from "node:test";
import assert from "node:assert/strict";
import { actionAvailability, buildFromPanel, decisionPanel, recoveryPanel } from "../lib/controls.js";
import { movedBackNotices, needsYou, rowOf, rowsOf, sortRows, detailOf } from "../lib/model.js";
import { newNotifications, signalOf } from "../lib/notify.js";
import { Poller, listFingerprint } from "../lib/poll.js";
import { ACCEPTED_BLOCKED_LABEL, AWAITING_RECOVERY_TEXT, authorityNoticeOf, authorityTitleOf, blockedRecoveryOf, recoveryLine, recoveryNotice } from "../lib/finalization.js";
import { artifactsOf, assignmentOf, whyOf } from "../lib/supervision.js";
import { proposalSections, reviewSections } from "../lib/specification.js";
import { TASK_ID, acceptTask, approvedWhatGate, blockedTask, clarifyTask, howTask, summary, task } from "./fixtures.js";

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

// ---- what a blocked recovery says, and what it stops -----------------------------------------------------------------------------

const DAMAGED = "The record of an interrupted specification finalization ('C:/state/pending-finalization.json') is not understood. Restore or repair that record.";

const stopped = (task, recovery) => {
  task.operational.finalizationRecovery = { owner: TASK_ID, accepted: true, needsPerson: true, completed: false, ...recovery };
  return task;
};

const acceptedTask = (recovery) => {
  const task = acceptTask();
  Object.assign(task, { state: "running", stage: "accept", stageReason: "accepted_awaiting_completion", pendingRequest: null });
  task.completion = { ...task.completion, accept: "accepted", acceptGateId: null };
  task.operational.finalization = null;
  return recovery ? stopped(task, recovery) : task;
};

const owned = () => acceptedTask({ conflictPath: SPEC, conflict: "Put the accepted content back." });
const unattributed = () => acceptedTask({ owner: "unknown", accepted: false, conflictPath: null, conflict: DAMAGED });

const everyWordOf = (task) => JSON.stringify([detailOf(task), whyOf(task), assignmentOf(task), recoveryNotice(task)]);

test("a task whose own recovery stopped says so first: the ACCEPT stands, the files are not authoritative, where and what to do", () => {
  const task = owned();
  const detail = detailOf(task);
  const text = recoveryNotice(task).text;

  assert.ok(blockedRecoveryOf(task), "it leads Current");
  assert.equal(detail.status, "Accepted — recovery needs you");
  assert.equal(recoveryNotice(task).title, detail.status);
  assert.equal(detail.stageReason, "Specification recovery stopped. Your ACCEPT stands; the task is not completed.");
  assert.equal(whyOf(task).headline, detail.stageReason);
  assert.doesNotMatch(everyWordOf(task), /is finalizing/);
  assert.match(text, /^Specification recovery stopped\./);
  assert.match(text, /current specification files cannot be treated as authoritative until this conflict is resolved/);
  assert.ok(text.indexOf(`Conflict: ${SPEC}`) < text.indexOf("Required action:"));
  assert.match(text, /Automatic retries have stopped\. Required action:/);
  assert.match(text, new RegExp(`Required action: resolve the conflict at that file, then run \`aw continue ${TASK_ID}\`\\.`));
  assert.ok(text.indexOf("Required action:") < text.indexOf("Put the accepted content back."), "the short action comes before the controller's explanation");
});

test("only a blocked recovery leads Current: an automatic one and a finished one's leftover do not", () => {
  assert.equal(blockedRecoveryOf(acceptedTask({ needsPerson: false })), null);
  assert.equal(blockedRecoveryOf(acceptedTask({ needsPerson: false, completed: true })), null);
  assert.equal(blockedRecoveryOf(acceptedTask()), null);
  assert.equal(detailOf(acceptedTask({ needsPerson: false })).status, "Accepted — finalizing");
  assert.match(whyOf(acceptedTask({ needsPerson: false })).headline, /is finalizing/);
});

test("a record that names no owner is attributed to no task, and the accepted task claims no progress", () => {
  const task = unattributed();
  const detail = detailOf(task);
  const notice = recoveryNotice(task);

  assert.equal(detail.status, ACCEPTED_BLOCKED_LABEL);
  assert.equal(detail.tone, "blocked");
  assert.equal(notice.tone, "blocked");
  assert.equal(detail.stageReason, "Your ACCEPT is recorded. The task is not completed: specification recovery is blocked.");
  assert.match(notice.text, /^Specification recovery of this project is blocked\./);
  assert.match(notice.text, /cannot be treated as authoritative/);
  assert.match(notice.text, /Required action: restore or repair what is named below/);
  assert.match(notice.text, /is not understood\. Restore or repair that record\./);
  assert.doesNotMatch(everyWordOf(task), /is finalizing|Accepted — finalizing|recovery needs you|Owner:/);
});

test("in the list an unattributable recovery is the project's, counted once, and no accepted row claims to be finalizing", () => {
  const unlisted = { owner: "unknown", conflictPath: null };
  const rows = rowsOf([accepted({ taskId: "a" }), accepted({ taskId: "b" })], unlisted);

  for (const row of rows) {
    assert.equal(row.status, "Accepted — not completed");
    assert.equal(row.recovery, "Specification recovery of this project is blocked");
    assert.equal(row.tone, "blocked");
    assert.equal(row.recoveryConflict, false, "no row is given the conflict");
  }
  assert.equal(needsYou(rows, unlisted), 1);
});

test("a recovery conflict comes before a question that also needs the person, which comes before other work", () => {
  const rows = rowsOf([
    summary({ taskId: "run", state: "running" }),
    summary({ taskId: "ask", state: "awaiting_human", pendingRequest: "clarify_answer" }),
    summary({ taskId: "blk", state: "blocked" }),
    accepted({ taskId: "stuck", recoveryConflict: CONFLICT }),
  ]);

  assert.deepEqual(rows.map((r) => r.id), ["stuck", "ask", "blk", "run"]);
  assert.equal(needsYou(rows), 2);
});

test("while recovery is blocked a pending question cannot be answered, and the panel says why and how to go on", () => {
  const task = stopped(clarifyTask(), { owner: "other-run", conflictPath: SPEC, conflict: "x" });
  const panel = decisionPanel(task);
  const available = actionAvailability(task, panel);

  assert.deepEqual(Object.keys(available), ["answer", "abort"]);
  for (const id of Object.keys(available)) {
    assert.equal(available[id].enabled, false);
    assert.equal(buildFromPanel(task, panel, id, { answer: "yes" }).ok, false);
  }
  assert.equal(panel.content[0].heading, "Specifications unavailable");
  assert.match(panel.content[0].text, /Not available while specification recovery is blocked/);
  assert.match(panel.content[0].text, /aw continue other-run/);
});

test("without a known owner the way on names none", () => {
  const task = stopped(clarifyTask(), { owner: "unknown", accepted: false, conflict: DAMAGED });

  assert.match(decisionPanel(task).blocked, /then start a task in this project\.$/);
  assert.doesNotMatch(decisionPanel(task).blocked, /aw continue/);
});

test("an interruption the controller recovers by itself leaves the answer available", () => {
  const task = stopped(clarifyTask(), { owner: "other-run", needsPerson: false });
  const panel = decisionPanel(task);

  assert.equal(panel.blocked, null);
  assert.equal(actionAvailability(task, panel).answer.enabled, true);
  assert.equal(buildFromPanel(task, panel, "answer", { answer: "yes" }).ok, true);
});

test("an automatic recovery is stated quietly; one that stopped asks for attention", () => {
  const automatic = [acceptedTask({ needsPerson: false }), stopped(clarifyTask(), { owner: "other-run", needsPerson: false })];
  for (const task of automatic) {
    assert.equal(recoveryNotice(task).tone, "muted");
    assert.equal(authorityNoticeOf(task).tone, "muted");
  }
  for (const task of [owned(), unattributed(), stopped(clarifyTask(), { owner: "other-run" })]) assert.equal(authorityNoticeOf(task).tone, "attention");
  assert.equal(authorityNoticeOf(acceptedTask({ needsPerson: false, completed: true })), null);
});

/** `target` with an approved WHAT and HOW. `unreadable` is what the controller reports of their files while a recovery guards the project. */
const withApprovals = (target, { unreadable = false, how = {} } = {}) => {
  const gates = [approvedWhatGate(), { ...howTask().gates[1], status: "approved", decision: null, isCurrent: true, staleReasons: [], ...how }];
  Object.assign(target, { gates, requirements: howTask().requirements });
  if (unreadable) {
    const files = (gate) => ({ gateId: gate.id, status: "unavailable", differences: ["the specification files could not be read"] });
    Object.assign(target.operational, { whatFiles: files(gates[0]), howFiles: files(gates[1]) });
  }
  return target;
};

const elsewhere = () => stopped(task({ state: "running" }), { owner: "other-run" });
const shownAuthority = (target) => JSON.stringify([authorityTitleOf(target), artifactsOf(target).map(({ gate, ...shown }) => shown), whyOf(target)]);

test("while recovery is blocked the approved WHAT and HOW still bind, and nothing on disk is called authoritative or current", () => {
  for (const target of [withApprovals(owned()), withApprovals(unattributed()), withApprovals(elsewhere(), { unreadable: true })]) {
    assert.equal(authorityTitleOf(target), "Binding now");
    assert.deepEqual(artifactsOf(target).map((a) => [a.name, a.standing, a.text, a.note]), [["WHAT", "current", "Approved — still binding", null], ["HOW", "current", "Approved — still binding", null]]);
    assert.deepEqual(artifactsOf(target)[1].files.map((f) => f.role), ["change design", "design basis"]);
    const facts = whyOf(target).facts.map((f) => f.text);
    assert.ok(facts.includes("WHAT approved") && facts.includes("HOW approved"));
    assert.doesNotMatch(shownAuthority(target), /authoritative now|current design|current specification|stale|changed since/i);
    assert.equal(authorityNoticeOf(target).tone, "attention");
  }
});

test("while recovery is blocked a proposal's files are listed as its basis, not as the current design", () => {
  const target = stopped(howTask(), { owner: "other-run" });
  const bound = proposalSections(target, target.gates[1]).find((s) => s.heading === "Design files an approval binds");

  assert.match(bound.text, /\(design basis\)/);
  assert.doesNotMatch(bound.text, /current design/);
});

test("while recovery is blocked a review's headings name the basis it compared with, and its text is left as written", () => {
  const heading = "Design of 'uploader' against the current design (openspec/specs/uploader/design.md), which this becomes as written";
  const reviewed = (target) => {
    target.operational.review = { gateId: target.gates[1].id, stage: "how", ordinal: 1, reviewed: null, sections: [{ kind: "against_current", path: "p", capability: "uploader", heading, body: "-# current design" }] };
    return reviewSections(target, target.gates[1])[1].text;
  };

  const blocked = reviewed(stopped(howTask(), { owner: "other-run" }));
  assert.match(blocked, /against the design basis \(openspec/);
  assert.match(blocked, /-# current design/, "a file's own words are not rewritten");
  assert.match(reviewed(stopped(howTask(), { owner: "other-run", needsPerson: false })), /against the design basis \(openspec/);
  assert.match(reviewed(howTask()), /against the current design \(openspec/);
});

test("an approval that no longer stands is still called stale while recovery is blocked", () => {
  const target = withApprovals(elsewhere(), { how: { isCurrent: false, staleReasons: ["semantic_revision_superseded"] } });

  assert.deepEqual(artifactsOf(target).map((a) => a.text), ["Approved — still binding", "Approved — stale"]);
});

const recoveringElsewhere = () => stopped(task({ state: "running" }), { owner: "other-run", needsPerson: false });

test("during an automatic recovery files that cannot be read leave the approved WHAT and the approved HOW binding, not stale, and quietly so", () => {
  const target = withApprovals(recoveringElsewhere(), { unreadable: true });
  const [what, how] = artifactsOf(target);

  for (const [artifact, name] of [[what, "WHAT"], [how, "HOW"]])
    assert.deepEqual([artifact.name, artifact.standing, artifact.text, artifact.tone, artifact.note], [name, "current", "Approved — still binding", "good", null]);
  for (const stage of ["what", "how"]) {
    const fact = whyOf(target).facts.find((f) => f.id.startsWith(`${stage}-`));
    assert.deepEqual([fact.id, fact.tone], [`${stage}-approved`, "good"]);
  }
  assert.equal(authorityTitleOf(target), "Binding now");
  assert.deepEqual(authorityNoticeOf(target), { text: "Current specification files are not authoritative while specification recovery is unfinished.", tone: "muted" });
  assert.equal(how.files[1].role, "design basis");
  assert.doesNotMatch(shownAuthority(target), /authoritative now|current design|current specification|stale|changed since|cannot be checked|attention/i);
  assert.equal(blockedRecoveryOf(target), null, "it does not lead Current");
  assert.equal(recoveryNotice(target).tone, "muted");
});

test("each stage is judged by its own comparison: unreadable WHAT or HOW files alone make nothing stale", () => {
  for (const unread of ["whatFiles", "howFiles"]) {
    const target = withApprovals(recoveringElsewhere());
    const gate = target.gates[unread === "whatFiles" ? 0 : 1];
    target.operational[unread] = { gateId: gate.id, status: "unavailable", differences: ["the specification files could not be read"] };

    assert.deepEqual(artifactsOf(target).map((a) => a.standing), ["current", "current"]);
  }
});

test("the leftover record of a finished finalization guards the files too and makes no approval stale", () => {
  const target = withApprovals(stopped(task({ state: "running" }), { owner: "other-run", needsPerson: false, completed: true }), { unreadable: true });

  assert.deepEqual(artifactsOf(target).map((a) => a.text), ["Approved — authoritative now", "Approved — authoritative now"]);
});

test("files that were read and differ, and a superseded approval, are still stale during an unfinished finalization", () => {
  for (const recovering of [recoveringElsewhere, elsewhere]) {
    const drifted = withApprovals(recovering(), { unreadable: true });
    drifted.operational.howFiles = { gateId: drifted.gates[1].id, status: "drifted", differences: ["design.md changed"] };
    assert.deepEqual(artifactsOf(drifted).map((a) => a.text), ["Approved — still binding", "Approved — stale"]);
    assert.equal(artifactsOf(drifted)[1].note, "The project's files changed after the approval.");

    const superseded = withApprovals(recovering(), { unreadable: true, how: { isCurrent: false, staleReasons: ["semantic_revision_superseded"] } });
    assert.deepEqual(artifactsOf(superseded).map((a) => a.text), ["Approved — still binding", "Approved — stale"]);
    assert.ok(whyOf(superseded).facts.some((f) => f.id === "how-stale" && f.tone === "attention"));
  }
});

test("without a finalization record files that cannot be checked still count against the approval", () => {
  const target = withApprovals(task({ state: "running" }), { unreadable: true });

  assert.deepEqual(artifactsOf(target).map((a) => a.text), ["Approved — stale", "Approved — stale"]);
});

test("a healthy task and a finished finalization's leftover keep the usual authority wording", () => {
  for (const target of [withApprovals(task({ state: "running" })), withApprovals(acceptedTask({ needsPerson: false, completed: true }))]) {
    assert.equal(authorityTitleOf(target), "Authoritative now");
    assert.deepEqual(artifactsOf(target).map((a) => a.text), ["Approved — authoritative now", "Approved — authoritative now"]);
    assert.equal(artifactsOf(target)[1].files[1].role, "current design");
  }
});

const INTERVENTION = /send (it|the result) back|\babort\b|request changes|repair|resolve the conflict/i;

/** A pending WHAT, HOW or ACCEPT of a task whose specification files the controller reports as unreadable, with the decision that rests on them. */
const pendingDecisions = () => {
  const unread = (target, gate, field) => {
    target.operational[field] = { gateId: gate.id, status: "unavailable", differences: ["the specification files could not be read"] };
    return target;
  };
  const what = task({ state: "awaiting_human", stage: "what", gates: [{ ...approvedWhatGate(), status: "pending", decision: null }] });
  what.pendingRequest = { ...howTask().pendingRequest, kind: "what_approval", gateId: what.gates[0].id };
  const how = howTask();
  const accept = withApprovals(acceptTask(), { unreadable: true, how: { id: "approved-how" } });
  accept.gates = [...accept.gates, ...acceptTask().gates];
  accept.operational.finalization = null;
  return [
    ["WHAT", unread(what, what.gates[0], "whatFiles"), "approve"],
    ["HOW", unread(how, how.gates[1], "howFiles"), "approve"],
    ["ACCEPT", accept, "accept"],
  ];
};

test("during an automatic recovery a pending WHAT, HOW or ACCEPT is disabled as temporarily unavailable and asks nothing of anyone", () => {
  for (const completed of [false, true]) {
    for (const [name, target, id] of pendingDecisions()) {
      stopped(target, { owner: "other-run", needsPerson: false, completed });
      const panel = decisionPanel(target);
      const refused = { enabled: false, reason: AWAITING_RECOVERY_TEXT };

      assert.deepEqual(actionAvailability(target, panel)[id], refused, name);
      assert.equal(buildFromPanel(target, panel, id, {}).reason, AWAITING_RECOVERY_TEXT, name);
      assert.equal(panel.blocked, null, name);
      assert.equal(panel.staleNote, null, `${name}: no attention warning`);
      assert.equal(recoveryNotice(target).tone, "muted", name);
      assert.equal(blockedRecoveryOf(target), null, name);
      const surfaces = JSON.stringify([panel.staleNote, panel.content, actionAvailability(target, panel)[id], recoveryNotice(target), authorityNoticeOf(target)]);
      assert.doesNotMatch(surfaces, INTERVENTION, name);
    }
  }
});

test("while a recovery needs a person a pending WHAT, HOW or ACCEPT says to repair first", () => {
  for (const [name, target, id] of pendingDecisions()) {
    stopped(target, { owner: "other-run", conflictPath: SPEC, conflict: "x" });
    const panel = decisionPanel(target);
    const { reason } = actionAvailability(target, panel)[id];

    assert.equal(reason, panel.blocked, name);
    assert.match(reason, /Repair what is named in the recovery notice, then run `aw continue other-run`/, name);
    assert.doesNotMatch(JSON.stringify(panel.content), /automatically|No action is required/, name);
  }
});

test("files that differ, or cannot be checked without a recovery, keep their own advice", () => {
  for (const [name, target, id] of pendingDecisions()) {
    assert.match(actionAvailability(target, decisionPanel(target))[id].reason, /cannot be checked.*Send it back, or abort\.$/, name);

    stopped(target, { owner: "other-run", needsPerson: false });
    for (const files of [target.operational.whatFiles, target.operational.howFiles]) if (files) files.status = "drifted";
    assert.match(actionAvailability(target, decisionPanel(target))[id].reason, /changed.*Send it back, or abort\.$/, name);
  }
});

test("a blocked task cannot be resumed or aborted while recovery is blocked", () => {
  const free = recoveryPanel(blockedTask());
  const held = recoveryPanel(stopped(blockedTask(), { owner: "other-run", conflict: "x" }));

  assert.equal(free.blocked, null);
  assert.ok(held.actions.length > 0);
  assert.ok(held.actions.every((a) => a.disabled && a.reason === held.blocked));
});

test("a conflict of another task is a change to the open one, so it is read again when it appears and when it goes", async () => {
  const other = summary({ taskId: "open" });
  const lists = [{ tasks: [other] }, { tasks: [other, accepted({ recoveryConflict: CONFLICT })] }, { tasks: [other, accepted()] }];
  let listed = 0;
  let read = 0;
  const poller = new Poller({
    fetchList: async () => ({ ok: true, value: lists[Math.min(listed++, lists.length - 1)] }),
    fetchTask: async () => (read++, { ok: true, value: { task: { ...task(), streamVersion: other.streamVersion } } }),
    onChange: () => {},
  });
  poller.openTask("open");

  await poller.tick();
  await poller.tick();
  await poller.tick();
  await poller.tick();

  assert.equal(read, 3);
});
