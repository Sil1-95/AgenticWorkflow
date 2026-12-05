// The file-backed WHAT and HOW as the cockpit shows them. Pure.
//
// Both are the project's files. A gate carries only the decisions to take and which files an approval binds; the files themselves are read on demand
// with `aw spec show`, and whether the project still says what was offered or approved is the read model's own comparison (`operational.whatFiles` and
// `operational.howFiles`).

import { recoversByItself, recoveryOf, unfinishedRecoveryOf } from "./finalization.js";

/** The most of one file the cockpit puts on screen; the rest is read in the project or with `aw spec show`. */
export const MAX_SHOWN = 100000;

const ROLES = {
  current_what: "current specification",
  change_proposal: "change proposal",
  change_what: "change specification",
  change_metadata: "change metadata",
  current_how: "current design",
  change_how: "change design",
};

/** The same files while a finalization is unfinished: what was designed against, since nothing on disk may be called current then. */
const BASIS_ROLES = { current_what: "specification basis", current_how: "design basis" };

/** What differs between the two stages: its name, where the read model compares its files, and what they are called. */
const STAGES = {
  what: { name: "WHAT", files: "whatFiles", noun: "specification files" },
  how: { name: "HOW", files: "howFiles", noun: "design files" },
};

/**
 * The comparison of `gate`'s files with the project's, or null when none was made. None is made for a task whose ACCEPT is recorded: its files are being finalized into the
 * current specifications, so they cannot be read until that is done and say nothing about whether the approval still stands (the task says so itself).
 */
export const filesOf = (task, gate) => {
  if (task?.stageReason === "accepted_awaiting_completion") return null;
  const files = task?.operational?.[STAGES[gate?.type]?.files];
  return files && files.gateId === gate.id ? files : null;
};

/** The comparison of `gate`'s files when it no longer says they are what the gate names, else null. */
const differing = (task, gate) => {
  const files = filesOf(task, gate);
  return files && files.status !== "current" ? files : null;
};

/** The approved WHAT gate a HOW gate was designed against, or null. */
const basisOf = (task, gate) => (task?.gates ?? []).find((g) => g.id === gate?.how?.whatBasis?.gateId) ?? null;

/** Whether the files of these gates cannot be vouched for only until the controller has finished a finalization by itself: none was read and found different. */
function awaitsRecovery(task, gates) {
  const found = gates.map((gate) => differing(task, gate)).filter(Boolean);
  return recoversByItself(task) && found.length > 0 && found.every((files) => files.status === "unavailable");
}

/** The same for a decision about the proposal of `gate`. */
export const proposalAwaitsRecovery = (task, gate) => awaitsRecovery(task, [basisOf(task, gate), gate]);

/** The same for accepting a result, which is judged against what is approved. */
export const approvedAwaitsRecovery = (task) => awaitsRecovery(task, Object.keys(STAGES).map((stage) => approvedGate(task, stage)));

/** Why the files no longer stand behind a decision about `gate`, or null while nothing says so. A design also rests on the files of its approved WHAT. */
export function filesProblem(task, gate) {
  const basis = differing(task, basisOf(task, gate));
  if (basis)
    return basis.status === "drifted"
      ? "The specification files of its approved WHAT changed, so this design cannot be approved as it stands."
      : "The specification files of its approved WHAT cannot be checked, so nothing can be approved on them as they stand.";
  const files = differing(task, gate);
  if (!files) return null;
  const { noun } = STAGES[gate.type];
  return files.status === "drifted"
    ? `The ${noun} changed after this was offered, so it cannot be approved as it stands.`
    : `The ${noun} cannot be checked, so nothing can be approved on them as they stand.`;
}

/** The same for what is approved and a result is judged against: the WHAT, then the HOW. */
export function approvedProblem(task) {
  for (const stage of Object.keys(STAGES)) {
    const files = differing(task, approvedGate(task, stage));
    if (!files) continue;
    const { noun } = STAGES[stage];
    return files.status === "drifted"
      ? `The approved ${noun} changed, so this result cannot be accepted.`
      : `The approved ${noun} cannot be checked, so this result cannot be accepted now.`;
  }
  return null;
}

/**
 * Why the controller would refuse an answer to the task's question, or null. An answer lets the work go on under what is approved, so the project's files must still
 * say it. Files that cannot be read only while a finalization record guards them do not count: the controller finishes that before it looks.
 */
