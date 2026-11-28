// A project's commands in the cockpit: where they stand is visible, all of them are shown before trust is asked, only the person's button records it, and saving never does.

import test from "node:test";
import assert from "node:assert/strict";
import { readdirSync, readFileSync } from "node:fs";
import { AwClient, explain, KIND, classifyError } from "../lib/aw.js";
import { newTaskContext, newTaskRequest, validateNewTask } from "../lib/forms.js";
import { needsTrust, REVIEW_BUTTON, reviewSections, trustStatus } from "../lib/trust.js";

const commands = (o = {}) => ({
  state: "untrusted",
  fingerprint: "sha256:aaaa",
  checks: [
    { command: "dotnet test App.sln", workingDirectory: null },
    { command: 'npm test -- "--grep=a b"', workingDirectory: "web" },
  ],
  agentCommands: ["dotnet build", "dotnet format"],
  agentRefusals: ["flutter pub"],
  problem: null,
  ...o,
});

const inspection = (review) => ({
  workspace: "C:/proj",
  workspaceExists: true,
  configState: "ready",
  problems: [],
  project: { toolchain: "dotnet", acceptance: "human", roles: { primary: "claude-default" }, executionStrategy: "adaptive", checks: [{}], writable: ["src"], protected: [] },
  profiles: [{ id: "claude-default", harness: "claude-code", model: null, reasoning: null, usable: true, problems: [] }],
  prerequisites: [],
  commands: review,
});

const form = { objective: "do", primary: "claude-default", acceptance: "human" };

const reply = (body, code = 0) => ({ code, stdout: JSON.stringify(body) + "\n", stderr: "" });

function client(answer) {
  const calls = [];
  const c = new AwClient({
    exec: async (program, args) => {
      calls.push(args);
      return answer(args);
    },
    writeFile: async () => {},
    awPath: "aw",
    requestDir: "C:/requests",
    newId: () => "id",
  });
  return { c, calls };
}

test("untrusted commands are said to be so, and hold up a new task with a message about them", () => {
  const status = trustStatus(commands());
  assert.equal(status.title, "Project commands: not trusted on this machine");
  assert.equal(status.review, true);
  assert.deepEqual(status.summary, ['Verification: dotnet test App.sln, npm test -- "--grep=a b"', "Agent command allowances: dotnet build, dotnet format"]);
  assert.equal(REVIEW_BUTTON, "Review and trust configured commands");

  const context = newTaskContext(inspection(commands()));
  assert.deepEqual(validateNewTask(context, form).map((e) => e.field), ["commands"]);
  assert.equal(newTaskRequest(context, form).ok, false);
});

test("the review lists every command with where it runs, every allowance and every added refusal", () => {
  assert.deepEqual(reviewSections(commands()), [
    { id: "checks", title: "Verification checks AgenticWorkflow runs", lines: ["dotnet test App.sln    (in the project folder)", 'npm test -- "--grep=a b"    (in web)'] },
    { id: "allowed", title: "Commands agents may run without asking, with any further arguments", lines: ["dotnet build", "dotnet format"] },
    { id: "refused", title: "Also refused to agents", lines: ["flutter pub"] },
  ]);
  const bare = reviewSections(commands({ checks: [], agentCommands: [], agentRefusals: [] }));
  assert.deepEqual(bare.map((s) => s.lines), [["None."], ["None beyond read-only Git inspection."]]);
});

test("a long list is shown whole", () => {
  const checks = Array.from({ length: 60 }, (_, i) => ({ command: `tool ${i} ${"x".repeat(300)}`, workingDirectory: null }));
  const lines = reviewSections(commands({ checks }))[0].lines;
  assert.equal(lines.length, 60);
  assert.ok(lines[59].startsWith(`tool 59 ${"x".repeat(300)}`));
});

test("trust names exactly the commands that were reviewed, and the status follows the answer", async () => {
  const { c, calls } = client(() => reply({ ok: true, workspace: "C:/proj", commands: commands({ state: "trusted" }), problems: [] }));
  const result = await c.trustCommands("C:/proj", "sha256:aaaa");
  assert.deepEqual(calls, [["project", "trust-commands", "--workspace", "C:/proj", "--fingerprint", "sha256:aaaa", "--yes", "--json"]]);
  assert.equal(result.ok, true);

  const status = trustStatus(result.value.commands);
  assert.equal(status.title, "Project commands: trusted on this machine");
  assert.deepEqual([status.review, status.summary], [false, []]);
  assert.deepEqual(validateNewTask(newTaskContext(inspection(result.value.commands)), form), []);
});

test("commands that changed meanwhile are not trusted and are to be reviewed again", async () => {
  const { c } = client(() => reply({ ok: false, workspace: "C:/proj", commands: commands({ fingerprint: "sha256:bbbb" }), problems: ["The project's commands are not the ones that were reviewed."] }, 13));
  const result = await c.trustCommands("C:/proj", "sha256:aaaa");
  assert.deepEqual([result.ok, result.error.code, result.error.kind], [false, "commands_changed", KIND.stale]);
});

test("any other refusal to trust is reported as one", async () => {
  const { c } = client(() => reply({ ok: false, workspace: "C:/proj", commands: null, problems: ["The command trust record could not be written."] }, 2));
  const result = await c.trustCommands("C:/proj", "sha256:aaaa");
  assert.deepEqual([result.error.code, result.error.kind], ["trust_refused", KIND.refused]);
  assert.match(explain(result.error), /could not be written/);
});

test("changed commands bring the project back to review required", () => {
  const changed = commands({ state: "changed" });
  assert.equal(needsTrust(changed), true);
  assert.equal(trustStatus(changed).title, "Project commands changed: review required");
  assert.deepEqual(validateNewTask(newTaskContext(inspection(changed)), form).map((e) => e.field), ["commands"]);
});

test("a project with nothing to trust, or no readable configuration, says nothing about it", () => {
  for (const review of [commands({ state: "not_required", checks: [], agentCommands: [] }), null, undefined]) {
    assert.equal(trustStatus(review), null);
    assert.deepEqual(validateNewTask(newTaskContext(inspection(review)), form), []);
  }
});

test("the controller's refusal is a refusal, with aw's explanation", () => {
  const error = classifyError("commands_not_trusted", "Review and trust them in the project settings.");
  assert.equal(error.kind, KIND.refused);
  assert.match(explain(error), /Review and trust them/);
});

test("saving or creating a configuration asks aw for no trust", async () => {
  const { c, calls } = client(() => reply({ ok: true, changed: true }));
  await c.updateProject("C:/proj", "f", {});
  await c.initProject("C:/proj", {});
  assert.deepEqual(calls.map((args) => args.slice(0, 2)), [["project", "update"], ["project", "init"]]);
});

test("only the button under the review records trust", () => {
  const root = new URL("../", import.meta.url);
  const sources = ["main.js", "ui.js", "driver.js", ...["lib", "screens"].flatMap((folder) => readdirSync(new URL(`${folder}/`, root)).map((name) => `${folder}/${name}`))];
  const uses = (pattern) => sources.flatMap((file) => [...readFileSync(new URL(file, root), "utf8").matchAll(pattern)].map(() => file));

  // One call of the client, in the one method the one button runs.
  assert.deepEqual(uses(/\.trustCommands\(/g), ["main.js"]);
  assert.deepEqual(uses(/\.confirmTrust\(/g), ["screens/trust.js"]);
  assert.match(readFileSync(new URL("screens/trust.js", root), "utf8"), /button\("trust-confirm",[^\n]*onClick: \(\) => view\.confirmTrust\(view\.cx\)/);
});
