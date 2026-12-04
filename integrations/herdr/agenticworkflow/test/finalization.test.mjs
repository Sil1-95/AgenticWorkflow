// What accepting does to the specifications: shown in the ACCEPT decision, and named by the acceptance.
import test from "node:test";
import assert from "node:assert/strict";
import { acceptRequest } from "../lib/commands.js";
import { decisionPanel, buildFromPanel } from "../lib/controls.js";
import { finalizationText } from "../lib/finalization.js";
import { diagnosticsOf } from "../lib/supervision.js";
import { GATE, IMPL, RUN, SEM, TASK_ID, acceptTask } from "./fixtures.js";

const FINGERPRINT = `finalization-sha256:${"a".repeat(64)}`;

const finalization = (o = {}) => ({
  status: "ready",
  fingerprint: FINGERPRINT,
  change: "openspec/changes/aw-1",
  files: [
    { path: "openspec/specs/uploader/design.md", capability: "uploader", role: "how", action: "replace" },
    { path: "openspec/specs/uploader/spec.md", capability: "uploader", role: "what", action: "replace" },
    { path: "openspec/specs/billing/spec.md", capability: "billing", role: "what", action: "create" },
  ],
  archiveTo: "openspec/changes/archive/aw-1",
  unaffected: ["openspec/specs/other/spec.md"],
  unaffectedCount: 1,
  blockers: [],
  ...o,
});

const withFinalization = (o) => {
  const task = acceptTask();
  task.operational.finalization = finalization(o);
  return task;
};

test("the ACCEPT decision says what will be promoted, created, archived and left alone, before anything else", () => {
  const panel = decisionPanel(withFinalization());
  const first = panel.content[0];

  assert.equal(first.heading, "On ACCEPT");
  assert.match(first.text, /the controller finalizes the specifications \(no agent does\)/);
  assert.match(first.text, /- Replace the current HOW: openspec\/specs\/uploader\/design\.md/);
  assert.match(first.text, /- Replace the current WHAT: openspec\/specs\/uploader\/spec\.md/);
  assert.match(first.text, /- Create the current WHAT: openspec\/specs\/billing\/spec\.md/);
  assert.match(first.text, /- Archive the change: openspec\/changes\/aw-1 -> openspec\/changes\/archive\/aw-1/);
  assert.match(first.text, /- 1 other current specification file is not touched\./);
  assert.doesNotMatch(first.text, /sha256/);
});

test("a task without a specification change shows no finalization", () => {
  const panel = decisionPanel(acceptTask());

  assert.equal(panel.content.some((s) => s.heading === "On ACCEPT"), false);
  assert.equal(finalizationText(null), null);
});

test("accepting names the finalization it was shown, and only then", () => {
  const request = acceptRequest(withFinalization()).request;

  assert.deepEqual(request, { operation: "accept", taskId: TASK_ID, gateId: GATE, semanticRevisionId: SEM, implementationRevisionId: IMPL, verificationRunId: RUN, finalization: FINGERPRINT });
  assert.equal("finalization" in acceptRequest(acceptTask()).request, false);

  const panel = decisionPanel(withFinalization());
  assert.equal(buildFromPanel(withFinalization(), panel, "accept").request.finalization, FINGERPRINT);
});

test("a finalization that cannot proceed says why and cannot be accepted", () => {
  const blocked = withFinalization({ status: "blocked", blockers: ["'openspec/specs/uploader/spec.md' exists, but the approved WHAT was not written against it."] });
  const panel = decisionPanel(blocked);

  assert.match(panel.content[0].text, /Accepting is blocked/);
  assert.match(panel.content[0].text, /was not written against it/);
  assert.equal(acceptRequest(blocked).ok, false);
  assert.match(acceptRequest(blocked).reason, /cannot finalize the specifications/);
  assert.equal(buildFromPanel(blocked, panel, "request_changes", { feedback: "rebase it" }).ok, true);
});

