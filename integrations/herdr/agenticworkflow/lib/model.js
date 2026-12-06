// View models: what the cockpit shows, derived from the controller's typed read model. Pure.
//
// Nothing here reads a file or reproduces workflow logic. Every fact is taken from the read model as it is (state, stage, currentness, allowed actions); this module only chooses
// words and groups them. A value a newer controller adds that this code does not know is shown humanized, never hidden and never guessed.

import { ACCEPTED_BLOCKED_LABEL, ACCEPTED_CONFLICT_LABEL, acceptedRecoveryOf, isAcceptedFinalizing, recoveryLine, recoveryNotice } from "./finalization.js";
import { BLOCKED_STAGE_TEXT, ago, blockKindText, blockText, folderName, harnessLabel, oneLine, roleLabel, stageLabel, stageReasonText, stateLabel, strategyText } from "./text.js";

const ACCEPTED_FINALIZING = "accepted_awaiting_completion";

/** What a task whose ACCEPT is recorded but not yet completed is called. */
export const ACCEPTED_FINALIZING_LABEL = "Accepted — finalizing";
const ACCEPTED_NOT_COMPLETED_LABEL = "Accepted — not completed";
const PROJECT_RECOVERY_BLOCKED_LINE = "Specification recovery of this project is blocked";

/** The status of a row: an accepted task is finalizing, unless its own recovery needs the person or the project's recovery is blocked. */
function rowStatus(summary, stalled) {
  if (summary.stageReason !== ACCEPTED_FINALIZING) return stateLabel(summary.state);
  if (summary.recoveryConflict) return ACCEPTED_CONFLICT_LABEL;
  return stalled ? ACCEPTED_NOT_COMPLETED_LABEL : ACCEPTED_FINALIZING_LABEL;
}

const PENDING_LABEL = {
  clarify_answer: "Answer a question",
  what_approval: "Decide the WHAT",
  how_approval: "Decide the HOW",
  accept_decision: "ACCEPT the result",
  native_agent_interaction: "Needs you in the agent's session",
};

export const pendingLabel = (kind) => PENDING_LABEL[kind] ?? String(kind ?? "").replace(/_/g, " ");

/** The tone a row or header takes: what the person should notice first. */
export function toneOf(state, pendingRequest) {
  if (pendingRequest) return "attention";
  // A task whose ACCEPT stands is neither waiting for a person nor idle: the controller is finishing it (see `detailOf` for when a conflict needs the person).
  if (state === "blocked" || state === "failed") return "blocked";
  if (state === "running") return "working";
  if (state === "completed") return "done";
  return "idle";
}

/**
 * One row of the task list, from a controller `TaskSummary`.
 * @param unlistedRecovery a recovery of the project that no task carries. It is never attributed to a row; it only stops an accepted one from claiming to progress.
 */
export function rowOf(summary, now = Date.now(), unlistedRecovery = null) {
  if (!summary.readable) {
    return { id: summary.taskId, readable: false, tone: "blocked", intent: "(unreadable task)", project: "", workspace: summary.workspace ?? "", status: "Unreadable", stage: "", pending: null, blocked: summary.problem ?? "its state cannot be read", recovery: null, agents: "", lastActivity: "", streamVersion: null };
  }
  // The list names the Primary only: a selection for another role says nothing about whether an agent of it ever ran, which the task's own view tells.
  const primary = (summary.bindings ?? []).find((b) => b.role === "primary");
  const stalled = Boolean(unlistedRecovery) && !summary.recoveryConflict && summary.stageReason === ACCEPTED_FINALIZING;
  return {
    id: summary.taskId,
    readable: true,
    // A recovery that stopped is the person's to look at, whatever the task's state; one that recovers by itself asks nothing of them.
    tone: summary.recoveryConflict ? "attention" : stalled ? "blocked" : toneOf(summary.state, summary.pendingRequest),
    intent: oneLine(summary.intent, 110),
    project: folderName(summary.workspace),
    workspace: summary.workspace ?? "",
    status: rowStatus(summary, stalled),
    stage: stageLabel(summary.stage),
    pending: summary.pendingRequest ? pendingLabel(summary.pendingRequest) : null,
    blocked: summary.state === "blocked" ? blockKindText(summary.block ?? "other") : null,
    recovery: summary.recoveryConflict ? recoveryLine(summary.recoveryConflict) : stalled ? PROJECT_RECOVERY_BLOCKED_LINE : null,
    recoveryConflict: Boolean(summary.recoveryConflict),
    agents: primary ? `${roleLabel(primary.role)}: ${primary.profile} · ${harnessLabel(primary.harness)}` : "",
    lastActivity: ago(summary.lastEventAt, now),
    streamVersion: summary.streamVersion ?? null,
  };
}

