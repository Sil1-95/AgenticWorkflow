// The supervision surface: Current / Work / History, what needs the person, why the workflow is where it is, WHAT/HOW and assurance summaries, and what stays out of sight.

import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";

import { decisionPanel } from "../lib/controls.js";
import { authorityTitleOf } from "../lib/finalization.js";
import { movedBackNotices } from "../lib/model.js";
import { CONTEXT_PARTS, newContext, readContextPage, readLabel } from "../lib/task-context.js";
import {
  DEFAULT_TAB,
  HISTORY_PAGE,
  TABS,
  APPROVED_FILES_HEADING,
  UNPROMOTED_FILES_HEADING,
  artifactsOf,
  fileLines,
  assignmentOf,
  assuranceOf,
  attentionOf,
  diagnosticsOf,
  findingsOf,
  historyOf,
  historyWindow,
  nowLineOf,
  implementationSummary,
  standingText,
  titleOf,
  whyOf,
} from "../lib/supervision.js";
import { GATE, HOW, IMPL, RUN, SEM, TASK_ID, WHAT, WHAT_GATE, acceptTask, approvedWhatGate, blockedTask, howTask, task, whatTask } from "./fixtures.js";

const by = (rows, label) => rows.find((r) => r.label === label);
const assurance = (t) => ({ verification: by(assuranceOf(t), "Verification"), review: by(assuranceOf(t), "Review"), proof: by(assuranceOf(t), "Proof") });
const factTexts = (t) => whyOf(t).facts.map((f) => f.text);

const contract = { id: "c", contentHash: "contract-hash-9", semanticOrdinal: 1, isCurrent: true, rationale: "r", turn: 1, session: null, claims: [{ id: "c1", statement: "retries 3 times", acceptanceCriterion: "x", evidence: [] }] };
const proof = (status, verdict, extra = {}) => ({
  status, isDue: false, isContractMissing: false, isSatisfied: false, proverProfile: "prover", currentProofId: "p", contracts: [contract],
  rounds: [{ id: "p", round: 1, contractId: "c", contractHash: "h", verdict, isCurrent: true, summary: "claim c1 not shown", recordedAt: "2026-01-01T10:06:00Z", reportHash: "report-hash-7", claims: [{ claimId: "c1", verdict, summary: "only 2 retries", evidence: [] }] }],
  ...extra,
});
const proofBlocked = (kind, status, verdict) => task({ state: "blocked", stage: "prove", stageReason: "prove_due", block: { kind, reason: "x" }, recovery: { actions: ["continue", "abort"], pendingWork: null }, proof: proof(status, verdict) });

// ---- navigation --------------------------------------------------------------------------------------------------------------------

test("a task is read through Current, Work and History, and opens on Current", () => {
  assert.deepEqual(TABS.map((t) => t.label), ["Current", "Work", "History"]);
  assert.equal(DEFAULT_TAB, "current");
  assert.equal(TABS[0].id, DEFAULT_TAB);
});

test("the heading is a short title; the whole task is still there to open", () => {
  const long = `Add a retry to the uploader. ${"It must back off exponentially and log each attempt. ".repeat(200)}`;
  const head = titleOf(long);
  assert.equal(head.title, "Add a retry to the uploader.");
  assert.equal(head.hasMore, true);
  assert.equal(head.full, long.trim());

  const short = titleOf("Fix the typo");
  assert.deepEqual([short.title, short.hasMore], ["Fix the typo", false]);
  assert.ok(titleOf("x".repeat(500)).title.length <= 90);
  assert.equal(titleOf("# Heading\nbody").title, "Heading");
});

// ---- what needs the person ---------------------------------------------------------------------------------------------------------

test("a decision says what is asked, why and what it applies to", () => {
  const what = attentionOf(whatTask());
  assert.equal(what.title, "Decide the WHAT");
  assert.match(what.why, /Nothing is designed or implemented until the WHAT is approved/);
  assert.match(what.appliesTo, /Retry failed uploads.*semantic revision 1/);

  assert.match(attentionOf(howTask()).why, /Nothing is implemented until the HOW is approved/);
  assert.equal(attentionOf(acceptTask()).title, "ACCEPT the result");
  assert.match(attentionOf(acceptTask()).why, /completes only when you ACCEPT/);
  assert.equal(attentionOf(task({ state: "awaiting_human", pendingRequest: { kind: "native_agent_interaction", gateId: null, allowedActions: [] } })).title, "Needs you in the agent's session");
  assert.equal(attentionOf(task()), null, "a running task asks nothing");
});

test("a blocked task needs the person, and a proof stop is named as the controller names it", () => {
  assert.equal(attentionOf(blockedTask()).title, "BLOCKED");
  assert.match(attentionOf(blockedTask()).why, /interrupted/);
  assert.equal(attentionOf(proofBlocked("proof_unresolved", "failed", "fail")).title, "PROOF STILL FAILING");
});

