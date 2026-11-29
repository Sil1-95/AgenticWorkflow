import { test } from "node:test";
import assert from "node:assert/strict";

import { AwClient } from "../lib/aw.js";
import { acceptRequest, approveRequest, requestChangesRequest } from "../lib/commands.js";
import { decisionPanel } from "../lib/controls.js";
import { MAX_SHOWN, fileSections, specificationOf } from "../lib/specification.js";
import { GATE, TASK_ID, WHAT, acceptTask, whatTask } from "./fixtures.js";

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
  assert.deepEqual(panel.specification, { gateId: GATE, paths: PATHS });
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
  assert.deepEqual(current.specification, { gateId: "what-gate", paths: PATHS });
  assert.equal(acceptRequest(withFiles(task, "current", "what-gate")).ok, true);

  const drifted = withFiles(task, "drifted", "what-gate", [`${PATHS[1]} (changed)`]);
  assert.match(textOf(decisionPanel(drifted)), /cannot be accepted/);
  assert.equal(acceptRequest(drifted).ok, false);
  assert.equal(requestChangesRequest(drifted, "the requirement moved").ok, true);
});

test("a result without a WHAT offers no specification to read", () => {
  assert.equal(decisionPanel(acceptTask()).specification, null);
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