const TONE_ORDER = { attention: 0, blocked: 1, working: 2, idle: 3, done: 4 };

/** A recovery conflict blocks the project's authoritative state, so it comes before every other thing that needs a person. */
const rank = (row) => (row.recoveryConflict ? -1 : (TONE_ORDER[row.tone] ?? 9));

/** Recovery conflicts first, then rows that need a person, then blocked, then running, then the rest, each newest first. */
export function sortRows(rows) {
  return [...rows].sort((a, b) => rank(a) - rank(b));
}

/** The rows of one list reply, in the order shown. */
export const rowsOf = (summaries, unlistedRecovery = null, now = Date.now()) =>
  sortRows(summaries.filter((s) => s.readable !== undefined).map((s) => rowOf(s, now, unlistedRecovery)));

/** How much of the list needs the person: its rows that do, and a recovery of the project that no row carries. */
export const needsYou = (rows, unlistedRecovery = null) => rows.filter((r) => r.tone === "attention").length + (unlistedRecovery ? 1 : 0);

// ---- detail -----------------------------------------------------------------------------------------------------------------------

/** A markdown list of the lines. One written as an item of the line above it stays that, and is not bulleted a second time. */
const bullet = (lines) => lines.filter(Boolean).map((l) => (l.startsWith("  - ") ? l : `- ${l}`)).join("\n");
const quote = (text) => String(text ?? "").split("\n").map((l) => `> ${l}`).join("\n");

export const UNVERIFIED_TEXT = "The project defines no verification check, so nothing was run. Judge the work yourself before you ACCEPT it.";

/** Whether the current implementation could not be verified because there is nothing to run. */
export const isUnverified = (task) => task?.verification?.outcome === "unavailable" && task.verification.currency === "current";

export const NO_CHANGE_RESULT = "No project change required";

export const NO_CHANGE_EARLIER_TEXT = "Changes made earlier in this task remain in the working tree; the conclusion is that nothing further is required.";

/**
 * The agent's explicit conclusion that no project change is required, when the implementation revision `id` (the latest one by default) is the unchanged state it
 * is about; null for changed work. Such a task is never shown as implemented code.
 */
export function noChangeOf(task, id = task?.implementation?.latest?.id) {
  const impl = task?.implementation;
  const all = [impl?.latest, ...(impl?.revisions ?? [])].filter(Boolean);
  const revision = all.find((r) => r.id === id);
  if (!revision?.noChange) return null;
  return {
    ...revision.noChange,
    categoryText: String(revision.noChange.category).replace(/_/g, " "),
    currency: revision.isLatest ? impl.currency : "stale",
    semanticOrdinal: revision.semanticOrdinal,
    followsChanges: all.some((r) => !r.noChange),
  };
}

const FINISHED = new Set(["completed", "cancelled", "failed"]);

/** Whether the person's ACCEPT is recorded: a fact of the completion, which the configured acceptance does not decide (finalizing specifications requires one anyway). */
export const wasAccepted = (task) => task?.completion?.accept === "accepted";

/** What the task asks of the person at its end: the configured acceptance, raised when accepting is what finalizes its specifications. */
function acceptanceLine(task) {
  const configured = task.requirements?.acceptance;
  if (!configured) return null;
  if (configured === "human_required") return "ACCEPT: required (you decide)";
  const applies = task.completion?.accept && task.completion.accept !== "not_applicable";
  return applies ? "ACCEPT: required (you decide): configured without it, but accepting is what finalizes the specifications" : "ACCEPT: not required";
}

/** What stays worth saying about a finished task: nothing is being revised and nothing is asked of anyone any more. */
function resultNotices(task) {
  if (task.state !== "completed" || !isUnverified(task)) return [];
  const accepted = wasAccepted(task);
  return [{ id: "completed_unverified", tone: "muted", title: "Completed without verification", text: `The project defines no verification check, so nothing was run.${accepted ? " You accepted the work on your own judgment." : ""}` }];
}