test("the decision buttons are still the controller's own offer, unchanged", () => {
  const panel = decisionPanel(whatTask());
  assert.deepEqual(panel.actions.map((a) => a.id), ["approve", "request_changes", "abort"]);
});

// ---- why is the workflow here -----------------------------------------------------------------------------------------------------

test("why: approvals, authorization and verification are told in the order they happened", () => {
  const t = acceptTask({
    gates: [approvedWhatGate(), ...acceptTask().gates],
    requirements: { ...acceptTask().requirements, how: { origin: "none", satisfied: false } },
  });
  const facts = factTexts(t);
  assert.deepEqual(facts.slice(0, 4), ["WHAT approved", "Implementation authorized", "Verification passed", "Awaiting your decision: accept the result"]);
  assert.match(whyOf(t).headline, /verified and waiting for your ACCEPT/);
});

test("why: a HOW awaiting approval follows an approved WHAT", () => {
  const facts = factTexts(howTask({ requirements: { ...howTask().requirements, how: { origin: "human", satisfied: false } } }));
  assert.ok(facts.indexOf("WHAT approved") < facts.indexOf("Awaiting your approval for the HOW"));
  assert.ok(!facts.includes("Implementation authorized"), "nothing is implemented before the HOW is approved");
});

test("why: formal proof, review and the Proof Contract each explain a position", () => {
  const owed = task({ stageReason: "proof_contract_owed", requirements: { ...task().requirements, prove: { origin: "human", satisfied: false } }, proof: { ...task().proof, isContractMissing: true } });
  const facts = factTexts(owed);
  assert.ok(facts.includes("Project changes are locked until the Proof Contract exists"));
  assert.ok(facts.includes("Formal proof required; no Proof Contract yet"));

  const review = task({ stage: "review", review: { status: "changes_required", rounds: [], requests: [] }, requirements: { ...task().requirements, review: { origin: "human", satisfied: false } } });
  assert.ok(factTexts(review).includes("The reviewer found unresolved issues"));
  assert.ok(factTexts(proofBlocked("proof_inconclusive", "inconclusive", "inconclusive")).includes("PROOF INCONCLUSIVE — EVIDENCE REQUIRED"));
});

test("why: it comes from read-model state, so a changed state changes it and a stale approval is not called approved", () => {
  const drifted = howTask({ operational: { ...howTask().operational, howFiles: { gateId: GATE, status: "drifted", differences: ["design.md"] } } });
  const approvedHow = { ...drifted.gates[1], status: "approved", decision: null };
  const t = { ...drifted, gates: [drifted.gates[0], approvedHow], pendingRequest: null, state: "running" };
  assert.ok(factTexts(t).includes("HOW approved, but its files or basis changed since"));
  assert.ok(!factTexts(t).includes("HOW approved"));
});

test("why and authority agree with the read model: a normally approved WHAT/HOW is authoritative, one the model calls superseded is stale", () => {
  const base = howTask();
  const approvedHow = { ...base.gates[1], status: "approved", decision: null, isCurrent: true, staleReasons: [] };
  const normal = { ...base, gates: [base.gates[0], approvedHow], pendingRequest: null, state: "running" };

  assert.deepEqual(artifactsOf(normal).map((a) => [a.name, a.standing, a.text]), [["WHAT", "current", "Approved — authoritative now"], ["HOW", "current", "Approved — authoritative now"]]);
  const facts = factTexts(normal);
  assert.ok(facts.includes("WHAT approved") && facts.includes("HOW approved"));
  assert.ok(!facts.some((f) => /changed since/.test(f)));

  const superseded = { ...normal, gates: normal.gates.map((g) => ({ ...g, isCurrent: false, staleReasons: ["semantic_revision_superseded"] })) };
  assert.deepEqual(artifactsOf(superseded).map((a) => a.standing), ["stale", "stale"]);
  assert.equal(factTexts(superseded).filter((f) => /changed since/.test(f)).length, 2);

  // the files differing from the approval is stale even when the model calls the approval itself current
  const drifted = { ...normal, operational: { ...normal.operational, whatFiles: { gateId: WHAT_GATE, status: "drifted", differences: ["spec.md"] } } };
  assert.deepEqual(artifactsOf(drifted).map((a) => a.standing), ["stale", "current"]);
});

// ---- WHAT / HOW --------------------------------------------------------------------------------------------------------------------

test("an approved WHAT is the authoritative one, with its files and no hash in sight", () => {
  const t = howTask();
  const [what, how] = artifactsOf(t);
  assert.deepEqual([what.name, what.standing, what.text], ["WHAT", "current", "Approved — authoritative now"]);
  assert.deepEqual(what.files.map((f) => f.path), WHAT.artifacts.map((a) => a.path));
  assert.equal(what.spec.gateId, WHAT_GATE, "its files can be read on demand");
  assert.deepEqual([how.name, how.standing], ["HOW", "pending"]);
  assert.equal(how.text, "Proposed — awaiting your decision");

  const shown = JSON.stringify([what, how].map(({ gate, ...rest }) => rest));
  assert.doesNotMatch(shown, /hash-what-1|what-sha256|text-sha256|sha256:/);
  assert.match(diagnosticsOf(t).map((r) => r.join(" ")).join("\n"), /hash-what-1/);
});

