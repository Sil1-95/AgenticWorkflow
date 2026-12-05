// What the cockpit says once an ACCEPT is recorded and its finalization did not finish, and when it will not send an answer the controller would refuse.
import test from "node:test";
import assert from "node:assert/strict";
import { answerRequest } from "../lib/commands.js";
import { decisionPanel } from "../lib/controls.js";
import { recordedOutcome } from "../lib/finalization.js";
import { GATE, WHAT_GATE, approvedWhatGate, clarifyTask } from "./fixtures.js";

const DONE = "Accepted.";
const unfinished = (needsPerson) => ({ taskId: "t", unfinishedFinalization: { needsPerson, conflictPath: null, detail: "Access to the path is denied." } });

test("a decision that was simply recorded is confirmed as before", () => {
  assert.deepEqual(recordedOutcome(DONE, { workScheduled: false }), { tone: "good", text: DONE });
});

test("an ACCEPT whose finalization is interrupted is told as recorded and pending, quietly and never as a refusal", () => {
  const told = recordedOutcome(DONE, unfinished(false));

  assert.equal(told.tone, "muted");
  assert.match(told.text, /^ACCEPT recorded\./);
  assert.match(told.text, /interrupted and is still pending; the task is not completed yet/);
  assert.match(told.text, /No action is required/);
  assert.match(told.text, /Access to the path is denied\./);
  assert.doesNotMatch(told.text, /refused|Nothing was recorded|needs you/i);
});

test("an ACCEPT whose finalization stopped at something only a person can resolve asks for attention and is still recorded", () => {
  const told = recordedOutcome(DONE, unfinished(true));

  assert.equal(told.tone, "attention");
  assert.match(told.text, /^ACCEPT recorded\./);
  assert.match(told.text, /stopped and needs you; the task is not completed yet\. Automatic retries have stopped/);
  assert.doesNotMatch(told.text, /refused|Nothing was recorded|No action is required/i);
});

const question = (status, recovery = null) => {
  const task = clarifyTask();
  task.gates = [approvedWhatGate(), ...task.gates];
  task.operational = { ...task.operational, whatFiles: { gateId: WHAT_GATE, status, differences: status === "current" ? [] : ["spec.md (changed)"] }, finalizationRecovery: recovery };
  return task;
};

test("a question whose approved WHAT still stands can be answered", () => {
  const task = question("current");

  assert.equal(answerRequest(task, "The first one.").ok, true);
  assert.equal(decisionPanel(task).staleNote ?? null, null);
});

for (const [status, why] of [["drifted", /The approved specification files changed/], ["unavailable", /The approved specification files cannot be checked/]]) {
  test(`an answer is not offered while the approved WHAT is ${status}, and the way upstream is named`, () => {
    const task = question(status);
    const refused = answerRequest(task, "The first one.");
    const panel = decisionPanel(task);

    assert.equal(refused.ok, false);
    assert.match(refused.reason, why);
    assert.match(refused.reason, /Restore the approved files, or abort/);
    assert.equal(panel.staleNote, refused.reason);
    assert.equal(panel.gateId ?? GATE, GATE);
  });
}

test("files that are only unreadable while the controller finishes a recovery do not stop an answer: it recovers first", () => {
  const task = question("unavailable", { owner: "another-run", accepted: true, needsPerson: false, completed: false });

  assert.equal(answerRequest(task, "The first one.").ok, true);
});
