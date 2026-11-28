// The Primary and the Worker as the cockpit shows them, and what a BLOCKED task with a resumable agent offers.

import test from "node:test";
import assert from "node:assert/strict";
import { blockedAgentNote, recoveryPanel } from "../lib/controls.js";
import { detailOf, rowOf } from "../lib/model.js";
import { activeHarness } from "../lib/native.js";
import { rolesOf } from "../lib/roles.js";
import { binding, blockedTask, summary, task } from "./fixtures.js";

const primary = binding("primary", "claude-strong", "claude-code", "opus", "high");
const worker = binding("worker", "pi-small", "pi", "local/qwen", "low");

const delegation = (o = {}) => ({ semanticOrdinal: 1, primaryProfile: "claude-strong", workerProfile: "pi-small", origin: "adaptive", reasonCategory: "specialization", reason: "why", brief: "Add the retry to Uploader.", turn: 1, isActive: true, handbackReason: null, ...o });

const roles = (workerStarted) => [
  { role: "primary", profile: "claude-strong", materialized: true },
  { role: "worker", profile: "pi-small", materialized: workerStarted },
];

const composed = (o = {}) => task({ bindings: [worker, primary], executionStrategy: "adaptive", executor: "primary", roles: roles(false), delegations: [], ...o });

const section = (t, id) => detailOf(t).sections.find((s) => s.id === id).markdown;

test("the Primary is listed first, and a selected Worker that never started says so", () => {
  const [first, second] = rolesOf(composed());
  assert.deepEqual([first.label, first.status], ["Primary", "Active"]);
  assert.deepEqual([second.label, second.profileId, second.status], ["Worker", "pi-small", "Not started"]);
  assert.equal(rolesOf(composed({ roles: roles(true) }))[1].status, "Resting");
  const row = rowOf(summary({ bindings: [{ role: "worker", profile: "pi-small", harness: "pi" }, { role: "primary", profile: "claude-strong", harness: "claude-code" }] }));
  assert.equal(row.agents, "Primary: claude-strong · Claude Code", "the list never suggests that a selected role runs");
});

test("whose turn the work is is said only once there is more than the Primary, and the card shows that conversation's harness", () => {
  const alone = composed();
  assert.doesNotMatch(section(alone, "work"), /Execution:/);
  assert.equal(activeHarness(alone), "claude-code");

  assert.match(section(composed({ executionStrategy: "delegate_execution" }), "work"), /Execution: not delegated yet; a Worker/);

  const executing = composed({ executor: "worker", delegations: [delegation()] });
  assert.match(section(executing, "work"), /delegated to the Worker \(`pi-small`\) — Add the retry/);
  assert.equal(activeHarness(executing), "pi");

  const returned = composed({ delegations: [delegation({ isActive: false, handbackReason: "needs a migration" })] });
  assert.match(section(returned, "work"), /with the Primary; the Worker handed it back — needs a migration/);
  assert.equal(activeHarness(returned), "claude-code");
});

test("a resumable BLOCKED task offers Resume workflow", () => {
  const actions = recoveryPanel(blockedTask()).actions;
  assert.deepEqual(actions.map((a) => a.label), ["Resume workflow", "Abort task"]);
  assert.deepEqual(actions[0].build(blockedTask()).request.operation, "continue_task");
});

test("an agent that finished a turn while the workflow is BLOCKED is said to have changed nothing", () => {
  assert.equal(blockedAgentNote(blockedTask(), [{ state: "done" }]), "Agent turn finished without a workflow status signal. Workflow remains blocked.");
  assert.equal(blockedAgentNote(blockedTask(), [{ state: "idle" }, { state: null }]), "Agent turn finished without a workflow status signal. Workflow remains blocked.");
  assert.match(blockedAgentNote(blockedTask(), [{ state: "working" }]), /nothing it does there is recorded until you resume/);
});

test("a Worker that could not be started is explained by its own reason, in full, and never as an agent at work or a missing signal", () => {
  const reason = `worker_unavailable: the Worker (profile 'pi-small') could not be started, so no delegation was recorded: ${"the model server did not answer. ".repeat(12)}Resume the workflow once it does.`;
  const t = blockedTask({ stage: "implement", stageReason: "initial_implementation", block: { kind: "recoverable_continuation", reason } });
  const detail = detailOf(t);
  assert.equal(detail.stageReason, "Nothing is running: the task is BLOCKED.");
  assert.match(detail.block.text, /^The Worker could not be started/);
  assert.equal(recoveryPanel(t).reason, reason);
  assert.equal(blockedAgentNote(t, [{ state: "done" }]), null);
  assert.match(blockedAgentNote(t, [{ state: "working" }]), /nothing it does there is recorded/);
});

test("no BLOCKED task claims that an agent is implementing or revising", () => {
  const failed = blockedTask({ stage: "implement", stageReason: "verification_failed", verification: { outcome: "failed", currency: "current", currentRunId: null, runs: [] }, review: { status: "changes_required" }, proof: { status: "failed" } });
  const detail = detailOf(failed);
  assert.doesNotMatch([detail.stageReason, ...detail.notices.map((n) => n.text)].join("\n"), /agent is/i);
});

test("nothing is said about an agent when there is no agent or nothing to resume", () => {
  assert.equal(blockedAgentNote(blockedTask(), []), null);
  assert.equal(blockedAgentNote(blockedTask({ recovery: { actions: ["abort"], pendingWork: null } }), [{ state: "done" }]), null);
  assert.equal(blockedAgentNote(task(), [{ state: "done" }]), null);
});