test("a WHAT whose files changed, or whose approval was invalidated, is not shown as current", () => {
  const drifted = howTask({ operational: { ...howTask().operational, whatFiles: { gateId: WHAT_GATE, status: "drifted", differences: ["spec.md"] } } });
  const [what] = artifactsOf(drifted);
  assert.deepEqual([what.standing, what.text], ["stale", "Approved — stale"]);
  assert.match(what.note, /files changed after the approval/);

  const invalidated = task({ gates: [approvedWhatGate({ status: "invalidated", isCurrent: false, invalidation: { cause: "reclassification", reason: "new evidence", reclassificationId: null, supersededByGateId: null } })], requirements: { ...task().requirements, what: { origin: "human", satisfied: false } } });
  const [gone] = artifactsOf(invalidated);
  assert.deepEqual([gone.standing, gone.text, gone.note], ["historical", "Approval no longer applies", "new evidence"]);

  const open = task({ requirements: { ...task().requirements, how: { origin: "human", satisfied: false } } });
  assert.equal(artifactsOf(open).find((a) => a.stage === "how").standing, "required");
  assert.deepEqual(artifactsOf(task({ requirements: { ...task().requirements, what: { origin: "none", satisfied: false } } })), []);
});

// ---- assurance --------------------------------------------------------------------------------------------------------------------

test("nothing materialized says Not required, Not run yet and Not started", () => {
  const t = task({ stage: "what" });
  const a = assurance(t);
  assert.deepEqual([a.verification.text, a.review.text, a.proof.text], ["Not run yet", "Not required", "Not required"]);
  assert.equal(implementationSummary(t).text, "Not started");
  assert.deepEqual(findingsOf(t), []);
  assert.equal(assurance(task({ state: "cancelled" })).verification.text, "Not run");
});

test("required but not yet materialized assurance is pending, not absent", () => {
  const t = task({ requirements: { ...task().requirements, review: { origin: "human", satisfied: false }, prove: { origin: "agent", satisfied: false } } });
  const a = assurance(t);
  assert.deepEqual([a.review.text, a.proof.text], ["Pending", "Pending"]);
  assert.equal(assurance(task({ review: { ...task().review, isDue: true } })).review.text, "Due");
  assert.equal(assurance(task({ proof: { ...task().proof, isContractMissing: true } })).proof.text, "Pending — Proof Contract missing");
});

test("verification: passed, failed with its checks, unavailable, and stale are told apart", () => {
  assert.deepEqual([assurance(acceptTask()).verification.text, assurance(acceptTask()).verification.tone], ["Passed", "good"]);
  const failing = task({ verification: { currency: "current", outcome: "failed", currentRunId: RUN, runs: [{ id: RUN, outcome: "failed", isCurrent: true, checks: [{ checkId: "build", outcome: "failed", summary: "CS1002", source: "controller" }, { checkId: "lint", outcome: "passed", summary: "", source: "controller" }] }] } });
  const v = assurance(failing).verification;
  assert.equal(v.text, "Failed");
  assert.match(v.detail, /build: CS1002/);
  assert.doesNotMatch(v.detail, /lint/);
  assert.deepEqual(findingsOf(failing).map((f) => f.source), ["Verification"]);

  const none = assurance(task({ verification: { currency: "current", outcome: "unavailable", currentRunId: null, runs: [] } })).verification;
  assert.equal(none.text, "Not verified");
  assert.match(none.detail, /no verification check/);
  assert.equal(assurance(task({ verification: { currency: "stale", outcome: "passed", currentRunId: null, runs: [] } })).verification.text, "Passed earlier — stale");
});

test("review: passed, findings with their detail, and stale", () => {
  const found = task({ review: { status: "changes_required", isDue: false, requests: [], currentReviewId: "r", rounds: [{ id: "r", round: 1, verdict: "changes_required", isCurrent: true, summary: "two problems", recordedAt: "2026-01-01T10:06:00Z", findings: [{ title: "Off by one", impact: "drops last item", recommendation: "use <=", location: "Uploader.cs:42" }] }] } });
  assert.equal(assurance(found).review.text, "Findings");
  assert.deepEqual(findingsOf(found).map((f) => [f.source, f.title, f.location]), [["Review", "Off by one", "Uploader.cs:42"]]);
  assert.match(findingsOf(found)[0].detail, /drops last item.*Suggested: use <=/);
  assert.equal(assurance(task({ review: { ...found.review, status: "passed_current" } })).review.text, "Passed");
  const stale = assurance(task({ review: { ...found.review, status: "changes_required_stale" } })).review;
  assert.match(stale.text, /stale/);
  assert.deepEqual(findingsOf(task({ review: { ...found.review, status: "changes_required_stale" } })), [], "a stale finding is history, not an open one");
});

