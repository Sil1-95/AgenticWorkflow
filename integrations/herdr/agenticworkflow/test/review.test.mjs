// What changed in a WHAT or HOW proposal, as the decision panel shows it. The read model makes the review (the same one `aw status` prints); the cockpit only lays it out.
import test from "node:test";
import assert from "node:assert/strict";
import { approveRequest } from "../lib/commands.js";
import { decisionPanel } from "../lib/controls.js";
import { GATE, howTask, whatTask } from "./fixtures.js";

const section = (kind, path, capability, heading, body = "") => ({ kind, path, capability, heading, body });

const withReview = (task, review) => ({ ...task, operational: { ...task.operational, review: { gateId: GATE, ordinal: 1, reviewed: null, ...review } } });

const text = (panel) => panel.content.map((c) => `${c.heading}\n${c.text}`).join("\n\n");

const SPEC = "openspec/changes/aw-1/specs/uploader/spec.md";
const DESIGN = (cap) => `openspec/changes/aw-1/specs/${cap}/design.md`;
const DIFF = "@@ -1,2 +1,3 @@\n context\n-old line\n+new line";

test("a new WHAT shows a concise outline of what was written, and the whole files remain on demand", () => {
  const task = withReview(whatTask(), {
    stage: "WHAT",
    sections: [
      section("new_artifact", "openspec/changes/aw-1/proposal.md", null, "Proposal (why, and what changes)", "## Why\nbecause"),
      section("new_artifact", SPEC, "uploader", "New capability 'uploader': requirements it will have", "ADDED: Retry on failure"),
    ],
  });
  const panel = decisionPanel(task);
  const shown = text(panel);

  assert.match(shown, /What changed in this WHAT/);
  assert.match(shown, /Proposal \(why, and what changes\)/);
  assert.match(shown, /Capability: uploader/);
  assert.match(shown, /ADDED: Retry on failure/);
  assert.equal(panel.specifications[0].paths.length, 2);
  assert.ok(panel.specifications[0].paths.includes(SPEC));
});

test("an existing WHAT shows the change against the current specification and not what did not change", () => {
  const panel = decisionPanel(withReview(whatTask(), {
    stage: "WHAT",
    sections: [section("against_current", SPEC, "uploader", "Requirements of 'uploader' against the current specification", `MODIFIED: Retry\n${DIFF}`)],
  }));
  const shown = text(panel);

  assert.match(shown, /against the current specification/);
  assert.match(shown, /\+new line/);
  assert.match(shown, /-old line/);
});

test("a revised WHAT leads with what changed since the proposal the person decided, current truth after as context", () => {
  const panel = decisionPanel(withReview(whatTask(), {
    stage: "WHAT",
    ordinal: 2,
    reviewed: 1,
    sections: [
      section("against_current", SPEC, "uploader", "Requirements of 'uploader' against the current specification", "MODIFIED: Retry"),
      section("since_reviewed", SPEC, "uploader", "Changed since proposal 1", DIFF),
    ],
  }));
  const shown = text(panel);

  assert.match(shown, /This is proposal 2\. You decided proposal 1 before/);
  assert.ok(shown.indexOf("Changed since proposal 1") < shown.indexOf("against the current specification"));
  assert.equal((shown.match(/Capability: uploader/g) ?? []).length, 1);
});

