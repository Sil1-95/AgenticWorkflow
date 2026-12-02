// What the person reads: short fingerprints, Windows paths, verification that has not run, and a role whose agent never came up.

import test from "node:test";
import assert from "node:assert/strict";
import { decisionPanel } from "../lib/controls.js";
import { detailOf } from "../lib/model.js";
import { diagnosticsOf } from "../lib/supervision.js";
import { rolesOf } from "../lib/roles.js";
import { displayPath, shortFingerprint } from "../lib/text.js";
import { acceptTask, binding, blockedTask, task } from "./fixtures.js";

const DIGEST = "3f9a0c1d2e4b5a6f7788990011223344556677889900aabbccddeeff00112233";

const work = (t) => detailOf(t).sections.find((s) => s.id === "work").markdown;

test("an implementation's fingerprint is shown by its digest, not by the kind written before it", () => {
  assert.equal(shortFingerprint(`git-worktree-sha256:${DIGEST}`), "3f9a0c1d2e4b");
  assert.equal(shortFingerprint(DIGEST), "3f9a0c1d2e4b");
  assert.equal(shortFingerprint(null), "");
  const accepted = acceptTask();
  const latest = { ...accepted.implementation.latest, fingerprint: `git-worktree-sha256:${DIGEST}` };
  const changed = { ...accepted, implementation: { ...accepted.implementation, latest } };
  // A fingerprint is technical identity: it is a diagnostic, not part of the work shown by default.
  assert.doesNotMatch(work(changed), /3f9a0c1d2e4b|fingerprint/);
  const row = diagnosticsOf(changed).find(([label]) => label === "Implementation revision");
  assert.match(row[1], /fingerprint 3f9a0c1d2e4b/);
  assert.doesNotMatch(row[1], /git-work/);
});

test("verification that has not run is said plainly, and as still to come while the task can run it", () => {
  assert.match(work(task()), /^- Verification: not run yet$/m);
  assert.match(work(task({ state: "blocked" })), /^- Verification: not run yet$/m);
  assert.match(work(task({ state: "cancelled" })), /^- Verification: not run$/m);
  assert.doesNotMatch(work(task()), /\(none\)/);
  const unrun = { ...acceptTask(), verification: { currency: "none", outcome: null, currentRunId: null, runs: [] } };
  assert.equal(decisionPanel(unrun).content.find((c) => c.heading === "Verification").text, "not run");
});

test("a Windows path is shown with one kind of separator and any other path as it is", () => {
  assert.equal(displayPath("C:/Dev/Projects/uploader"), "C:\\Dev\\Projects\\uploader");
  assert.equal(displayPath("C:\\Dev/mixed\\uploader"), "C:\\Dev\\mixed\\uploader");
  assert.equal(displayPath("//server/share/uploader"), "\\\\server\\share\\uploader");
  assert.equal(displayPath("\\\\server\\share/uploader"), "\\\\server\\share\\uploader");
  assert.equal(displayPath("/home/someone/uploader"), "/home/someone/uploader");
  assert.equal(displayPath(null), "");
});

test("a Primary whose agent never came up is not said to be resting", () => {
  const roles = (session) => [{ role: "primary", profile: "pi-local", materialized: true, session }];
  const bindings = [binding("primary", "pi-local", "pi", "llama/qwen")];
  const stopped = { ...blockedTask().operational, liveness: "not_live" };
  const blocked = (session) => blockedTask({ bindings, roles: roles(session), operational: stopped });
  const primary = (t) => rolesOf(t)[0].status;

  assert.equal(primary(blocked(null)), "Not started");
  assert.equal(primary({ ...blocked(null), state: "cancelled" }), "Never started");
  assert.equal(primary(blocked("abcdef1234567890")), "Resting", "a conversation that was started is kept for later");
  assert.equal(primary({ ...blocked("abcdef1234567890"), state: "completed" }), "Finished");
  assert.equal(primary(task({ bindings, roles: roles(null) })), "Active", "a running task whose agent is still starting");
});