test("proof: FAIL, INCONCLUSIVE with a repair pending and INCONCLUSIVE needing evidence are three different states", () => {
  const failed = assurance(proofBlocked("proof_unresolved", "failed", "fail")).proof;
  const pending = assurance(proofBlocked("proof_inconclusive_pending", "inconclusive", "inconclusive")).proof;
  const evidence = assurance(proofBlocked("proof_inconclusive", "inconclusive", "inconclusive")).proof;

  assert.equal(failed.text, "PROOF STILL FAILING");
  assert.equal(pending.text, "PROOF INCONCLUSIVE — REPAIR OPPORTUNITY PENDING");
  assert.equal(evidence.text, "PROOF INCONCLUSIVE — EVIDENCE REQUIRED");
  assert.equal(new Set([failed.text, pending.text, evidence.text, failed.detail, pending.detail, evidence.detail]).size, 6);
  assert.match(pending.detail, /Resume the workflow/);
  assert.match(evidence.detail, /Evidence or an external condition/);
  for (const p of [failed, pending, evidence]) assert.equal(p.tone, "blocked");

  // Not blocked: the agent is still on it, which is a different thing to say.
  const running = (status, verdict) => assurance(task({ proof: proof(status, verdict) })).proof;
  assert.equal(running("failed", "fail").text, "Failed");
  assert.equal(running("inconclusive", "inconclusive").text, "Inconclusive");
  assert.equal(running("passed_current", "pass").text, "Passed");
  assert.match(running("not_passed_stale", "fail").text, /stale/);
});

test("proof FAIL and INCONCLUSIVE surface the claim and why", () => {
  const found = findingsOf(proofBlocked("proof_inconclusive", "inconclusive", "inconclusive"));
  assert.deepEqual(found.map((f) => [f.source, f.title, f.verdict, f.detail]), [["Proof", "retries 3 times", "inconclusive", "only 2 retries"]]);
  assert.equal(findingsOf(task({ proof: proof("passed_current", "pass") })).length, 0);
});

test("the assurance results are told once: Current does not repeat them as notices", () => {
  const t = proofBlocked("proof_unresolved", "failed", "fail");
  // The legacy notice still exists for other callers; the cockpit filters these ids out of Current and shows the summary instead.
  assert.ok(movedBackNotices(t).some((n) => n.id === "proof_not_passed"));
  const main = readFileSync(new URL("../main.js", import.meta.url), "utf8");
  assert.match(main, /covered = new Set\(\["verification_failed", "verification_unavailable", "review_changes", "proof_not_passed"\]\)/);
});

// ---- work --------------------------------------------------------------------------------------------------------------------------

test("Current names who is working now, compactly", () => {
  assert.equal(nowLineOf(task()), "Now — Primary: Implementing.");
  const delegated = task({ delegations: [{ isActive: true, workerProfile: "pi-local", brief: "Add the retry", handbackReason: null }] });
  assert.match(nowLineOf(delegated), /^Now — Worker: Implementing the delegated work: Add the retry/);
  assert.equal(nowLineOf(task({ stage: "verify" })), "Now — Controller: Running verification.");
  assert.match(nowLineOf(task({ stage: "review" })), /^Now — Reviewer: /);
  assert.match(nowLineOf(task({ stage: "prove" })), /^Now — Prover: /);
  for (const waiting of [whatTask(), blockedTask(), task({ state: "completed" })]) assert.equal(nowLineOf(waiting), null, "a decision, a block or a finished task needs no extra line");
  const main = readFileSync(new URL("../main.js", import.meta.url), "utf8");
  const current = main.slice(main.indexOf("  renderCurrent(t, task, d, attention) {"), main.indexOf("  renderWhy(t, task) {"));
  assert.ok(current.includes("nowLineOf(task)"));
});

test("work: who has the task and what they may change", () => {
  assert.deepEqual(assignmentOf(task()), { role: "primary", doing: "Implementing.", authority: "May change the project." });
  assert.match(assignmentOf(task({ stageReason: "proof_contract_owed" })).authority, /locked until the Proof Contract exists/);
  const delegated = task({ delegations: [{ isActive: true, workerProfile: "pi-local", brief: "Add the retry", handbackReason: null }] });
  assert.deepEqual([assignmentOf(delegated).role, assignmentOf(delegated).authority], ["worker", "May change the project."]);
  for (const stage of ["review", "prove"]) {
    const authority = assignmentOf(task({ stage })).authority;
    assert.match(authority, /Non-implementing: may inspect and run verification commands; the candidate implementation must remain unchanged/);
    assert.doesNotMatch(authority, /read-only/i);
  }
  for (const stage of ["what", "how"]) assert.equal(assignmentOf(task({ stage })).authority, "May author the active specification/change artifacts; implementation files are locked.");
  assert.match(assignmentOf(whatTask()).doing, /Waiting for you: decide the what/);
  assert.match(assignmentOf(blockedTask()).doing, /BLOCKED/);
  assert.equal(assignmentOf(task({ state: "completed" })).role, null);
});