test("a new HOW shows an outline of each new design", () => {
  const shown = text(decisionPanel(withReview(howTask(), {
    stage: "HOW",
    sections: [section("new_artifact", DESIGN("uploader"), "uploader", "New design of 'uploader' (it has no current design)", "12 line(s)\n  ## Approach  (4 line(s))")],
  })));

  assert.match(shown, /What changed in this HOW/);
  assert.match(shown, /New design of 'uploader'/);
  assert.match(shown, /## Approach {2}\(4 line\(s\)\)/);
});

test("an existing HOW shows the design change against the current design", () => {
  const shown = text(decisionPanel(withReview(howTask(), {
    stage: "HOW",
    sections: [section("against_current", DESIGN("uploader"), "uploader", "Design of 'uploader' against the current design (openspec/specs/uploader/design.md), which this becomes as written", DIFF)],
  })));

  assert.match(shown, /Capability: uploader/);
  assert.match(shown, /\+new line/);
});

test("a revised HOW leads with the change since the reviewed proposal", () => {
  const shown = text(decisionPanel(withReview(howTask(), {
    stage: "HOW",
    ordinal: 3,
    reviewed: 2,
    sections: [
      section("against_current", DESIGN("uploader"), "uploader", "Design of 'uploader' against the current design", "(the proposed design says what the current design says)"),
      section("since_reviewed", DESIGN("uploader"), "uploader", "Changed since proposal 2", DIFF),
    ],
  })));

  assert.match(shown, /You decided proposal 2 before/);
  assert.ok(shown.indexOf("Changed since proposal 2") < shown.indexOf("Design of 'uploader' against the current design"));
});

test("a multi-capability HOW is grouped by capability, each design its own section", () => {
  const panel = decisionPanel(withReview(howTask(), {
    stage: "HOW",
    sections: [
      section("against_current", DESIGN("auth"), "auth", "Design of 'auth' against the current design", "+ emits LoginSucceeded"),
      section("new_artifact", DESIGN("notifications"), "notifications", "New design of 'notifications' (it has no current design)", "async subscriber\nretry strategy"),
      section("reads", "openspec/specs/billing/design.md", null, "Read only: a current design this one depends on; it is checked, never changed"),
    ],
  }));
  const headings = panel.content.map((c) => c.heading);
  const auth = panel.content.find((c) => c.heading === "Capability: auth");
  const notifications = panel.content.find((c) => c.heading === "Capability: notifications");

  assert.ok(headings.includes("Capability: auth") && headings.includes("Capability: notifications"));
  assert.match(auth.text, /LoginSucceeded/);
  assert.doesNotMatch(auth.text, /retry strategy/);
  assert.match(notifications.text, /retry strategy/);
  assert.doesNotMatch(notifications.text, /LoginSucceeded/);
  assert.match(text(panel), /Read only: a current design this one depends on/);
});

test("the review is a view: approval still binds the gate, and file text is shown as written, never interpreted", () => {
  const task = withReview(whatTask(), {
    stage: "WHAT",
    sections: [section("against_current", SPEC, "uploader", "Requirements", "**not bold** ``` fence ```")],
  });
  const shown = text(decisionPanel(task));

  assert.match(shown, /\*\*not bold\*\*/);
  assert.equal(approveRequest(task).ok, true);
  assert.equal(approveRequest(task).request.gateId, GATE);
  assert.deepEqual(approveRequest(task).request, approveRequest(whatTask()).request);
});

test("no hashes or diagnostic identities reach the decision surface", () => {
  const shown = text(decisionPanel(withReview(howTask(), {
    stage: "HOW",
    sections: [section("against_current", DESIGN("uploader"), "uploader", "Design of 'uploader' against the current design", DIFF)],
  })));

  assert.doesNotMatch(shown, /sha256|textDigest|bytesDigest|contentHash|hash-how/);
});

test("a review of another gate, or none, adds nothing", () => {
  const other = { ...whatTask(), operational: { ...whatTask().operational, review: { gateId: "another", stage: "WHAT", ordinal: 1, reviewed: null, sections: [section("new_artifact", SPEC, "x", "X", "y")] } } };

  assert.doesNotMatch(text(decisionPanel(other)), /What changed in this/);
  assert.doesNotMatch(text(decisionPanel(whatTask())), /What changed in this/);
});

test("a section that belongs to no capability is headed once, not twice", () => {
  const panel = decisionPanel(withReview(whatTask(), {
    stage: "WHAT",
    sections: [section("new_artifact", "openspec/changes/aw-1/proposal.md", null, "Proposal (why, and what changes)", "## Why\nbecause")],
  }));
  const shown = text(panel);

  assert.equal(shown.split("Proposal (why, and what changes)").length - 1, 1);
  assert.match(shown, /because/);
});