test("the fingerprint is a diagnostic, not part of the decision", () => {
  const rows = diagnosticsOf(withFinalization());

  assert.deepEqual(rows.find(([label]) => label === "Finalization"), ["Finalization", FINGERPRINT]);
  assert.equal(diagnosticsOf(acceptTask()).some(([label]) => label === "Finalization"), false);
});

test("a run configured without acceptance says why its ACCEPT is required, and still names the preview", () => {
  const escalated = withFinalization({ acceptanceEscalated: true });
  const text = decisionPanel(escalated).content[0].text;

  assert.match(text, /configured without acceptance\. Your ACCEPT is required anyway/);
  assert.equal(acceptRequest(escalated).request.finalization, FINGERPRINT);
  assert.doesNotMatch(finalizationText(finalization()), /configured without acceptance/);
});

test("a HOW over several capabilities lists each capability design separately", () => {
  const text = finalizationText(finalization({
    files: [
      { path: "openspec/specs/billing/design.md", capability: "billing", role: "how", action: "create" },
      { path: "openspec/specs/uploader/design.md", capability: "uploader", role: "how", action: "replace" },
    ],
  }));

  assert.match(text, /- Create the current HOW: openspec\/specs\/billing\/design\.md/);
  assert.match(text, /- Replace the current HOW: openspec\/specs\/uploader\/design\.md/);
});

// ---- interrupted finalization ------------------------------------------------------------------------------------------------

import { movedBackNotices } from "../lib/model.js";
import { recoveryText } from "../lib/finalization.js";

const withRecovery = (recovery) => {
  const task = acceptTask();
  task.operational.finalization = null;
  task.operational.finalizationRecovery = { owner: TASK_ID, accepted: true, needsPerson: false, ...recovery };
  return task;
};

test("an interrupted finalization heads the task and says the specifications cannot be trusted yet, without any half-applied file", () => {
  const task = withRecovery({});
  const notice = movedBackNotices(task)[0];

  assert.equal(notice.id, "finalization_recovery");
  assert.match(notice.text, /Specification finalization was interrupted\./);
  assert.match(notice.text, /Current specification files are not authoritative yet\./);
  assert.match(notice.text, /finishes recovery by itself/);
  assert.match(notice.text, new RegExp(`Owner: ${TASK_ID}`));
  assert.doesNotMatch(notice.text, /Conflicting file/);

  const panel = decisionPanel(task);
  assert.equal(panel.content[0].heading, "Specifications unavailable");
  assert.ok(!panel.content.some((s) => s.heading === "On ACCEPT"));
});

test("a conflict says that automatic recovery stopped and names the file", () => {
  const text = recoveryText({ owner: TASK_ID, accepted: true, needsPerson: true, conflictPath: "openspec/specs/a/spec.md", conflict: "It holds neither version." });

  assert.match(text, /Automatic recovery stopped and needs you\./);
  assert.match(text, /Conflicting file: openspec\/specs\/a\/spec\.md/);
  assert.match(movedBackNotices(withRecovery({ needsPerson: true, conflictPath: "x" }))[0].title, /needs you/);
});

test("no notice appears when nothing was interrupted", () => {
  assert.ok(!movedBackNotices(acceptTask()).some((n) => n.id === "finalization_recovery"));
});

test("while finalization is interrupted the panel does not repeat that the files cannot be checked", () => {
  const panel = decisionPanel(withRecovery({}));

  assert.ok(!panel.content.some((s) => /Project files$|^Warning: approved files$/.test(s.heading)));
});

// ---- the person's ACCEPT stands while the finalization is interrupted -----------------------------------------------------------

import { detailOf, rowOf, sortRows } from "../lib/model.js";