// ---- history -----------------------------------------------------------------------------------------------------------------------

const busy = () =>
  task({
    state: "completed",
    stage: "none",
    semanticRevision: { id: "s3", ordinal: 3, kind: "amendment", explanation: "Also log each attempt", createdAt: "2026-01-01T10:20:00Z", isCurrent: true },
    semanticRevisions: [
      { id: SEM, ordinal: 1, kind: "initial", explanation: "", createdAt: "2026-01-01T10:00:00Z", isCurrent: false },
      { id: "s2", ordinal: 2, kind: "amendment", explanation: "Retry 5 times", createdAt: "2026-01-01T10:10:00Z", isCurrent: false },
    ],
    gates: [
      approvedWhatGate({ openedAt: "2026-01-01T10:01:00Z", decision: { action: "approve", decidedAt: "2026-01-01T10:02:00Z", feedback: null, answer: null } }),
      { id: GATE, type: "accept", status: "accepted", openedAt: "2026-01-01T10:25:00Z", binding: {}, isCurrent: true, staleReasons: [], invalidation: null, clarification: null, what: null, how: null, decision: { action: "accept", decidedAt: "2026-01-01T10:30:00Z", feedback: null, answer: null } },
    ],
    implementation: { currency: "current", latest: { id: IMPL, isLatest: true }, hasProvisionalWork: false, revisions: [{ id: IMPL, fingerprint: "git-worktree-sha256:abcdef0123456789", semanticOrdinal: 3, createdAt: "2026-01-01T10:22:00Z", isLatest: true, targetsCurrentSemantics: true }] },
    verification: { currency: "current", outcome: "passed", currentRunId: RUN, runs: [{ id: RUN, outcome: "passed", timestamp: "2026-01-01T10:23:00Z", isCurrent: true, checks: [] }] },
    review: { status: "passed_current", isDue: false, requests: [], currentReviewId: "r", rounds: [{ id: "r", round: 1, verdict: "pass", isCurrent: true, summary: "fine", recordedAt: "2026-01-01T10:24:00Z", findings: [] }] },
    lastEventAt: "2026-01-01T10:31:00Z",
  });

test("history is a semantic timeline, newest first, not event payloads", () => {
  const titles = historyOf(busy()).map((e) => e.title);
  assert.deepEqual(titles, [
    "Task completed",
    "You accepted the result",
    "The result was ready for ACCEPT",
    "Review round 1: passed",
    "Verification passed",
    "Implementation recorded",
    "Task changed — semantic revision 3",
    "Task changed — semantic revision 2",
    "WHAT approved",
    "WHAT proposed",
    "Task given",
  ]);
  const amended = historyOf(busy()).find((e) => e.title.endsWith("revision 2"));
  assert.equal(amended.detail, "Retry 5 times");
});

test("history tells current from historical, stale and pending", () => {
  const t = busy();
  const entry = (title) => historyOf(t).find((e) => e.title === title);
  assert.equal(entry("Task changed — semantic revision 3").standing, "current");
  assert.equal(entry("Task changed — semantic revision 2").standing, "historical");
  assert.equal(entry("Verification passed").standing, "current");
  assert.equal(entry("Implementation recorded").standing, "current");

  const staleImpl = { ...t, implementation: { ...t.implementation, currency: "stale" }, verification: { ...t.verification, currency: "stale" } };
  assert.equal(historyOf(staleImpl).find((e) => e.title === "Implementation recorded").standing, "stale");
  assert.equal(historyOf(staleImpl).find((e) => e.title === "Verification passed").standing, "stale");

  const asking = whatTask();
  assert.equal(historyOf(asking).find((e) => e.title === "WHAT proposed").standing, "pending");
  assert.deepEqual(["current", "stale", "pending", "historical"].map(standingText), ["Current", "Stale", "Pending", ""]);
});

test("history records invalidations, blocks, reclassifications and a concluded no-change", () => {
  const invalid = approvedWhatGate({ status: "invalidated", isCurrent: false, invalidation: { cause: "reclassification", reason: "evidence says otherwise", reclassificationId: "rc1", supersededByGateId: null } });
  const t = blockedTask({
    gates: [invalid],
    reclassifications: [{ id: "rc1", stage: "what", evidence: "e", reason: "evidence says otherwise", semanticOrdinal: 2, invalidatedGateIds: [WHAT_GATE], isActive: true, provisionalWork: false }],
    semanticRevisions: [{ id: "s2", ordinal: 2, kind: "reclassification", explanation: "", createdAt: "2026-01-01T10:08:00Z", isCurrent: true }],
    implementation: { currency: "current", latest: null, hasProvisionalWork: false, revisions: [{ id: IMPL, semanticOrdinal: 2, createdAt: "2026-01-01T10:09:00Z", isLatest: true, fingerprint: "f", noChange: { category: "already_satisfied", rationale: "r", evidence: "e", primaryProfile: "p", turn: 1 } }] },
  });
  const titles = historyOf(t).map((e) => e.title);
  assert.ok(titles.includes("WHAT approval no longer applies"));
  assert.ok(titles.includes("New evidence sent the task back to WHAT"));
  assert.ok(titles.includes("The task is BLOCKED"));
  assert.ok(titles.includes("Concluded: no project change required"));
  const dropped = historyOf(t).find((e) => e.title === "WHAT approval no longer applies");
  assert.equal(dropped.at, Date.parse("2026-01-01T10:08:00Z"), "dated by the revision the evidence created");
});

