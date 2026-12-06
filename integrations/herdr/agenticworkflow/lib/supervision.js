// The supervision surface of a task: what a person reads to understand and steer it. Pure.
//
// Three views answer three questions. Current: what is being done, what is authoritative now, why the workflow is here and what needs a person. Work: who is doing what and
// with which evidence. History: what changed, newest first. Technical identity (hashes, ids, sessions, event metadata) is collected apart as diagnostics.
//
// Nothing here is new workflow state. Every line is taken from the controller's read model as it is (states, currentness, requirements, blocks); this module only chooses words
// and groups them. No fact is read back from a rendered text, and no sentence is written for an agent.

import { endedUnpromoted, recoveryOf, unfinishedRecoveryOf } from "./finalization.js";
import { NO_CHANGE_RESULT, UNVERIFIED_TEXT, isAbortOnly, noChangeOf, pendingLabel, stageSentence, wasAccepted } from "./model.js";
import { approvedFileRole, approvedGate, fileRole, filesOf, promotedFiles, specificationOf } from "./specification.js";
import { ago, blockKindText, blockText, folderName, oneLine, roleLabel, shortFingerprint, stageLabel } from "./text.js";

export const TABS = [
  { id: "current", label: "Current" },
  { id: "work", label: "Work" },
  { id: "history", label: "History" },
];

export const DEFAULT_TAB = "current";

const FINISHED = new Set(["completed", "cancelled", "failed"]);
const humanize = (value) => String(value ?? "").replace(/_/g, " ").trim();
const sentence = (text) => `${text.charAt(0).toUpperCase()}${text.slice(1)}`;

// ---- title ---------------------------------------------------------------------------------------------------------------------

export const TITLE_MAX = 90;

