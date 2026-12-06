// An approval that is legal for the workflow but known to be refused now (`operational.unavailableActions`) is shown disabled, with the controller's reason.
import test from "node:test";
import assert from "node:assert/strict";
import { actionAvailability, buildFromPanel, decisionPanel } from "../lib/controls.js";
import { approvedWhatGate, howTask, task } from "./fixtures.js";

const whatTask = () => {
  const what = task({ state: "awaiting_human", stage: "what", gates: [{ ...approvedWhatGate(), status: "pending", decision: null }] });
  what.pendingRequest = { ...howTask().pendingRequest, kind: "what_approval", gateId: what.gates[0].id };
  return what;
};

const COPY = { action: "approve", reason: "offered_specification_copy_unavailable", explanation: "The preserved copy of what WHAT proposal x offered cannot be read, so it was not approved. Nothing was recorded." };

test("an offered proposal nothing stands in the way of can be approved", () => {
  for (const target of [whatTask(), howTask()]) {
    const panel = decisionPanel(target);

    assert.ok(target.pendingRequest.allowedActions.includes("approve"));
    assert.equal(actionAvailability(target, panel).approve.enabled, true);
    assert.equal(buildFromPanel(target, panel, "approve", {}).ok, true);
  }
});

test("an approval the read model lists as unavailable stays legal but is disabled with its reason, and cannot be sent", () => {
  for (const target of [whatTask(), howTask()]) {
    target.operational.unavailableActions = [COPY];
    const panel = decisionPanel(target);

    assert.ok(target.pendingRequest.allowedActions.includes("approve"), "workflow legality is untouched");
    assert.ok(panel.actions.some((a) => a.id === "approve"), "still shown");
    assert.deepEqual(actionAvailability(target, panel).approve, { enabled: false, reason: COPY.explanation });
    assert.deepEqual(buildFromPanel(target, panel, "approve", {}), { ok: false, reason: COPY.explanation });
    assert.equal(actionAvailability(target, panel).request_changes.enabled, true, "sending it back stays possible");
    assert.equal(actionAvailability(target, panel).abort.enabled, true);
  }
});

test("files the read model says changed disable the approval too, and restoring them enables it again", () => {
  for (const [target, field, gate] of [[whatTask(), "whatFiles", (t) => t.gates[0]], [howTask(), "howFiles", (t) => t.gates[1]]]) {
    target.operational[field] = { gateId: gate(target).id, status: "drifted", differences: ["file changed"] };
    const drifted = actionAvailability(target, decisionPanel(target)).approve;

    assert.equal(drifted.enabled, false);
    assert.match(drifted.reason, /changed after this was offered/);

    target.operational[field] = { gateId: gate(target).id, status: "current", differences: [] };
    target.operational.unavailableActions = [];
    assert.equal(actionAvailability(target, decisionPanel(target)).approve.enabled, true);
  }
});
