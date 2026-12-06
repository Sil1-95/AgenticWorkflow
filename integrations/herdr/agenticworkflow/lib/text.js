// Product vocabulary and small text helpers. Pure: no Herdr, no I/O. Unknown values from a newer controller are shown humanized, never dropped.

const humanize = (value) => String(value ?? "").replace(/_/g, " ").trim();

export const STAGE_LABEL = {
  clarify: "CLARIFY",
  what: "WHAT",
  how: "HOW",
  implement: "IMPLEMENT",
  verify: "VERIFY",
  review: "REVIEW",
  prove: "PROVE",
  accept: "ACCEPT",
  completion: "COMPLETION",
  none: "",
};

export const STATE_LABEL = {
  running: "Running",
  awaiting_human: "Needs you",
  blocked: "BLOCKED",
  completed: "Completed",
  cancelled: "Cancelled",
  failed: "Failed",
};

export const stageLabel = (stage) => (stage in STAGE_LABEL ? STAGE_LABEL[stage] : humanize(stage).toUpperCase());
export const stateLabel = (state) => (state in STATE_LABEL ? STATE_LABEL[state] : humanize(state));

const STAGE_REASON = {
  awaiting_human_answer: "The agent asked a question and is waiting for your answer.",
  awaiting_human_approval: "A proposal is waiting for your decision.",
  awaiting_human_acceptance: "The work is waiting for your ACCEPT.",
  accepted_awaiting_completion: "Your ACCEPT is recorded. AgenticWorkflow is finalizing the specifications before the task completes.",
  proposal_not_yet_made: "The agent has not proposed it yet.",
  proposal_revision_owed: "The agent owes a revised proposal.",
  approval_invalidated: "An earlier approval no longer applies, so it must be approved again.",
  human_input_being_acted_on: "Your decision is being acted on.",
  initial_implementation: "The agent is implementing.",
  implementation_stale: "The implementation no longer matches what was approved, so it must be redone.",
  awaiting_verification: "The controller is verifying the implementation.",
  verification_failed: "Verification failed; the agent is fixing it.",
  review_due: "An independent review is due.",
  review_findings_owed: "The reviewer's findings are owed.",
  proof_contract_owed: "The agent owes a Proof Contract; nothing is implemented until it exists.",
  execution_not_yet_delegated: "The Primary has not handed execution to a Worker yet.",
  prove_due: "An independent proof is due.",
  proof_findings_owed: "The prover's findings are owed.",
  accept_gate_not_yet_opened: "The ACCEPT gate has not opened yet.",
  eligible_to_complete: "The work is eligible to complete.",
  terminal: "Finished.",
};

export const stageReasonText = (reason) => STAGE_REASON[reason] ?? humanize(reason);

/** Said in place of a stage's activity while a task is BLOCKED: that activity is what is still owed, not something anyone is doing. */
export const BLOCKED_STAGE_TEXT = "Nothing is running: the task is BLOCKED.";

const BLOCK_KIND = {
  recoverable_continuation: "The work was interrupted before it could finish. Resume the workflow to retry it.",
  runtime_failure: "The agent runtime failed.",
  unresolved_verification: "Verification still fails after the permitted turns.",
  what_stage_violated: "The WHAT stage was violated: the agent worked before the WHAT was approved, or never proposed a required WHAT.",
  how_stage_violated: "The HOW stage was violated: the agent worked before the HOW was approved, or never proposed a required HOW.",
  reviewer_modified_workspace: "The independent reviewer changed files it was only meant to read. The workspace was left untouched for you to inspect.",
  review_unresolved: "The independent REVIEW still requires changes after the last permitted turn.",
  prover_modified_workspace: "The independent prover changed files it was only meant to read. The workspace was left untouched for you to inspect.",
  proof_unresolved: "The PROVE stage still fails: the findings stand after the last permitted turn, or after a fresh prover re-checked an unchanged candidate.",
  proof_inconclusive: "The PROVE stage is inconclusive: evidence or an external condition is required, not a code change. Continue the workflow once it is available to run a fresh prover.",
  proof_inconclusive_pending: "The PROVE stage was inconclusive and the agent has not yet had its one opportunity to make the claim establishable (the turn limit came first). Continue the workflow to give it that opportunity; evidence is not yet said to be required.",
  native_interaction_unavailable: "The agent needed you in its own interface and its session ended before anyone could answer it.",
  no_project_change_observed: "The agent changed nothing and did not conclude that no change is required, so nothing was verified or completed.",
  execution_strategy_violated: "This task requires delegated execution: the Primary changed files itself, or never handed execution over.",
  other: "The task is blocked.",
};

