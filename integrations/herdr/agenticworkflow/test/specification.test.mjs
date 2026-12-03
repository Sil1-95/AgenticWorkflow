import { test } from "node:test";
import assert from "node:assert/strict";

import { AwClient } from "../lib/aw.js";
import { acceptRequest, approveRequest, requestChangesRequest } from "../lib/commands.js";
import { decisionPanel } from "../lib/controls.js";
import { MAX_SHOWN, fileSections, specificationOf } from "../lib/specification.js";
import { GATE, HOW, TASK_ID, WHAT, WHAT_GATE, acceptTask, approvedWhatGate, howTask, whatTask } from "./fixtures.js";

const PATHS = WHAT.artifacts.map((a) => a.path);

const withFiles = (task, status, gateId = GATE, differences = []) => ({ ...task, operational: { ...task.operational, whatFiles: { gateId, status, differences } } });

const textOf = (panel) => panel.content.map((c) => `${c.heading}\n${c.text}`).join("\n");

test("the WHAT panel shows the decisions and the bound files, never the specification", () => {
  const panel = decisionPanel(withFiles(whatTask(), "current"));
  const text = textOf(panel);
  assert.match(text, /Retry failed uploads/);
  assert.match(text, /Retry 3 times\?/);
  assert.match(text, /What Changes/);
  for (const path of PATHS) assert.ok(text.includes(path), path);
  assert.match(text, /change specification/);
  assert.match(text, /say what is named here/);
  assert.equal(panel.staleNote, null);
  assert.deepEqual(panel.specifications, [{ gateId: GATE, stage: "what", noun: "specification files", paths: PATHS }]);
  assert.deepEqual(panel.actions.map((a) => a.id), ["approve", "request_changes", "abort"]);
});

test("files that changed or cannot be checked are said and cannot be approved, only sent back", () => {
  for (const status of ["drifted", "unavailable"]) {
    const task = withFiles(whatTask(), status, GATE, [`${PATHS[1]} (changed)`]);
    const panel = decisionPanel(task);
    assert.match(textOf(panel), /\(changed\)/);
    assert.ok(panel.staleNote);
    assert.equal(approveRequest(task).ok, false);
    assert.equal(requestChangesRequest(task, "propose it again").ok, true);
  }
});

test("a comparison of another gate's files says nothing about this one", () => {
  const task = withFiles(whatTask(), "drifted", "another-gate");
  assert.equal(decisionPanel(task).staleNote, null);
  assert.equal(approveRequest(task).ok, true);
});

test("a result is shown with its approved WHAT and is not accepted once those files drifted", () => {
  const base = acceptTask();
  const approved = { ...whatTask().gates[0], id: "what-gate", status: "approved" };
  const task = { ...base, gates: [approved, ...base.gates] };
  const current = decisionPanel(withFiles(task, "current", "what-gate"));
  assert.match(textOf(current), /Approved WHAT: Decisions/);
  assert.deepEqual(current.specifications.map((s) => [s.gateId, s.paths]), [["what-gate", PATHS]]);
  assert.equal(acceptRequest(withFiles(task, "current", "what-gate")).ok, true);

  const drifted = withFiles(task, "drifted", "what-gate", [`${PATHS[1]} (changed)`]);
  assert.match(textOf(decisionPanel(drifted)), /cannot be accepted/);
  assert.equal(acceptRequest(drifted).ok, false);
  assert.equal(requestChangesRequest(drifted, "the requirement moved").ok, true);
});

const DESIGNS = HOW.artifacts.map((a) => a.path);

/** The design pending, with how its own files and those of its WHAT compare with the project's. */
const designed = (how = "current", what = "current") => {
  const task = howTask();
  return {
    ...task,
    operational: { ...task.operational, howFiles: { gateId: GATE, status: how, differences: how === "current" ? [] : [`${DESIGNS[0]} (changed)`] }, whatFiles: { gateId: WHAT_GATE, status: what, differences: what === "current" ? [] : [`${PATHS[1]} (changed)`] } },
  };
};

test("the HOW panel shows the decisions, the approved WHAT it belongs to and the bound files, never the design", () => {
  const panel = decisionPanel(designed());
  const text = textOf(panel);
  assert.equal(panel.title, "Decide the HOW");
  assert.match(text, /Back off exponentially\?/);
  assert.match(text, /Approach/);
  assert.match(text, /The approved WHAT of this change./);
  assert.doesNotMatch(text, /what-sha256|eeeeeeee/);
  assert.match(text, /belongs to exactly that approval/);
  assert.match(text, /Design files an approval binds/);
  assert.match(text, /change design/);
  assert.match(text, /current design/);
  for (const path of DESIGNS) assert.ok(text.includes(path), path);
  assert.match(text, /say what is named here/);
  assert.equal(panel.staleNote, null);
  assert.deepEqual(panel.specifications, [{ gateId: GATE, stage: "how", noun: "design files", paths: DESIGNS }]);
  assert.deepEqual(panel.actions.map((a) => a.id), ["approve", "request_changes", "abort"]);
  assert.equal(approveRequest(designed()).ok, true);
});