/** Why the workflow moved backward or stopped, in plain words, newest concern first. */
export function movedBackNotices(task) {
  const recovery = recoveryNotice(task);
  if (FINISHED.has(task.state)) return [...(recovery ? [recovery] : []), ...resultNotices(task)];
  const notices = recovery ? [recovery] : [];
  // What the agent does next is said only while someone can be doing it.
  const revising = (text) => (task.state === "blocked" ? "" : text);
  for (const r of task.reclassifications ?? []) {
    if (!r.isActive) continue;
    const invalidated = (r.invalidatedGateIds ?? []).length;
    // Only a stage whose approval the evidence invalidated is approved "again"; otherwise nothing had approved it.
    const reopens = (task.gates ?? []).some((g) => g.type === r.stage && (r.invalidatedGateIds ?? []).includes(g.id));
    notices.push({
      id: `reclassification:${r.id}`,
      title: `New evidence sent the task back to ${stageLabel(r.stage)}`,
      text: `The agent reported: ${r.reason}${r.evidence ? `\nEvidence: ${r.evidence}` : ""}\n${invalidated ? `${invalidated} earlier approval${invalidated === 1 ? "" : "s"} no longer apply, ` : ""}${stageLabel(r.stage)} ${reopens ? "must be approved again" : "now needs your approval"} before anything is implemented.${r.provisionalWork ? " Work already done is provisional." : ""}`,
    });
  }
  const latestInvalid = {};
  for (const g of task.gates ?? []) if (g.status === "invalidated" && g.invalidation) latestInvalid[g.type] = g;
  for (const g of Object.values(latestInvalid)) {
    if ((task.reclassifications ?? []).some((r) => r.isActive && r.id === g.invalidation.reclassificationId)) continue;
    notices.push({ id: `invalidated:${g.id}`, title: `The ${stageLabel(g.type)} approval no longer applies`, text: g.invalidation.reason });
  }
  if (task.stageReason === "implementation_stale") notices.push({ id: "implementation_stale", title: "The implementation was superseded", text: stageReasonText("implementation_stale") });
  if (task.verification?.outcome === "failed" && task.verification?.currency === "current") notices.push({ id: "verification_failed", title: "Verification failed", text: task.state === "blocked" ? "The latest verification run failed." : stageReasonText("verification_failed") });
  if (isUnverified(task)) notices.push({ id: "verification_unavailable", title: "Not verified", text: UNVERIFIED_TEXT });
  const review = task.review;
  if (review?.status === "changes_required") notices.push({ id: "review_changes", title: "REVIEW found problems", text: `The independent reviewer asked for changes${revising("; the agent is revising before verification runs again")}.` });
  const proof = task.proof;
  if (proof?.status === "failed" || proof?.status === "inconclusive") notices.push({ id: "proof_not_passed", title: `PROVE ${proof.status === "failed" ? "failed" : "was inconclusive"}`, text: `The independent prover could not establish every claim${revising("; the agent is revising")}.` });
  return notices;
}

function revisionLines(task) {
  const rev = task.semanticRevision;
  const lines = [`Semantic revision **${rev.ordinal}** (${String(rev.kind).replace(/_/g, " ")})${rev.isCurrent ? "" : " — superseded"}`];
  if (rev.explanation) lines.push(oneLine(rev.explanation, 300));
  const req = task.requirements;
  const asked = ["what", "how", "review", "prove"].filter((k) => req?.[k] && req[k].origin !== "none").map((k) => `${stageLabel(k)} ${req[k].satisfied ? "satisfied" : "required"} (${req[k].origin})`);
  if (asked.length) lines.push(`Requirements: ${asked.join(", ")}`);
  const acceptance = acceptanceLine(task);
  if (acceptance) lines.push(acceptance);
  return lines;
}

/** Who does the work, once that is more than "the Primary": a delegation, a handback, or a delegation the task still requires. */
export function executionLine(task) {
  const delegations = task.delegations ?? [];
  const active = delegations.find((d) => d.isActive);
  if (active) return `Execution: delegated to the Worker (\`${active.workerProfile}\`) — ${oneLine(active.brief, 200)}`;
  const returned = delegations.at(-1)?.handbackReason;
  if (returned) return `Execution: with the Primary; the Worker handed it back — ${oneLine(returned, 200)}`;
  return task.executionStrategy === "delegate_execution" ? "Execution: not delegated yet; a Worker does this task's work" : null;
}