export const blockKindText = (kind) => BLOCK_KIND[kind] ?? humanize(kind);

/** Markers the controller writes into a block's reason, for stops that the block kind alone does not tell apart. */
const BLOCK_MARKER = {
  worker_unavailable: "The Worker could not be started, so nothing was delegated. Make its profile launchable or change it, then resume the workflow.",
  worker_unbound: "The Primary asked to delegate execution and no Worker profile is selected. Choose one, then resume the workflow.",
};

export const blockMarker = (block) => Object.keys(BLOCK_MARKER).find((marker) => String(block?.reason ?? "").includes(`${marker}:`)) ?? null;

/** Why a task is BLOCKED, as precisely as the read model says. */
export const blockText = (block) => BLOCK_MARKER[blockMarker(block)] ?? blockKindText(block?.kind ?? "other");

/** The roles a person selects profiles for, in the order they are shown. */
export const ROLES = ["primary", "worker", "reviewer", "prover"];

const ROLE = { primary: "Primary", worker: "Worker", reviewer: "Reviewer", prover: "Prover" };
export const roleLabel = (role) => ROLE[role] ?? humanize(role);

/** What each role is for, in a few words: said wherever a profile is chosen for it. */
export const ROLE_HELP = {
  primary: "Owns the task. Always starts.",
  worker: "Used only when execution is delegated.",
  reviewer: "Fresh independent review when required.",
  prover: "Independent proof when required.",
};

export const DEFAULT_STRATEGY = "adaptive";

/** The execution strategies, in the order they are offered. A strategy says who implements; it adds and removes no stage. */
export const STRATEGIES = [
  { id: "adaptive", label: "Adaptive", help: "The Primary decides whether separate execution has a concrete benefit." },
  { id: "primary_only", label: "Primary only", help: "The Primary performs implementation itself." },
  { id: "delegate_execution", label: "Delegate execution", help: "The Primary owns the task; the Worker implements it." },
];

const strategyEntry = (strategy) => STRATEGIES.find((s) => s.id === strategy) ?? null;
export const isStrategy = (strategy) => !!strategyEntry(strategy);
export const strategyText = (strategy) => strategyEntry(strategy)?.label ?? humanize(strategy);
export const strategyHelp = (strategy) => strategyEntry(strategy)?.help ?? null;

const MISSING_REASON = {
  work_requires_primary: "Work cannot start: the Primary role has no profile.",
  delegation_required: "This task requires delegated execution and the Worker has no profile.",
  delegation_requested: "The Primary asked to delegate execution and the Worker has no profile.",
  review_required: "An independent REVIEW is required and the Reviewer has no profile.",
  prove_required: "An independent PROVE is required and the Prover has no profile.",
};
export const missingReasonText = (reason) => MISSING_REASON[reason] ?? humanize(reason);

export const HARNESS_LABEL = { "claude-code": "Claude Code", pi: "Pi" };
export const harnessLabel = (harness) => HARNESS_LABEL[harness] ?? (harness ? String(harness) : "unknown harness");

const NATIVE_DEFAULT = "native default";

/** How a profile is always shown: profile id → harness → model (or native default) → reasoning (or native default). */
export function describeProfile({ profile, harness, model, reasoning }) {
  return [profile, harnessLabel(harness), model ?? NATIVE_DEFAULT, reasoning ?? NATIVE_DEFAULT].join(" → ");
}