test("history is shown a few entries at a time, with a human control and no cursor", () => {
  const many = Array.from({ length: 20 }, (_, i) => ({ id: `e${i}`, title: `Entry ${i}` }));
  const first = historyWindow(many);
  assert.equal(first.visible.length, HISTORY_PAGE);
  assert.equal(first.more, `Show earlier (${20 - HISTORY_PAGE} more)`);
  const next = historyWindow(many, HISTORY_PAGE * 2);
  assert.equal(next.visible.length, 16);
  assert.equal(next.more, "Show earlier (4 more)");
  const all = historyWindow(many, 40);
  assert.deepEqual([all.visible.length, all.more], [20, null]);
  assert.doesNotMatch(JSON.stringify(first), /cursor|history:\d|--page/);
});

test("the agent context pages are loaded with human labels and never show a cursor", async () => {
  const pages = [{ text: "one", nextCursor: "history:1" }, { text: "two", nextCursor: null }];
  let n = 0;
  const client = { taskContextPage: async (_id, view) => ({ ok: true, value: { schemaVersion: 1, taskId: TASK_ID, view, semanticRevision: 1, ...pages[n++] } }) };
  const context = newContext(TASK_ID);
  const [, history] = CONTEXT_PARTS;
  assert.equal(readLabel(context, history), "Load the changes");
  await readContextPage(client, context, "history");
  assert.equal(readLabel(context, history), "Load older");
  await readContextPage(client, context, "history");
  assert.equal(readLabel(context, history), null);
  assert.doesNotMatch(CONTEXT_PARTS.flatMap((p) => [p.title, p.read, p.more]).join(" "), /cursor|page|--|history:/i);
});

// ---- diagnostics and wording -------------------------------------------------------------------------------------------------------

/** Every string the primary views put in front of the person for a task. */
function visibleText(t) {
  const parts = [];
  const walk = (v) => {
    if (typeof v === "string") parts.push(v);
    else if (Array.isArray(v)) v.forEach(walk);
    else if (v && typeof v === "object") Object.entries(v).forEach(([k, x]) => k !== "gate" && k !== "spec" && walk(x));
  };
  walk([whyOf(t), assuranceOf(t), implementationSummary(t), artifactsOf(t), findingsOf(t), assignmentOf(t), attentionOf(t), historyOf(t).map(({ id, kind, at, order, ...e }) => e), titleOf(t.intent).title]);
  return parts.join("\n");
}

test("diagnostics hold ids, hashes and sessions; the primary views hold none", () => {
  const t = acceptTask({
    gates: [approvedWhatGate(), ...acceptTask().gates],
    roles: [{ role: "primary", profile: "claude-default", materialized: true, session: "11111111-aaaa-4bbb-8ccc-222222222222" }],
    proof: proof("passed_current", "pass"),
  });
  const rows = diagnosticsOf(t);
  const text = rows.map((r) => r.join(" ")).join("\n");
  for (const secret of [TASK_ID, SEM, IMPL, RUN, "hash-what-1", "ffeeddccbbaa", "contract-hash-9", "report-hash-7", "11111111-aaaa-4bbb-8ccc-222222222222"]) {
    assert.ok(text.includes(secret), `diagnostics: ${secret}`);
    assert.ok(!visibleText(t).includes(secret), `primary views: ${secret}`);
  }
  assert.ok(rows.some(([label]) => label === "Event stream version"));
  assert.doesNotMatch(visibleText(t), /sha256|[0-9a-f]{8}-[0-9a-f]{4}-/);
});