function implementationLines(task) {
  const impl = task.implementation;
  const v = task.verification;
  const lines = [];
  const latest = impl.latest;
  const execution = executionLine(task);
  if (execution) lines.push(execution);
  const noChange = noChangeOf(task);
  if (noChange) {
    lines.push(`Result: **${NO_CHANGE_RESULT}** (${noChange.currency}) — ${noChange.categoryText}, semantic ${noChange.semanticOrdinal}; nothing was implemented`);
    lines.push(`Reason: ${oneLine(noChange.rationale, 400)}`);
    lines.push(`Evidence: ${oneLine(noChange.evidence, 600)}`);
    if (noChange.followsChanges && noChange.currency === "current") lines.push(NO_CHANGE_EARLIER_TEXT);
  } else {
    lines.push(latest ? `Implementation: **${impl.currency}** — revision for semantic ${latest.semanticOrdinal}${latest.targetsCurrentSemantics ? "" : " (older semantics)"}` : "Implementation: none yet");
  }
  if (impl.hasProvisionalWork) lines.push("There is provisional work in the working tree that is not yet approved.");
  if (v.outcome === "unavailable") lines.push(`Verification: **not verified** (${v.currency}) — no check is defined, so nothing was run`);
  else if (v.outcome) lines.push(`Verification: **${v.outcome}** (${v.currency})`);
  else lines.push(FINISHED.has(task.state) ? "Verification: not run" : "Verification: not run yet");
  const run = (v.runs ?? []).find((r) => r.id === v.currentRunId) ?? (v.runs ?? []).at(-1);
  for (const c of run?.checks ?? []) lines.push(`  - ${c.checkId}: ${c.outcome}${c.source ? ` (${String(c.source).replace(/_/g, " ")})` : ""}${c.summary ? ` — ${oneLine(c.summary, 120)}` : ""}`);
  return lines;
}

/** True when the task is BLOCKED and aborting is all its run can still be told: nothing about it is still to come. The read model says which actions exist. */
export function isAbortOnly(task) {
  const actions = task.recovery?.actions;
  return task.state === "blocked" && !acceptedRecoveryOf(task) && !!actions && !actions.includes("continue");
}