/** What the read model says once the ACCEPT is recorded and the task is not completed: running, accepted, asking for nothing. */
const acceptedInterrupted = (recovery = {}) => {
  const task = withRecovery({ accepted: true, ...recovery });
  task.state = "running";
  task.stage = "accept";
  task.stageReason = "accepted_awaiting_completion";
  task.pendingRequest = null;
  task.completion = { ...task.completion, accept: "accepted", acceptGateId: null };
  return task;
};

test("once ACCEPT is recorded the task is not asking for ACCEPT again, and says that the decision stands", () => {
  const task = acceptedInterrupted();
  const notice = movedBackNotices(task)[0];

  assert.equal(notice.title, "Accepted — finalization interrupted");
  assert.match(notice.text, /Your ACCEPT is already recorded\./);
  assert.match(notice.text, /temporarily unavailable while AgenticWorkflow finishes the accepted finalization/);
  assert.match(notice.text, /Recovery will resume automatically before further work proceeds\./);
  assert.doesNotMatch(notice.text, /Owner:|Needs you|ACCEPT the result/);
  assert.equal(decisionPanel(task), null);      // no second ACCEPT, no request changes, no abort against the accepted gate
});

test("a task whose ACCEPT stands is shown as finalizing, not as needing the person", () => {
  const task = acceptedInterrupted();
  const detail = detailOf(task);

  assert.equal(detail.tone, "working");
  assert.equal(detail.status, "Accepted — finalizing");
  assert.match(detail.stageReason, /Your ACCEPT is recorded/);
  assert.doesNotMatch(detail.stageReason, /waiting for your/);

  const row = rowOf({ taskId: TASK_ID, readable: true, intent: "x", state: "running", stage: "accept", stageReason: "accepted_awaiting_completion", pendingRequest: null, bindings: [] });
  assert.equal(row.tone, "working");
  assert.equal(row.status, "Accepted — finalizing");
  assert.equal(row.pending, null);
  assert.equal(sortRows([row, { ...row, tone: "attention" }])[0].tone, "attention");
});

test("only a recovery conflict makes an accepted task need the person, and it names the file", () => {
  const task = acceptedInterrupted({ needsPerson: true, conflictPath: "openspec/specs/a/spec.md", conflict: "It holds neither version." });
  const notice = movedBackNotices(task)[0];

  assert.equal(detailOf(task).tone, "attention");
  assert.equal(notice.title, "Accepted — recovery needs you");
  assert.match(notice.text, /Your ACCEPT is already recorded, but current specification files cannot be treated as authoritative/);
  assert.match(notice.text, /^Conflict: openspec\/specs\/a\/spec\.md$/m);
  assert.equal(decisionPanel(task), null);      // no new recovery button either
});

test("another task of the same workspace is told the specifications are unavailable, naming its owner", () => {
  const task = acceptTask();
  task.operational.finalization = null;
  task.operational.finalizationRecovery = { owner: "other-run", accepted: true, needsPerson: false };

  const notice = movedBackNotices(task)[0];

  assert.equal(notice.title, "Specifications temporarily unavailable");
  assert.match(notice.text, /Owner: other-run/);
});

test("a recovered and completed task carries no recovery notice and is done", () => {
  const task = acceptedInterrupted();
  task.operational.finalizationRecovery = null;
  task.state = "completed";
  task.stageReason = "terminal";

  assert.ok(!movedBackNotices(task).some((n) => n.id === "finalization_recovery"));
  assert.equal(detailOf(task).tone, "done");
  assert.equal(detailOf(task).status, "Completed");
});

test("a task whose ACCEPT stands is not called stale because its files are being finalized", async () => {
  const { artifactsOf, whyOf } = await import("../lib/supervision.js");
  const task = acceptedInterrupted();
  task.operational.whatFiles = { gateId: GATE, status: "unavailable", differences: ["the specification files could not be read"] };
  const what = artifactsOf(task).find((a) => a.stage === "what");

  assert.notEqual(what?.standing, "stale");
  assert.ok(!JSON.stringify(whyOf(task)).includes("changed since"));
});