export function answerProblem(task) {
  for (const stage of Object.keys(STAGES)) {
    const files = differing(task, approvedGate(task, stage));
    if (!files || (files.status === "unavailable" && recoveryOf(task))) continue;
    const { noun } = STAGES[stage];
    const why = files.status === "drifted" ? `The approved ${noun} changed` : `The approved ${noun} cannot be checked`;
    return `${why}, so this question cannot be answered: the work would go on under an approval the project no longer bears out. Restore the approved files, or abort and start the task again from the specifications as they are now.`;
  }
  return null;
}

/** The file of a change that each stage promotes into the capability's current one on ACCEPT. */
const PROMOTED = {
  what: { proposed: "change_what", file: "spec.md", current: "current_what" },
  how: { proposed: "change_how", file: "design.md", current: "current_how" },
};

/** The same files as a recovery leaves them to be called: where an approval of `task` was promoted, which nothing may call current while one is unfinished. */
const PROMOTED_ROLES = { current_what: "promoted specification", current_how: "promoted design" };

/** What a file as approved is once the approval is finalized: the current files it was made against are only its basis by then. */
export const approvedFileRole = (role) => BASIS_ROLES[role] ?? ROLES[role] ?? String(role ?? "").replace(/_/g, " ");

/**
 * Where an accepted and finalized `gate` of `task` was promoted: for each capability file of its change, the file of the same capability under the current
 * specifications, as `{path, role}`. The gate keeps naming what was approved, where it was approved; the change has since been archived. A file that belongs to no
 * capability, or that the approval only rested on, was promoted nowhere.
 */
export function promotedFiles(task, gate) {
  const proposal = gate?.[gate.type];
  if (!proposal) return [];
  const { proposed, file, current } = PROMOTED[gate.type];
  const changed = `${proposal.root}/changes/${proposal.change}/specs/`;
  return (proposal.artifacts ?? [])
    .filter((a) => a.role === proposed && a.path.startsWith(changed) && a.path.endsWith(`/${file}`))
    .map((a) => ({ path: `${proposal.root}/specs/${a.path.slice(changed.length)}`, role: (unfinishedRecoveryOf(task) ? PROMOTED_ROLES : ROLES)[current] }));
}

/** The latest gate of a stage whose approval still stands. */
export const approvedGate = (task, stage = "what") => [...(task?.gates ?? [])].reverse().find((g) => g.type === stage && g.status === "approved" && g[stage]) ?? null;

/** What a file of a proposal of `task` is, as the person reads it. */
export const fileRole = (task, role) => (unfinishedRecoveryOf(task) ? BASIS_ROLES[role] : null) ?? ROLES[role] ?? String(role ?? "").replace(/_/g, " ");

const decisionLine =(d) => `- ${d.choice}\n  \n  Stated in \`${d.artifact}\`${d.section ? `, ${d.section}` : ""}`;

const fileLine = (task, a) => `- \`${a.path}\` (${fileRole(task, a.role)})`;

function filesText(files) {
  if (!files) return null;
  if (files.status === "current") return "The project's files say what is named here.";
  const differences = (files.differences ?? []).map((d) => `- ${d}`).join("\n");
  return files.status === "drifted" ? `**Changed since:**\n\n${differences}` : `Not checked:\n\n${differences}`;
}

/** What a design was made against: the one approved WHAT it belongs to and whether that approval still stands, or else the task's intent alone. */
function basisText(task, gate) {
  const how = gate.how;
  if (!how) return null;
  const basis = how.whatBasis;
  if (!basis) return `Semantic intent revision ${how.intentSemanticOrdinal}. No WHAT specification was in force.`;
  const approval = basisOf(task, gate);
  const standing = approval && approval.status !== "approved" ? " **That approval no longer stands.**" : "";
  return `The approved WHAT of this change. This design belongs to exactly that approval.${standing}`;
}

/** The order a review reads in: what changed since the proposal the person decided, then against current truth, then what is new, then what is only read. */
const REVIEW_ORDER = ["since_reviewed", "against_current", "new_artifact", "reads"];

/** The review the read model made of `gate`, or null when it made none (or made it of another gate). */
export const reviewOf = (task, gate) => {
  const review = task?.operational?.review;
  return review && review.gateId === gate?.id ? review : null;
};

