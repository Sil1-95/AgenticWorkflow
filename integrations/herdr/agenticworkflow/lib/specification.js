// The file-backed WHAT and HOW as the cockpit shows them. Pure.
//
// Both are the project's files. A gate carries only the decisions to take and which files an approval binds; the files themselves are read on demand
// with `aw spec show`, and whether the project still says what was offered or approved is the read model's own comparison (`operational.whatFiles` and
// `operational.howFiles`).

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

/** What differs between the two stages: its name, where the read model compares its files, and what they are called. */
const STAGES = {
  what: { name: "WHAT", files: "whatFiles", noun: "specification files" },
  how: { name: "HOW", files: "howFiles", noun: "design files" },
};

/** The comparison of `gate`'s files with the project's, or null when none was made. */
export const filesOf = (task, gate) => {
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

/** The latest gate of a stage whose approval still stands. */
export const approvedGate = (task, stage = "what") => [...(task?.gates ?? [])].reverse().find((g) => g.type === stage && g.status === "approved" && g[stage]) ?? null;

/** What a file of a proposal is, as the person reads it. */
export const fileRole = (role) => ROLES[role] ?? String(role ?? "").replace(/_/g, " ");

const decisionLine =(d) => `- ${d.choice}\n  \n  Stated in \`${d.artifact}\`${d.section ? `, ${d.section}` : ""}`;

const fileLine = (a) => `- \`${a.path}\` (${ROLES[a.role] ?? a.role})`;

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
  if (!basis) return `Semantic intent revision ${how.intentSemanticOrdinal} (\`${how.intentSemanticRevisionId}\`). No WHAT specification was in force.`;
  const approval = basisOf(task, gate);
  const standing = approval && approval.status !== "approved" ? " **That approval no longer stands.**" : "";
  return `The approved WHAT \`${basis.identity}\` (gate \`${basis.gateId}\`). This design belongs to exactly that approval.${standing}`;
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
    { heading: "Designed against", text: basisText(task, gate) },
    { heading: `${noun[0].toUpperCase()}${noun.slice(1)} an approval binds`, text: (proposal.artifacts ?? []).map(fileLine).join("\n") },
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