test("nothing written for an agent leaks into what the person reads", () => {
  const tasks = [task(), whatTask(), howTask(), acceptTask(), blockedTask(), busy(), proofBlocked("proof_inconclusive_pending", "inconclusive", "inconclusive")];
  for (const t of tasks) {
    assert.doesNotMatch(visibleText(t), /read_task_context|view "|cursor|--page|--history|Read them with your file tools|Read on with|your file tools|the task context/i);
  }
  // The cockpit's own sources: the person's views never call the agent's tool or print a cursor.
  const sources = ["../lib/supervision.js", "../main.js"].map((p) => readFileSync(new URL(p, import.meta.url), "utf8")).join("\n");
  assert.doesNotMatch(sources, /read_task_context/);
  assert.doesNotMatch(sources, /nextCursor.*(child|para)\(/);
});

test("the agent context is closed by default and said to be written for agents", () => {
  const main = readFileSync(new URL("../main.js", import.meta.url), "utf8");
  assert.match(main, /this\.diagnostics = false/);
  assert.match(main, /if \(!this\.diagnostics\) return out;\s+const rows/);
  const afterGate = main.slice(main.indexOf("renderDiagnostics(t, task) {"));
  assert.ok(afterGate.indexOf("renderTaskContext(task)") > afterGate.indexOf("if (!this.diagnostics) return out;"), "the agent context is only inside the open diagnostics");
  assert.match(main, /written to them, so it holds instructions for an agent/);
});

test("Current is the first view and the decision comes before anything else on it", () => {
  const main = readFileSync(new URL("../main.js", import.meta.url), "utf8");
  const current = main.slice(main.indexOf("  renderCurrent(t, task, d, attention) {"), main.indexOf("  renderWhy(t, task) {"));
  const order = ["renderRecovery(", "renderBindingCard(", "renderDecision(", "renderNativeAttention(", "renderWhy(", "renderAuthority(", "renderFindings("].map((s) => current.indexOf(s));
  assert.ok(order.every((i) => i > 0));
  assert.deepEqual(order, [...order].sort((a, b) => a - b), "attention first, then why, then what is authoritative, then findings");
  // On Work and History a waiting decision is pointed at, not buried.
  assert.match(main, /attention && this\.tab !== "current"/);
});

// ---- once accepted and finalized -------------------------------------------------------------------------------------------------

/** A task with an approved WHAT and HOW, completed by the person's ACCEPT. */
function completedTask(overrides = {}) {
  const approvedHow = { ...howTask().gates[1], status: "approved", decision: null, isCurrent: true, staleReasons: [] };
  return howTask({
    state: "completed",
    stage: "completion",
    stageReason: "completed",
    pendingRequest: null,
    gates: [approvedWhatGate(), approvedHow],
    completion: { accept: "accepted", acceptGateId: GATE, isEligible: false, blockingReasons: [] },
    operational: { ...howTask().operational, whatFiles: null, howFiles: null },
    ...overrides,
  });
}

test("a completed WHAT and HOW name the current files they were promoted into as authoritative now", () => {
  const done = completedTask();
  const [what, how] = artifactsOf(done);

  assert.equal(authorityTitleOf(done), "Authoritative now");
  assert.deepEqual([what.text, how.text], ["Approved — authoritative now", "Approved — authoritative now"]);
  assert.deepEqual(what.files, [{ path: "openspec/specs/uploader/spec.md", role: "current specification" }]);
  assert.deepEqual(how.files, [{ path: "openspec/specs/uploader/design.md", role: "current design" }]);
});

test("what was approved stays available apart, as provenance, with the paths it was approved under", () => {
  const done = completedTask();
  const before = JSON.stringify(done);
  const [what, how] = artifactsOf(done);

  assert.deepEqual(what.approvedFiles.map((f) => f.path), WHAT.artifacts.map((a) => a.path));
  assert.deepEqual(how.approvedFiles, [
    { path: "openspec/changes/aw-1/specs/uploader/design.md", role: "change design" },
    { path: "openspec/specs/uploader/design.md", role: "design basis" },
  ]);
  assert.deepEqual([what.spec.noun, how.spec.noun], ["approved specification files", "approved design files"]);
  assert.deepEqual(what.spec.paths, WHAT.artifacts.map((a) => a.path), "they are read under the identity the gate bound");
  assert.equal(JSON.stringify(done), before, "no gate or artifact identity is rewritten");

  const lines = fileLines(what);
  const apart = lines.indexOf(APPROVED_FILES_HEADING);
  assert.deepEqual(lines.slice(0, apart), ["openspec/specs/uploader/spec.md — current specification"]);
  assert.ok(lines.slice(apart + 1).some((l) => l.startsWith("openspec/changes/aw-1/")));
  assert.ok(historyOf(done).some((e) => e.title === "WHAT approved") && historyOf(done).some((e) => e.title === "HOW approved"));
});

test("only what the change proposed for a capability is called promoted: not what it rested on, nor a design that names no capability", () => {
  const rests = { ...HOW, artifacts: [...HOW.artifacts, { path: "openspec/specs/network/design.md", role: "current_how", textDigest: "text-sha256:n", bytesDigest: "sha256:n" }] };
  const done = completedTask();
  const [, how] = artifactsOf({ ...done, gates: [done.gates[0], { ...done.gates[1], how: rests }] });
  assert.deepEqual(how.files.map((f) => f.path), ["openspec/specs/uploader/design.md"]);

  const generic = { ...HOW, artifacts: [{ path: "openspec/changes/aw-1/design.md", role: "change_how", textDigest: "text-sha256:g", bytesDigest: "sha256:g" }] };
  const [, old] = artifactsOf({ ...done, gates: [done.gates[0], { ...done.gates[1], how: generic }] });
  assert.deepEqual(old.files, []);
  assert.equal(fileLines(old)[0], "No specification file was promoted from this approval.");
});

test("a task that is still going lists what was approved where it was approved", () => {
  const running = completedTask({ state: "running", stage: "implement", completion: { accept: "not_ready", acceptGateId: null, isEligible: false, blockingReasons: [] } });

  const [what] = artifactsOf(running);

  assert.equal(what.text, "Approved — authoritative now");
  assert.deepEqual(what.files.map((f) => f.path), WHAT.artifacts.map((a) => a.path));
  assert.deepEqual(what.approvedFiles, []);
  assert.ok(!fileLines(what).includes(APPROVED_FILES_HEADING));
});

// ---- ended without ACCEPT ---------------------------------------------------------------------------------------------------------

const cancelled = (gates, overrides = {}) => completedTask({ state: "cancelled", stage: "completion", stageReason: "cancelled", gates, completion: { accept: "not_accepted", acceptGateId: null, isEligible: null, blockingReasons: [] }, ...overrides });
const approvedHowGate = () => completedTask().gates[1];

for (const [name, gates, stage, proposal] of [
  ["WHAT", () => [approvedWhatGate()], 0, WHAT],
  ["HOW", () => [approvedWhatGate(), approvedHowGate()], 1, HOW],
]) {
  test(`a cancelled task keeps its approved ${name} as provenance that was not promoted and is no authority`, () => {
    const ended = cancelled(gates());
    const before = JSON.stringify(ended);
    const entry = artifactsOf(ended)[stage];

    assert.equal(authorityTitleOf(ended), "As the task ended");
    assert.deepEqual([entry.text, entry.standing, entry.tone], ["Approved — not promoted", "historical", "muted"]);
    assert.deepEqual(entry.files, [], "nothing is current, and no promotion is invented");
    assert.deepEqual(entry.approvedFiles.map((f) => f.path), proposal.artifacts.map((a) => a.path));
    assert.deepEqual(entry.spec.paths, proposal.artifacts.map((a) => a.path), "the exact approved files stay readable");
    assert.equal(entry.spec.gateId, entry.gate.id);
    assert.match(entry.spec.noun, /^approved /);
    assert.deepEqual(fileLines(entry).slice(0, 2), [UNPROMOTED_FILES_HEADING, `${proposal.artifacts[0].path} — ${entry.approvedFiles[0].role}`]);

    const shown = JSON.stringify([authorityTitleOf(ended), artifactsOf(ended).map(({ gate, spec, ...rest }) => [rest, fileLines(rest)])]);
    assert.doesNotMatch(shown, /authoritative|current (specification|design)|promoted (specification|design)/i);
    assert.ok(artifactsOf(ended).every((a) => a.files.length === 0));

    const decided = historyOf(ended).find((e) => e.title === `${name} approved`);
    assert.equal(decided.standing, "historical", "the approval stays a fact of the history, not something current");
    assert.equal(JSON.stringify(ended), before, "no gate or approval is erased or rewritten");
  });
}

test("what the project's files say now, or a recovery of the project, does not turn a cancelled approval into anything else", () => {
  const drifted = cancelled([approvedWhatGate()], { operational: { ...howTask().operational, howFiles: null, whatFiles: { gateId: WHAT_GATE, status: "drifted", differences: ["x changed"] } } });
  const recovering = cancelled([approvedWhatGate()], { operational: { ...howTask().operational, whatFiles: null, howFiles: null, finalizationRecovery: { owner: "99999999-0000-4000-8000-000000000009", accepted: true, completed: false, needsPerson: false, conflict: null, conflictPath: null } } });
  const failed = cancelled([approvedWhatGate()], { state: "failed" });

  for (const t of [drifted, recovering, failed]) {
    const [what] = artifactsOf(t);
    assert.equal(authorityTitleOf(t), "As the task ended");
    assert.deepEqual([what.text, what.note, what.files], ["Approved — not promoted", null, []]);
  }
});

test("while another finalization of the project is unfinished, a completed task calls nothing on disk current", () => {
  const done = completedTask();
  const waiting = { ...done, operational: { ...done.operational, finalizationRecovery: { owner: "99999999-0000-4000-8000-000000000009", accepted: true, completed: false, needsPerson: false, conflict: null, conflictPath: null } } };
  const [what, how] = artifactsOf(waiting);

  assert.equal(authorityTitleOf(waiting), "Binding now");
  assert.deepEqual([what.files[0].role, how.files[0].role], ["promoted specification", "promoted design"]);
  assert.doesNotMatch(JSON.stringify([what, how].map(({ files, approvedFiles }) => ({ files, approvedFiles }))), /current/);
});