export const shortId = (id) => (typeof id === "string" ? id.slice(0, 8) : "");

/** The first characters of a fingerprint's digest, without the kind written before it (`git-worktree-sha256:3f9a…`): as many as `aw status` shows. */
export const shortFingerprint = (fingerprint) => (typeof fingerprint === "string" ? fingerprint.slice(fingerprint.lastIndexOf(":") + 1).slice(0, 12) : "");

/** A path as the person reads it: a Windows (drive-letter or UNC) path with backslashes, however it was written. Never a path to compare or to pass on. */
export function displayPath(path) {
  const text = String(path ?? "");
  return /^([a-zA-Z]:|\\\\|\/\/)/.test(text) ? text.replace(/\//g, "\\") : text;
}

/** "just now", "3 min ago", "2 h ago", or the date. `now` is injected so it is testable. */
export function ago(iso, now = Date.now()) {
  const then = Date.parse(iso ?? "");
  if (!Number.isFinite(then)) return "";
  const seconds = Math.max(0, Math.round((now - then) / 1000));
  if (seconds < 45) return "just now";
  if (seconds < 3600) return `${Math.round(seconds / 60)} min ago`;
  if (seconds < 86400) return `${Math.round(seconds / 3600)} h ago`;
  return new Date(then).toISOString().slice(0, 10);
}

/** The last path segment, for a compact project name. */
export function folderName(path) {
  const parts = String(path ?? "").split(/[\\/]+/).filter(Boolean);
  return parts.length ? parts[parts.length - 1] : String(path ?? "");
}

/** One line of free text, bounded, for a list row. */
export function oneLine(text, max = 90) {
  const flat = String(text ?? "").replace(/\s+/g, " ").trim();
  return flat.length <= max ? flat : `${flat.slice(0, max - 1)}…`;
}

/** A backslash before each `&` of one line outside its code spans, so `&lt;` is shown as written and not as `<`. Backslashes already in front are counted, so `\&` stays one escaped `&`. */
function escapeLine(line) {
  const escape = (text) => text.replace(/(\\*)&/g, (all, slashes) => (slashes.length % 2 === 0 ? `${slashes}\\&` : all));
  let out = "";
  let plain = "";
  let i = 0;
  while (i < line.length) {
    if (line[i] !== "`") {
      plain += line[i++];
      continue;
    }
    let end = i;
    while (line[end] === "`") end += 1;
    const ticks = line.slice(i, end);
    let close = end;
    let found = -1;
    while ((close = line.indexOf(ticks, close)) >= 0) {
      let after = close + ticks.length;
      if (line[close - 1] !== "`" && line[after] !== "`") {
        found = after;
        break;
      }
      close = after;
    }
    if (found < 0) {
      plain += ticks;
      i = end;
      continue;
    }
    out += escape(plain) + line.slice(i, found);
    plain = "";
    i = found;
  }
  return out + escape(plain);
}

/**
 * Markdown text with no entity read in it (`&lt;` stays `&lt;`). Together with the text view's `raw_html(false)`, which shows `<name>`, `List<string>` or `<script>` as text, what an
 * agent or a person wrote about a change is shown as it was written, so a decision is never taken over text the cockpit hid. Code spans and fenced blocks are left as they are,
 * since markdown already shows those literally; the cockpit's own markup is plain markdown. A pure function of the text: the stored artifact is never changed.
 */
export function literalMarkdown(text) {
  let fence = null;
  return String(text ?? "")
    .split("\n")
    .map((line) => {
      if (fence) {
        const close = line.match(/^ {0,3}(`{3,}|~{3,})\s*$/);
        if (close && close[1][0] === fence[0] && close[1].length >= fence.length) fence = null;
        return line;
      }
      const open = line.match(/^ {0,3}(`{3,}|~{3,})/);
      if (open) {
        fence = open[1];
        return line;
      }
      return escapeLine(line);
    })
    .join("\n");
}