test("a design cannot be approved once its files or those of its approved WHAT drifted or cannot be checked", () => {
  for (const [how, what, said] of [["drifted", "current", /design files changed/], ["unavailable", "current", /design files cannot be checked/], ["current", "drifted", /approved WHAT changed/], ["current", "unavailable", /approved WHAT cannot be checked/]]) {
    const task = designed(how, what);
    assert.match(decisionPanel(task).staleNote, said);
    assert.match(textOf(decisionPanel(task)), /\(changed\)/);
    assert.equal(approveRequest(task).ok, false, `${how}/${what}`);
    assert.equal(requestChangesRequest(task, "propose it again").ok, true);
  }
});

test("a design whose WHAT approval no longer stands says so", () => {
  const task = designed();
  task.gates[0] = approvedWhatGate({ status: "invalidated" });
  assert.match(textOf(decisionPanel(task)), /no longer stands/);
});

test("a design made without a WHAT shows the intent it answers and names no WHAT", () => {
  const alone = (status) => {
    const task = howTask();
    const gate = { ...task.gates[1], how: { ...HOW, whatBasis: null } };
    return { ...task, gates: [gate], operational: { ...task.operational, howFiles: { gateId: GATE, status, differences: [] } } };
  };

  const panel = decisionPanel(alone("current"));
  const text = textOf(panel);
  assert.match(text, /Designed against\nSemantic intent revision 1/);
  assert.match(text, /No WHAT specification was in force/);
  assert.doesNotMatch(text, /what-sha256|approved WHAT/);
  assert.deepEqual(panel.specifications, [{ gateId: GATE, stage: "how", noun: "design files", paths: DESIGNS }]);
  assert.equal(panel.staleNote, null);
  assert.equal(approveRequest(alone("current")).ok, true);

  assert.match(decisionPanel(alone("drifted")).staleNote, /design files changed/);
  assert.equal(approveRequest(alone("drifted")).ok, false);
});

test("a result is shown with its approved HOW, both file sets can be read, and a drifted design is not accepted", () => {
  const base = acceptTask();
  const design = { ...howTask().gates[1], id: "how-gate", status: "approved" };
  const task = { ...base, gates: [approvedWhatGate(), design, ...base.gates] };
  const compared = (status) => ({ ...task, operational: { ...task.operational, whatFiles: { gateId: WHAT_GATE, status: "current", differences: [] }, howFiles: { gateId: "how-gate", status, differences: [] } } });

  const current = decisionPanel(compared("current"));
  assert.match(textOf(current), /Approved HOW: Decisions/);
  assert.deepEqual(current.specifications.map((s) => [s.stage, s.gateId, s.paths]), [["what", WHAT_GATE, PATHS], ["how", "how-gate", DESIGNS]]);
  assert.equal(acceptRequest(compared("current")).ok, true);

  assert.match(textOf(decisionPanel(compared("drifted"))), /approved design files changed/);
  assert.equal(acceptRequest(compared("drifted")).ok, false);
  assert.equal(requestChangesRequest(compared("drifted"), "the design moved").ok, true);
});

test("a result without a WHAT offers no specification to read", () => {
  assert.deepEqual(decisionPanel(acceptTask()).specifications, []);
  assert.equal(specificationOf(null), null);
});

test("files are shown as Markdown, other files as written, and a long one says that it was cut", () => {
  const [markdown, yaml, long, failed] = fileSections([
    { path: "a/proposal.md", text: "## Why" },
    { path: "a/.openspec.yaml", text: "schema: spec-driven" },
    { path: "a/specs/x/spec.md", text: "x".repeat(MAX_SHOWN + 1) },
    { path: "a/specs/y/spec.md", error: "unavailable" },
  ]);
  assert.equal(markdown.text, "## Why");
  assert.equal(yaml.text, "```\nschema: spec-driven\n```");
  assert.ok(long.text.length < MAX_SHOWN + 300);
  assert.match(long.text, /Cut here for display/);
  assert.equal(failed.text, "unavailable");
});

test("a file of a gate is read through aw spec show, with its text or aw's own refusal", async () => {
  const calls = [];
  let reply = { code: 0, stdout: "## Why\n", stderr: "" };
  const client = new AwClient({ exec: async (program, args) => (calls.push(args), reply), writeFile: async () => {}, awPath: "aw", requestDir: "x", newId: () => "1" });

  assert.deepEqual(await client.showSpecification(TASK_ID, GATE, PATHS[0]), { ok: true, value: "## Why\n" });
  assert.deepEqual(calls[0], ["spec", "show", TASK_ID, "--gate", GATE, "--artifact", PATHS[0]]);

  reply = { code: 4, stdout: "", stderr: "PRESERVED COPY UNAVAILABLE: gone." };
  const failed = await client.showSpecification(TASK_ID, GATE, PATHS[0]);
  assert.equal(failed.ok, false);
  assert.match(failed.error.message, /PRESERVED COPY UNAVAILABLE/);
});