/** A heading of the controller's review as it reads for `task`: while a finalization is unfinished what a proposal was compared with is its basis, not something current. */
const headingOf = (task, heading) => (unfinishedRecoveryOf(task) ? String(heading).replace(/current (design|specification)/g, "$1 basis") : heading);

/**
 * What changed in a proposal, as card sections: the decision surface for a person who already knows the rest. Each capability is one section (a design is never
 * merged with another's); within it what changed since the revision they last decided comes first and current truth against the proposal follows as context. A
 * new artifact is a concise outline. Text of the files is shown as written in a fence, never interpreted. The whole artifacts stay on demand (`specificationOf`);
 * an approval binds them and what they were made against, never this view.
 */
export function reviewSections(task, gate) {
  const review = reviewOf(task, gate);
  if (!review) return [];
  const parts = [...(review.sections ?? [])]
    .sort((a, b) => REVIEW_ORDER.indexOf(a.kind) - REVIEW_ORDER.indexOf(b.kind))
    .map((s) => ({ ...s, heading: headingOf(task, s.heading) }));
  const groups = new Map();
  for (const part of parts) {
    const key = part.capability ?? `${part.path}\n${part.heading}`;
    if (!groups.has(key)) groups.set(key, { capability: part.capability, parts: [] });
    groups.get(key).parts.push(part);
  }
  const intro = review.reviewed
    ? `This is proposal ${review.ordinal}. You decided proposal ${review.reviewed} before, so what changed since then comes first.`
    : "Only what changed is shown. Nothing here is what an approval binds: that is the complete files, listed below.";
  const out = [{ heading: `What changed in this ${review.stage}`, text: intro }];
  for (const { capability, parts: members } of groups.values()) {
    // A section that belongs to no capability is headed by its own title: that title is not said again inside it.
    const part = (m, headed) => {
      if (headed) return m.body ? fenced(m.body) : m.path ? `\`${m.path}\`` : "";
      return m.body ? `**${m.heading}**\n\n${fenced(m.body)}` : `**${m.heading}**${m.path ? `: \`${m.path}\`` : ""}`;
    };
    out.push({ heading: capability ? `Capability: ${capability}` : members[0].heading, text: members.map((m, i) => part(m, !capability && i === 0)).join("\n\n") });
  }
  return out;
}

/** The bounded decision surface of one WHAT or HOW gate, what it binds and how its files stand, as card sections. */
export function proposalSections(task, gate, stage = gate?.type) {
  const { name, noun } = STAGES[stage];
  const proposal = gate?.[stage];
  if (!proposal) return [{ heading: name, text: "The proposal is not available." }];
  const basis = differing(task, basisOf(task, gate));
  return [
    { heading: "Summary", text: proposal.summary },
    { heading: "Decisions", text: (proposal.decisions ?? []).map(decisionLine).join("\n") },
    ...reviewSections(task, gate),
    { heading: "Designed against", text: basisText(task, gate) },
    { heading: `${noun[0].toUpperCase()}${noun.slice(1)} an approval binds`, text: (proposal.artifacts ?? []).map((a) => fileLine(task, a)).join("\n") },
    { heading: "Project files", text: filesText(filesOf(task, gate)) },
    { heading: "Files of its approved WHAT", text: filesText(basis) },
  ].filter((s) => s.text);
}

/** What can be read of `gate`'s files on demand, or null when it names none. */
export function specificationOf(gate) {
  const paths = (gate?.[gate.type]?.artifacts ?? []).map((a) => a.path);
  return paths.length ? { gateId: gate.id, stage: gate.type, noun: STAGES[gate.type].noun, paths } : null;
}

/** `text` as written, in a fence its own backticks cannot close. */
export const fenced = (text) => {
  let fence = "```";
  while (text.includes(fence)) fence += "`";
  return `${fence}\n${text}\n${fence}`;
};

/** One card section per file read: Markdown as it is, anything else as written, a failure as its explanation. */
export function fileSections(files) {
  return files.map(({ path, text, error }) => {
    if (error) return { heading: path, text: error };
    const cut = text.length > MAX_SHOWN;
    const shown = cut ? text.slice(0, MAX_SHOWN) : text;
    const body = path.endsWith(".md") ? shown : fenced(shown);
    return { heading: path, text: cut ? `${body}\n\n*Cut here for display (${text.length} characters). Read the whole file in the project or with \`aw spec show\`.*` : body };
  });
}