/** A short title for a task and whether the whole text says more than it: the first sentence of the first line, bounded. */
export function titleOf(intent) {
  const full = String(intent ?? "").trim();
  const first = full.split(/\r?\n/).find((line) => line.trim()) ?? "";
  const line = first.replace(/^#+\s*/, "").trim();
  const title = oneLine(line.match(/^(.+?[.!?])(\s|$)/)?.[1] ?? line, TITLE_MAX);
  return { title, full, hasMore: full.replace(/\s+/g, " ") !== title };
}

// ---- assurance -----------------------------------------------------------------------------------------------------------------

/** What a block says about a proof that did not pass; the three stops are told apart because each asks something different of the person. */
export const PROOF_STOP = {
  proof_unresolved: { text: "PROOF STILL FAILING", detail: "The findings stand after the last permitted turn or after a fresh prover re-checked an unchanged candidate." },
  proof_inconclusive_pending: { text: "PROOF INCONCLUSIVE — REPAIR OPPORTUNITY PENDING", detail: "The agent has not yet had its one opportunity to make the claim establishable. Resume the workflow to give it that." },
  proof_inconclusive: { text: "PROOF INCONCLUSIVE — EVIDENCE REQUIRED", detail: "The agent had its opportunity and left the candidate unchanged. Evidence or an external condition is needed, not a code change." },
};

const proofStop = (task) => (task.state === "blocked" ? (PROOF_STOP[task.block?.kind] ?? null) : null);

const summary = (label, text, tone, detail = null, extra = {}) => ({ label, text, tone, detail, ...extra });

function verificationSummary(task) {
  const v = task.verification ?? {};
  const label = "Verification";
  const stale = v.currency === "stale";
  const run = (v.runs ?? []).find((r) => r.id === v.currentRunId) ?? (v.runs ?? []).at(-1);
  const failing = (run?.checks ?? []).filter((c) => c.outcome === "failed").map((c) => `${c.checkId}${c.summary ? `: ${oneLine(c.summary, 140)}` : ""}`);
  if (!v.outcome) return summary(label, FINISHED.has(task.state) ? "Not run" : "Not run yet", "muted", null, { state: "none" });
  if (v.outcome === "unavailable") return summary(label, stale ? "Not verified — earlier" : "Not verified", stale ? "muted" : "attention", UNVERIFIED_TEXT, { state: stale ? "stale" : "unavailable" });
  if (v.outcome === "passed") return summary(label, stale ? "Passed earlier — stale" : "Passed", stale ? "muted" : "good", null, { state: stale ? "stale" : "passed" });
  if (v.outcome === "failed") return summary(label, stale ? "Failed earlier — stale" : "Failed", stale ? "muted" : "blocked", failing.join("\n") || null, { state: stale ? "stale" : "failed", findings: stale ? [] : failing });
  return summary(label, sentence(humanize(v.outcome)), "muted", null, { state: "other" });
}

const requiredOf = (task, stage) => (task.requirements?.[stage]?.origin ?? "none") !== "none";

/** A sentence about what happens next, said only while something still can. */
const upcoming = (task, text) => (isAbortOnly(task) ? null : text);

function reviewSummary(task) {
  const r = task.review ?? {};
  const label = "Review";
  const round = (r.rounds ?? []).find((x) => x.isCurrent) ?? (r.rounds ?? []).at(-1);
  switch (r.status) {
    case "passed_current":
      return summary(label, "Passed", "good", null, { state: "passed" });
    case "passed_stale":
      return summary(label, "Passed earlier — stale", "muted", upcoming(task, "The task changed since; a fresh review is due."), { state: "stale" });
    case "changes_required": {
      const findings = (round?.findings ?? []).map((f) => ({ title: f.title, location: f.location, impact: f.impact, recommendation: f.recommendation }));
      return summary(label, "Findings", "attention", round?.summary ? oneLine(round.summary, 300) : null, { state: "findings", findings });
    }
    case "changes_required_stale":
      return summary(label, "Findings earlier — stale", "muted", upcoming(task, "The task changed since; a fresh review is due."), { state: "stale" });
    default:
      if (isAbortOnly(task)) return summary(label, requiredOf(task, "review") ? "None recorded" : "Not required", "muted", null, { state: requiredOf(task, "review") ? "none" : "not_required" });
      if (r.isDue) return summary(label, "Due", "attention", null, { state: "pending" });
      return requiredOf(task, "review") ? summary(label, "Pending", "muted", null, { state: "pending" }) : summary(label, "Not required", "muted", null, { state: "not_required" });
  }
}

function proofSummary(task) {
  const p = task.proof ?? {};
  const label = "Proof";
  const round = (p.rounds ?? []).find((x) => x.isCurrent) ?? (p.rounds ?? []).at(-1);
  const contract = (p.contracts ?? []).find((c) => c.isCurrent) ?? (p.contracts ?? []).at(-1);
  const claims = (round?.claims ?? [])
    .filter((c) => c.verdict !== "pass")
    .map((c) => ({ title: (contract?.claims ?? []).find((k) => k.id === c.claimId)?.statement ?? c.claimId, verdict: c.verdict, reason: c.summary }));
  const stop = proofStop(task);
  if (stop && (p.status === "failed" || p.status === "inconclusive")) return summary(label, stop.text, "blocked", stop.detail, { state: task.block.kind, findings: claims });
  switch (p.status) {
    case "passed_current":
      return summary(label, "Passed", "good", null, { state: "passed" });
    case "passed_stale":
      return summary(label, "Passed earlier — stale", "muted", upcoming(task, "The task changed since; a fresh proof is due."), { state: "stale" });
    case "failed":
      return summary(label, "Failed", "attention", upcoming(task, "The agent is revising; a fresh prover checks it afterwards."), { state: "failed", findings: claims });
    case "inconclusive":
      return summary(label, "Inconclusive", "attention", upcoming(task, "The agent has one opportunity to make the claim establishable."), { state: "inconclusive", findings: claims });
    case "not_passed_stale":
      return summary(label, "Did not pass earlier — stale", "muted", upcoming(task, "The task changed since; a fresh proof is due."), { state: "stale" });
    default:
      if (isAbortOnly(task)) return summary(label, requiredOf(task, "prove") ? "None recorded" : "Not required", "muted", null, { state: requiredOf(task, "prove") ? "none" : "not_required" });
      if (p.isContractMissing) return summary(label, "Pending — Proof Contract missing", "attention", "Project changes stay locked until the agent binds one.", { state: "pending" });
      if (p.isDue || requiredOf(task, "prove")) return summary(label, p.isDue ? "Due" : "Pending", p.isDue ? "attention" : "muted", null, { state: "pending" });
      return summary(label, "Not required", "muted", null, { state: "not_required" });
  }
}

/** The implementation as one summary: the concluded absence of a change, the latest revision and whether it stands, or nothing yet. */
export function implementationSummary(task) {
  const impl = task.implementation ?? {};
  const label = "Implementation";
  const noChange = noChangeOf(task);
  if (noChange) {
    const current = noChange.currency === "current";
    return summary(label, current ? NO_CHANGE_RESULT : `${NO_CHANGE_RESULT} — stale`, current ? "good" : "muted", oneLine(noChange.rationale, 240), { state: current ? "current" : "stale" });
  }
  if (!impl.latest) return summary(label, "Not started", "muted", null, { state: "none" });
  const detail = [`Revision for semantic revision ${impl.latest.semanticOrdinal}${impl.latest.targetsCurrentSemantics ? "" : " (older semantics)"}`, impl.hasProvisionalWork ? "provisional work in the working tree is not yet approved" : null].filter(Boolean).join("; ");
  if (impl.currency === "current") return summary(label, "Current", "good", detail, { state: "current" });
  return summary(label, "Stale — superseded", "attention", detail, { state: "stale" });
}

/** Verification, Review and Proof as three short summaries, each `{label, text, tone, detail, state, findings?}`. */
export function assuranceOf(task) {
  return [verificationSummary(task), reviewSummary(task), proofSummary(task)];
}

/** The findings that stand now, from whichever assurance produced them. */
export function findingsOf(task) {
  const out = [];
  const [verification, review, proof] = assuranceOf(task);
  for (const f of verification.findings ?? []) out.push({ source: "Verification", title: f, detail: null });
  for (const f of review.findings ?? []) out.push({ source: "Review", title: f.title, location: f.location, detail: [f.impact, f.recommendation && `Suggested: ${f.recommendation}`].filter(Boolean).map((t) => oneLine(t, 220)).join(" → ") });
  for (const f of proof.findings ?? []) out.push({ source: "Proof", title: f.title, verdict: humanize(f.verdict), detail: oneLine(f.reason, 260) });
  return out;
}

// ---- WHAT / HOW ----------------------------------------------------------------------------------------------------------------

const STAGE_NAME = { what: "WHAT", how: "HOW" };

/** Whether a stage's approval is currently required of this task. */
const needed = (task, stage) => requiredOf(task, stage) || (task.gates ?? []).some((g) => g.type === stage);

/**
 * The comparison that can count against an approval of `gate`. While the record of a finalization guards the project, automatic or stopped, the files cannot be read at
 * all, which says nothing about the approval: the person's decision still binds, and only a comparison that was really made speaks against it.
 */
const comparisonOf = (task, gate) => {
  const files = filesOf(task, gate);
  return recoveryOf(task) && files?.status === "unavailable" ? null : files;
};

/** What an approval that stands is called: while a finalization is unfinished it binds, but no file on disk is said to be authoritative. */
const approvedText = (task) => (unfinishedRecoveryOf(task) ? "Approved — still binding" : "Approved — authoritative now");

/** Whether the task's approved files were promoted into the current specifications: it is completed by the person's ACCEPT, which finalizes them. */
const isFinalized = (task) => task.state === "completed" && wasAccepted(task);

/**
 * How an approval that stands lists its files. Once the task is over, the files as approved are provenance, kept apart as `approvedFiles` under `approvedHeading` and
 * read on demand from the task's preserved copies: `files` are then only the current ones a finalization promoted the approval into, and none where the task ended
 * without ACCEPT.
 */
function approvedFilesOf(task, gate) {
  const spec = specificationOf(gate);
  const finalized = isFinalized(task);
  if (!finalized && !endedUnpromoted(task)) return { files: filesList(task, gate[gate.type]), spec };
  return {
    files: finalized ? promotedFiles(task, gate) : [],
    approvedFiles: (gate[gate.type].artifacts ?? []).map((a) => ({ path: a.path, role: approvedFileRole(a.role) })),
    approvedHeading: finalized ? APPROVED_FILES_HEADING : UNPROMOTED_FILES_HEADING,
    spec: spec && { ...spec, noun: `approved ${spec.noun}` },
  };
}

/** The standing of an approval that was not superseded: authority while the task lives or once it is promoted, only history where it never will be. */
function standingApproval(task) {
  if (endedUnpromoted(task)) return { standing: "historical", text: "Approved — not promoted", tone: "muted" };
  return { standing: "current", text: approvedText(task), tone: "good" };
}

/** What an approval is where the files it was given for no longer bear it out, or where it was superseded. */
const STALE_APPROVAL = { standing: "stale", text: "Approved — stale", tone: "attention" };

/**
 * The file-backed WHAT and HOW: each one's authoritative identity, its files and whether it stands. `standing` is one of current, pending, stale, historical or required.
 * A stage the task neither requires nor has proposed is not listed.
 */
export function artifactsOf(task) {
  const out = [];
  for (const stage of ["what", "how"]) {
    if (!needed(task, stage)) continue;
    const name = STAGE_NAME[stage];
    const gates = (task.gates ?? []).filter((g) => g.type === stage);
    const approved = approvedGate(task, stage);
    const open = gates.find((g) => g.status === "open" && g[stage]);
    const invalidated = [...gates].reverse().find((g) => g.status === "invalidated" && g[stage]);
    const asking = open && task.pendingRequest?.gateId === open.id;
    const base = { stage, name, gate: null, files: [], approvedFiles: [], approvedHeading: null, summary: null, spec: null, note: null };

    if (approved) {
      // The project's files say nothing about an approval that was never promoted into them.
      const compared = endedUnpromoted(task) ? null : comparisonOf(task, approved);
      const drift = compared && compared.status !== "current" ? compared : null;
      const stale = !endedUnpromoted(task) && (approved.isCurrent === false || !!drift);
      out.push({
        ...base,
        gate: approved,
        ...(stale ? STALE_APPROVAL : standingApproval(task)),
        ...approvedFilesOf(task, approved),
        summary: approved[stage].summary,
        note: drift ? (drift.status === "drifted" ? "The project's files changed after the approval." : "The project's files cannot be checked against the approval.") : open ? `A newer ${name} is proposed${asking ? " and awaits your decision" : ""}.` : null,
      });
    } else if (open) {
      out.push({ ...base, gate: open, standing: "pending", text: asking ? "Proposed — awaiting your decision" : "Proposed — not approved yet", tone: "attention", files: filesList(task, open[stage]), summary: open[stage].summary, spec: specificationOf(open) });
    } else if (invalidated) {
      out.push({ ...base, gate: invalidated, standing: "historical", text: "Approval no longer applies", tone: "muted", files: filesList(task, invalidated[stage]), summary: invalidated[stage].summary, spec: specificationOf(invalidated), note: invalidated.invalidation?.reason ?? null });
    } else {
      out.push({ ...base, standing: "required", text: "Required — not proposed yet", tone: "muted" });
    }
  }
  return out;
}

const filesList = (task, proposal) => (proposal?.artifacts ?? []).map((a) => ({ path: a.path, role: fileRole(task, a.role) }));

/** The most files of one list the summary of a WHAT or HOW names; the rest are counted. */
const FILES_SHOWN = 3;

function listed(files) {
  const lines = files.slice(0, FILES_SHOWN).map((f) => `${f.path} — ${f.role}`);
  const more = files.length - lines.length;
  return more > 0 ? [...lines, `and ${more} more file${more === 1 ? "" : "s"}`] : lines;
}

export const APPROVED_FILES_HEADING = "As approved (provenance; the change has since been archived):";

export const UNPROMOTED_FILES_HEADING = "As approved (provenance; the task ended without ACCEPT, so nothing was promoted):";

/** The lines that name the files of one entry of `artifactsOf`: what stands now, then, apart and said to be so, what was approved. */
export function fileLines({ files, approvedFiles = [], approvedHeading }) {
  if (!approvedFiles.length) return listed(files);
  const nonePromoted = approvedHeading === APPROVED_FILES_HEADING ? ["No specification file was promoted from this approval."] : [];
  return [...(files.length ? listed(files) : nonePromoted), approvedHeading, ...listed(approvedFiles)];
}

// ---- why is the workflow here --------------------------------------------------------------------------------------------------

/** What each kind of pending request asks, why, and what it applies to: the person's required action. Null when nothing is asked of them. */
export function attentionOf(task) {
  const pending = task?.pendingRequest;
  const revision = task?.semanticRevision?.ordinal;
  const gate = pending ? (task.gates ?? []).find((g) => g.id === pending.gateId) : null;
  if (pending) {
    const title = pendingLabel(pending.kind);
    switch (pending.kind) {
      case "clarify_answer":
        return { kind: pending.kind, title, why: "The agent cannot continue without your answer.", appliesTo: `Its question: ${oneLine(gate?.clarification?.question, 200)}` };
      case "what_approval":
        return { kind: pending.kind, title, why: "Nothing is designed or implemented until the WHAT is approved.", appliesTo: `The proposed WHAT${gate?.what?.summary ? `: ${oneLine(gate.what.summary, 160)}` : ""} (semantic revision ${gate?.binding?.semanticOrdinal ?? revision})` };
      case "how_approval":
        return { kind: pending.kind, title, why: "Nothing is implemented until the HOW is approved.", appliesTo: `The proposed HOW${gate?.how?.summary ? `: ${oneLine(gate.how.summary, 160)}` : ""} (semantic revision ${gate?.binding?.semanticOrdinal ?? revision})` };
      case "accept_decision": {
        const noChange = noChangeOf(task, gate?.binding?.implementationRevisionId);
        return { kind: pending.kind, title: noChange ? `ACCEPT: ${NO_CHANGE_RESULT.toLowerCase()}` : "ACCEPT the result", why: "Everything the task requires is done; it completes only when you ACCEPT.", appliesTo: noChange ? `The agent's conclusion that no project change is required (semantic revision ${gate?.binding?.semanticOrdinal ?? revision})` : `The current implementation (semantic revision ${gate?.binding?.semanticOrdinal ?? revision})` };
      }
      case "native_agent_interaction":
        return { kind: pending.kind, title, why: "An agent is waiting for an answer in its own session. The cockpit never answers it for you.", appliesTo: "The agent's session" };
      default:
        return { kind: pending.kind, title, why: "A decision is waiting.", appliesTo: `Semantic revision ${revision}` };
    }
  }
  if (task?.state === "blocked") {
    const stop = proofStop(task);
    return { kind: "blocked", title: stop ? stop.text : "BLOCKED", why: blockText(task.block), appliesTo: `${stageLabel(task.stage) || "The task"} (semantic revision ${revision})` };
  }
  return null;
}


/**
 * Why the workflow is where it is: one sentence for the position, then the facts that produced it in the order they happened, each `{id, text, tone}`. Taken from the read
 * model's own requirements, gates, evidence and block; no prose is generated.
 */
export function whyOf(task) {
  const facts = [];
  const add = (id, text, tone = "muted") => facts.push({ id, text, tone });
  const pending = task.pendingRequest;
  const finished = FINISHED.has(task.state);

  for (const stage of ["what", "how"]) {
    const name = STAGE_NAME[stage];
    if (!needed(task, stage)) continue;
    const approved = approvedGate(task, stage);
    if (approved) {
      const compared = comparisonOf(task, approved);
      if (approved.isCurrent === false || (compared && compared.status !== "current")) add(`${stage}-stale`, `${name} approved, but its files or basis changed since`, "attention");
      else add(`${stage}-approved`, `${name} approved`, "good");
    } else if (pending?.gateType === stage) add(`${stage}-awaiting`, `Awaiting your approval for the ${name}`, "attention");
    else if ((task.gates ?? []).some((g) => g.type === stage && g.status === "invalidated")) add(`${stage}-invalidated`, `${name} approval no longer applies; it must be approved again`, "attention");
    else add(`${stage}-required`, `${name} required, not approved yet`);
  }

  for (const r of task.reclassifications ?? []) if (r.isActive) add(`reclassified-${r.id}`, `New evidence sent the task back to ${stageLabel(r.stage)}`, "attention");

  const implementing = ["implement", "verify", "review", "prove", "accept", "completion"].includes(task.stage) || task.implementation?.latest;
  const noChange = noChangeOf(task);
  if (noChange) add("no-change", `The agent concluded no project change is required (${noChange.currency})`, noChange.currency === "current" ? "good" : "muted");
  else if (task.stageReason === "proof_contract_owed") add("contract-owed", "Project changes are locked until the Proof Contract exists", "attention");
  else if (task.stageReason === "execution_not_yet_delegated") add("not-delegated", "This task needs a Worker; execution is not handed over yet", "attention");
  else if (task.stageReason === "implementation_stale") add("impl-stale", "The implementation was superseded, so it is redone", "attention");
  else if (implementing && !finished && task.stage !== "what" && task.stage !== "how" && task.stage !== "clarify") add("authorized", "Implementation authorized", "good");

  const [verification, review, proof] = assuranceOf(task);
  if (verification.state === "passed") add("verification", "Verification passed", "good");
  else if (verification.state === "failed") add("verification", "Verification failed", "blocked");
  else if (verification.state === "unavailable") add("verification", "Not verified: the project defines no check", "attention");

  if (requiredOf(task, "review") || review.state !== "not_required") {
    if (review.state === "passed") add("review", "Review passed", "good");
    else if (review.state === "findings") add("review", "The reviewer found unresolved issues", "attention");
    else if (review.state === "pending") add("review", review.text === "Due" ? "Independent review is due" : "Independent review required");
    else if (review.state === "stale") add("review", "The earlier review no longer applies; a fresh one is due");
  }
  if (requiredOf(task, "prove") || proof.state !== "not_required") {
    const stop = proofStop(task);
    if (proof.state === "passed") add("proof", "Formal proof passed", "good");
    else if (stop) add("proof", stop.text, "blocked");
    else if (proof.state === "failed") add("proof", "Proof failed; the agent is revising", "attention");
    else if (proof.state === "inconclusive") add("proof", "Proof inconclusive; the agent has one opportunity to make it establishable", "attention");
    else if (proof.state === "pending") add("proof", task.proof?.isContractMissing ? "Formal proof required; no Proof Contract yet" : "Formal proof required");
    else if (proof.state === "stale") add("proof", "The earlier proof no longer applies; a fresh one is due");
  }

  if (task.state === "completed") add("completed", wasAccepted(task) ? "You accepted the result" : "The task is complete", "good");
  else if (pending && pending.kind !== "native_agent_interaction") add("pending", `Awaiting your decision: ${pendingLabel(pending.kind).toLowerCase()}`, "attention");
  else if (pending) add("pending", "An agent is waiting for you in its own session", "attention");
  if (task.state === "blocked") add("blocked", blockKindText(task.block?.kind ?? "other"), "blocked");
  if (!finished && !pending && task.state !== "blocked" && !task.completion?.isEligible && (task.completion?.blockingReasons ?? []).length) add("not-eligible", `Not yet eligible to complete: ${task.completion.blockingReasons.map((r) => oneLine(r, 100)).join("; ")}`);

  return { headline: stageSentence(task), facts };
}

// ---- work ----------------------------------------------------------------------------------------------------------------------

/**
 * Who has the work now and what they may change, as the read model's stage, strategy and delegation say. `authority` is null where the model does not say.
 * @returns {{role: string|null, doing: string, authority: string|null}}
 */
export function assignmentOf(task) {
  const active = (task.delegations ?? []).find((d) => d.isActive);
  const idle = (doing) => ({ role: null, doing, authority: null });
  if (FINISHED.has(task.state)) return idle("Nothing: the task is finished.");
  if (task.state === "blocked") return idle("Nothing is running: the task is BLOCKED.");
  if (task.pendingRequest) return idle(`Waiting for you: ${pendingLabel(task.pendingRequest.kind).toLowerCase()}.`);
  switch (task.stage) {
    case "clarify":
      return { role: "primary", doing: "Clarifying the task.", authority: null };
    case "what":
      return { role: "primary", doing: "Preparing the WHAT.", authority: "May author the active specification/change artifacts; implementation files are locked." };
    case "how":
      return { role: "primary", doing: "Preparing the HOW.", authority: "May author the active specification/change artifacts; implementation files are locked." };
    case "implement":
      if (task.stageReason === "proof_contract_owed") return { role: "primary", doing: "Binding the Proof Contract.", authority: "Project changes are locked until the Proof Contract exists." };
      if (active) return { role: "worker", doing: `Implementing the delegated work: ${oneLine(active.brief, 160)}`, authority: "May change the project." };
      if (task.stageReason === "execution_not_yet_delegated") return { role: "primary", doing: "Handing execution to a Worker.", authority: "Does not implement itself under this strategy." };
      return { role: "primary", doing: "Implementing.", authority: "May change the project." };
    case "verify":
      return { role: "controller", doing: "Running verification.", authority: null };
    case "review":
      return { role: "reviewer", doing: "Independent review.", authority: "Non-implementing: may inspect and run verification commands; the candidate implementation must remain unchanged." };
    case "prove":
      return { role: "prover", doing: "Independent proof.", authority: "Non-implementing: may inspect and run verification commands; the candidate implementation must remain unchanged." };
    default:
      return idle(stageSentence(task));
  }
}

/** Who is named in an assignment: a role, or the controller itself. */
export const actorLabel = (role) => (role === "controller" ? "Controller" : roleLabel(role));

/** The compact line Current shows for the work in progress, or null when nobody is working (a decision, a block or a finished task speaks for itself). */
export function nowLineOf(task) {
  const now = assignmentOf(task);
  return now.role ? `Now — ${actorLabel(now.role)}: ${now.doing}` : null;
}

/** The Proof Contract in force, as a short list of claims; null when there is none. */
export function contractOf(task) {
  const contract = (task.proof?.contracts ?? []).find((c) => c.isCurrent);
  if (!contract) return null;
  return { claims: (contract.claims ?? []).map((c) => oneLine(c.statement, 200)), rationale: oneLine(contract.rationale, 300) };
}

// ---- history -------------------------------------------------------------------------------------------------------------------

export const HISTORY_PAGE = 8;

const STANDING_TEXT = { current: "Current", stale: "Stale", pending: "Pending", historical: "" };

/** The label a history entry's standing is shown with: nothing for plain history, which is the default weight. */
export const standingText = (standing) => STANDING_TEXT[standing] ?? "";

const at = (iso) => {
  const t = Date.parse(iso ?? "");
  return Number.isFinite(t) ? t : null;
};

const gateName = { what: "WHAT", how: "HOW", accept: "result", clarify: "question" };

/**
 * What happened to the task, newest first: semantic entries, each `{id, kind, title, detail, at, standing, tone}`. `standing` is current, stale, pending or historical.
 * Controller internals are not entries; they are diagnostics.
 */
export function historyOf(task) {
  const out = [];
  const add = (e) => out.push({ detail: null, tone: "muted", standing: "historical", ...e, at: at(e.at) });
  const revisions = new Map([...(task.semanticRevisions ?? []), task.semanticRevision].filter(Boolean).map((r) => [r.id, r]));
  const revisionAt = (ordinal) => [...revisions.values()].find((r) => r.ordinal === ordinal)?.createdAt;

  add({ id: "created", kind: "task", title: "Task given", detail: oneLine(task.intent, 160), at: task.createdAt });
  for (const r of revisions.values()) {
    if (r.ordinal <= 1) continue;
    add({ id: `revision-${r.id}`, kind: "amendment", title: `Task changed — semantic revision ${r.ordinal}`, detail: r.explanation ? oneLine(r.explanation, 240) : humanize(r.kind), at: r.createdAt, standing: r.isCurrent ? "current" : "historical" });
  }
  for (const r of task.reclassifications ?? []) {
    add({ id: `reclassification-${r.id}`, kind: "reclassification", title: `New evidence sent the task back to ${stageLabel(r.stage)}`, detail: oneLine(r.reason, 240), at: revisionAt(r.semanticOrdinal) ?? task.lastEventAt, standing: r.isActive ? "current" : "historical", tone: "attention" });
  }

  for (const g of task.gates ?? []) {
    const name = gateName[g.type] ?? humanize(g.type);
    const proposal = g[g.type];
    const stale = g.status === "approved" && g.isCurrent === false;
    if (g.type === "clarify") {
      add({ id: `gate-${g.id}-opened`, kind: "gate", title: "The agent asked a question", detail: oneLine(g.clarification?.question, 200), at: g.openedAt, standing: g.status === "open" ? "pending" : "historical" });
      if (g.decision) add({ id: `gate-${g.id}-decided`, kind: "gate", title: "You answered", detail: oneLine(g.decision.answer, 200), at: g.decision.decidedAt });
      continue;
    }
    add({ id: `gate-${g.id}-opened`, kind: "gate", title: g.type === "accept" ? "The result was ready for ACCEPT" : `${name} proposed`, detail: oneLine(proposal?.summary, 200) || null, at: g.openedAt, standing: g.status === "open" ? "pending" : "historical" });
    const decision = g.decision;
    if (g.status === "approved" || g.status === "accepted") add({ id: `gate-${g.id}-decided`, kind: "gate", title: g.type === "accept" ? "You accepted the result" : `${name} approved`, at: decision?.decidedAt ?? g.openedAt, standing: endedUnpromoted(task) ? "historical" : stale ? "stale" : g.isCurrent ? "current" : "historical", tone: "good" });
    else if (g.status === "changes_requested") add({ id: `gate-${g.id}-decided`, kind: "gate", title: `You requested changes to the ${name}`, detail: oneLine(decision?.feedback, 200) || null, at: decision?.decidedAt ?? g.openedAt });
    else if (g.status === "cancelled") add({ id: `gate-${g.id}-decided`, kind: "gate", title: `The ${name} proposal was withdrawn`, at: decision?.decidedAt ?? g.openedAt });
    else if (g.status === "invalidated") {
      const reclassified = (task.reclassifications ?? []).find((r) => r.id === g.invalidation?.reclassificationId);
      const successor = (task.gates ?? []).find((x) => x.id === g.invalidation?.supersededByGateId);
      add({ id: `gate-${g.id}-invalidated`, kind: "gate", title: `${name} approval no longer applies`, detail: oneLine(g.invalidation?.reason, 220), at: (reclassified && revisionAt(reclassified.semanticOrdinal)) ?? successor?.openedAt ?? decision?.decidedAt ?? g.openedAt, tone: "attention" });
    }
  }

  for (const r of task.implementation?.revisions ?? []) {
    const latestNow = r.isLatest && task.implementation.currency === "current";
    add({ id: `implementation-${r.id}`, kind: "implementation", title: r.noChange ? `Concluded: ${NO_CHANGE_RESULT.toLowerCase()}` : "Implementation recorded", detail: `For semantic revision ${r.semanticOrdinal}${r.noChange ? ` — ${humanize(r.noChange.category)}` : ""}`, at: r.createdAt, standing: latestNow ? "current" : r.isLatest ? "stale" : "historical" });
  }
  for (const run of task.verification?.runs ?? []) {
    const word = run.outcome === "unavailable" ? "Verification not run (no check defined)" : `Verification ${run.outcome}`;
    const failing = (run.checks ?? []).filter((c) => c.outcome === "failed").map((c) => c.checkId);
    add({ id: `verification-${run.id}`, kind: "verification", title: word, detail: failing.length ? `Failing: ${failing.join(", ")}` : null, at: run.timestamp, standing: run.isCurrent && task.verification.currency === "current" ? "current" : run.isCurrent ? "stale" : "historical", tone: run.outcome === "failed" ? "blocked" : run.outcome === "passed" ? "good" : "muted" });
  }
  for (const r of task.review?.rounds ?? []) {
    add({ id: `review-${r.id}`, kind: "review", title: `Review round ${r.round}: ${r.verdict === "pass" ? "passed" : "changes required"}`, detail: oneLine(r.summary, 220), at: r.recordedAt, standing: r.isCurrent ? (task.review.status?.endsWith("_stale") ? "stale" : "current") : "historical", tone: r.verdict === "pass" ? "good" : "attention" });
  }
  for (const r of task.proof?.rounds ?? []) {
    add({ id: `proof-${r.id}`, kind: "proof", title: `Proof round ${r.round}: ${humanize(r.verdict)}`, detail: oneLine(r.summary, 220), at: r.recordedAt, standing: r.isCurrent ? (task.proof.status?.endsWith("_stale") ? "stale" : "current") : "historical", tone: r.verdict === "pass" ? "good" : "attention" });
  }

  if (task.state === "blocked") add({ id: "blocked", kind: "block", title: "The task is BLOCKED", detail: oneLine(blockText(task.block), 220), at: task.lastEventAt, standing: "current", tone: "blocked" });
  if (task.state === "completed") add({ id: "completed", kind: "task", title: "Task completed", at: task.lastEventAt, standing: "current", tone: "good" });
  if (task.state === "cancelled" || task.state === "failed") add({ id: "ended", kind: "task", title: `Task ${task.state}`, at: task.lastEventAt, standing: "current", tone: "blocked" });

  return out.map((e, order) => ({ ...e, order })).sort((a, b) => (b.at ?? 0) - (a.at ?? 0) || b.order - a.order);
}

/** The part of the history shown when `shown` entries are asked for, and what the control to show more says (null when everything is shown). */
export function historyWindow(entries, shown = HISTORY_PAGE) {
  const visible = entries.slice(0, shown);
  const remaining = entries.length - visible.length;
  return { visible, remaining, more: remaining > 0 ? `Show earlier (${remaining} more)` : null };
}

/** An entry with its relative time, for display. */
export const stamped = (entry, now = Date.now()) => ({ ...entry, when: entry.at ? ago(new Date(entry.at).toISOString(), now) : "" });

// ---- diagnostics ---------------------------------------------------------------------------------------------------------------

/** The technical identity of the task as `[label, value]` rows: ids, hashes, sessions and read-model metadata. Collected apart, never in the primary views. */
export function diagnosticsOf(task) {
  const rows = [];
  const add = (label, value) => {
    if (value !== null && value !== undefined && value !== "") rows.push([label, String(value)]);
  };
  add("Task", task.taskId);
  add("Event stream version", task.streamVersion);
  add("Read model schema", task.schemaVersion);
  add("Semantic revision", `${task.semanticRevision?.ordinal} · ${task.semanticRevision?.id}`);
  const latest = task.implementation?.latest;
  if (latest) add("Implementation revision", `${latest.id} · fingerprint ${shortFingerprint(latest.fingerprint)}`);
  if (task.verification?.currentRunId) add("Verification run", task.verification.currentRunId);
  for (const a of artifactsOf(task)) {
    if (!a.gate) continue;
    add(`${a.name} gate`, a.gate.id);
    add(`${a.name} identity`, a.gate[a.stage]?.identity);
    add(`${a.name} content hash`, a.gate[a.stage]?.contentHash);
  }
  const contract = (task.proof?.contracts ?? []).find((c) => c.isCurrent);
  if (contract) add("Proof Contract", `${contract.id} · ${contract.contentHash}`);
  for (const r of task.roles ?? []) if (r.session) add(`${roleLabel(r.role)} session`, r.session);
  for (const r of task.review?.rounds ?? []) if (r.isCurrent) add("Review report hash", r.reportHash);
  for (const r of task.proof?.rounds ?? []) if (r.isCurrent) add("Proof report hash", r.reportHash);
  const op = task.operational;
  add("Workspace", op?.project?.workspace);
  add("Configuration", op?.project?.configPath);
  add("Configuration hash", op?.project?.configSha256);
  add("Run created", op?.project?.runCreatedAt);
  add("Agent liveness", op?.liveness);
  add("Working tree", op?.workingTree);
  add("Finalization", op?.finalization?.fingerprint);
  const process = op?.lastProcess;
  if (process) add("Last process", `${process.outcome} (exit ${process.exitCode}) — ${process.reason}`);
  if ((op?.unavailable ?? []).length) add("Not available right now", op.unavailable.join(", "));
  add("Last event", task.lastEventAt);
  return rows;
}

/** A short line for the header: where the task lives and when it last moved. */
export const placeOf = (task, now = Date.now()) => `${folderName(task.operational?.project?.workspace)} · ${ago(task.lastEventAt, now)}`;