/** Observed text shown as it is: in a code span, where nothing in it is read as markup. */
function literal(text) {
  const runs = text.match(/`+/g) ?? [];
  const fence = "`".repeat(Math.max(0, ...runs.map((run) => run.length)) + 1);
  return `${fence} ${text} ${fence}`;
}

/** What a `command:` or `file:` reference of a proof resolves to, from the observation the round recorded; any other reference as it is. */
function evidenceLines(reference, round) {
  const seen = (round.observations ?? []).find((o) => o.kind === reference.kind && o.id === reference.value);
  if (!seen) return [`      evidence (${reference.kind}): ${oneLine(reference.value, 160)}`];
  const head = `      evidence (${seen.kind}) \`${seen.kind}:${seen.id}\`:`;
  if (seen.kind === "file") return [`${head} ${literal(oneLine(seen.subject, 160))} as read then (${seen.length} bytes, sha256 ${String(seen.sha256).slice(0, 12)})`];
  return [`${head} ran ${literal(oneLine(seen.subject, 160))}${seen.reportedFailure ? " (reported as failed)" : ""} — output: ${seen.content ? literal(oneLine(seen.content, 160)) : "(none)"}`];
}

function reviewLines(task) {
  const r = task.review;
  if (!r || (r.status === "none" && !r.isDue && !(r.requests ?? []).length)) return null;
  const lines = [`REVIEW: **${String(r.status).replace(/_/g, " ")}**${r.isDue && !isAbortOnly(task) ? " — due" : ""}${r.reviewerProfile ? ` — reviewer profile \`${r.reviewerProfile}\`` : ""}`];
  const round = (r.rounds ?? []).find((x) => x.isCurrent) ?? (r.rounds ?? []).at(-1);
  if (round) {
    lines.push(`Round ${round.round}: ${String(round.verdict).replace(/_/g, " ")}${round.isCurrent ? "" : " (not current)"} — ${oneLine(round.summary, 300)}`);
    for (const f of round.findings ?? []) lines.push(`  - **${f.title}**${f.location ? ` (${f.location})` : ""}: ${oneLine(f.impact, 200)} → ${oneLine(f.recommendation, 200)}`);
  }
  return lines;
}

function proofLines(task) {
  const p = task.proof;
  if (!p || (p.status === "none" && !p.isDue && !p.isContractMissing && !(p.contracts ?? []).length)) return null;
  const lines = [`PROVE: **${String(p.status).replace(/_/g, " ")}**${p.isDue && !isAbortOnly(task) ? " — due" : ""}${p.isContractMissing ? " — Proof Contract missing" : ""}${p.proverProfile ? ` — prover profile \`${p.proverProfile}\`` : ""}`];
  const contract = (p.contracts ?? []).find((c) => c.isCurrent) ?? (p.contracts ?? []).at(-1);
  const round = (p.rounds ?? []).find((x) => x.isCurrent) ?? (p.rounds ?? []).at(-1);
  for (const claim of contract?.claims ?? []) {
    const result = (round?.claims ?? []).find((c) => c.claimId === claim.id);
    lines.push(`  - ${claim.statement}${result ? ` — **${String(result.verdict).replace(/_/g, " ")}**: ${oneLine(result.summary, 200)}` : ""}`);
    for (const e of result?.evidence ?? []) lines.push(...evidenceLines(e, round));
  }
  if (round) lines.push(`Round ${round.round}: ${String(round.verdict).replace(/_/g, " ")} — ${oneLine(round.summary, 300)}`);
  return lines;
}

const STOPPED_SENTENCE = {
  owned: "Specification recovery stopped. Your ACCEPT stands; the task is not completed.",
  blocked: "Your ACCEPT is recorded. The task is not completed: specification recovery is blocked.",
};

/** The one sentence under a task's title: what is going on now. */
export function stageSentence(task) {
  const stopped = acceptedRecoveryOf(task);
  if (stopped) return STOPPED_SENTENCE[stopped];
  if (task.state === "blocked") return BLOCKED_STAGE_TEXT;
  if (task.stageReason === "awaiting_human_acceptance") {
    if (isUnverified(task)) return "The work is waiting for your ACCEPT. It has not been verified: no check is defined.";
    if (task.verification?.outcome === "passed" && task.verification.currency === "current") return "The work is verified and waiting for your ACCEPT.";
  }
  return stageReasonText(task.stageReason);
}

/** The read-only part of the detail: header facts, then named sections as markdown. */
export function detailOf(task, now = Date.now()) {
  // The controller finishes an accepted finalization by itself unless recovery is blocked; the task needs the person only when the blocked recovery is known to be its own.
  const stopped = acceptedRecoveryOf(task);
  const tone = stopped === "owned" ? "attention" : stopped === "blocked" ? "blocked" : toneOf(task.state, task.pendingRequest);
  const acceptedStatus = stopped === "owned" ? ACCEPTED_CONFLICT_LABEL : stopped === "blocked" ? ACCEPTED_BLOCKED_LABEL : ACCEPTED_FINALIZING_LABEL;
  const sections = [
    { id: "revision", title: "Semantic revision", markdown: bullet(revisionLines(task)) },
    { id: "work", title: "Implementation & verification", markdown: bullet(implementationLines(task)) },
  ];
  const review = reviewLines(task);
  if (review) sections.push({ id: "review", title: "REVIEW", markdown: bullet(review) });
  const proof = proofLines(task);
  if (proof) sections.push({ id: "prove", title: "PROVE", markdown: bullet(proof) });
  if ((task.completion?.blockingReasons ?? []).length) sections.push({ id: "completion", title: "Not yet eligible to complete", markdown: bullet(task.completion.blockingReasons) });
  return {
    id: task.taskId,
    intent: task.intent,
    tone,
    status: isAcceptedFinalizing(task) ? acceptedStatus : stateLabel(task.state),
    stage: stageLabel(task.stage),
    stageReason: stageSentence(task),
    stateReason: task.stateReason,
    streamVersion: task.streamVersion,
    project: folderName(task.operational?.project?.workspace),
    workspace: task.operational?.project?.workspace ?? "",
    lastActivity: ago(task.lastEventAt, now),
    notices: movedBackNotices(task),
    sections,
    strategy: task.executionStrategy ? strategyText(task.executionStrategy) : null,
    block: task.block ? { kind: task.block.kind, text: blockText(task.block), reason: task.block.reason } : null,
    unavailable: task.operational?.unavailable ?? [],
  };
}

export { quote };
