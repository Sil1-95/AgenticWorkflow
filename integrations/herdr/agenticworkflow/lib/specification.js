// The file-backed WHAT as the cockpit shows it. Pure.
//
// The specification is the project's files. A gate carries only the decisions to take and which files an approval binds; the files themselves are read on demand
// with `aw spec show`, and whether the project still says what was offered or approved is the read model's own comparison (`operational.whatFiles`).

/** The most of one file the cockpit puts on screen; the rest is read in the project or with `aw spec show`. */
export const MAX_SHOWN = 100000;

const ROLES = { current_what: "current specification", change_proposal: "change proposal", change_what: "change specification", change_metadata: "change metadata" };

/** The comparison of `gate`'s files with the project's, or null when none was made. */
export const filesOf = (task, gate) => {
  const files = task?.operational?.whatFiles;
  return files && files.gateId === gate?.id ? files : null;
};

/** Why the files no longer stand behind a decision about `gate`, or null while nothing says so. */
export function filesProblem(task, gate) {
  const files = filesOf(task, gate);
  if (!files || files.status === "current") return null;
  return files.status === "drifted"
    ? "The specification files changed after this was offered, so it cannot be approved as it stands."
    : "The specification files cannot be checked, so nothing can be approved on them as they stand.";
}

/** The same for the approved WHAT a result is judged against. */
export function approvedProblem(task) {
  const gate = approvedGate(task);
  const files = gate ? filesOf(task, gate) : null;
  if (!files || files.status === "current") return null;
  return files.status === "drifted" ? "The approved specification files changed, so this result cannot be accepted." : "The approved specification files cannot be checked, so this result cannot be accepted now.";
}

/** The latest WHAT gate whose approval still stands. */
export const approvedGate = (task) => [...(task?.gates ?? [])].reverse().find((g) => g.type === "what" && g.status === "approved" && g.what) ?? null;

const decisionLine = (d) => `- ${d.choice}\n  \n  Stated in \`${d.artifact}\`${d.section ? `, ${d.section}` : ""}`;

const fileLine = (a) => `- \`${a.path}\` (${ROLES[a.role] ?? a.role})`;

function filesText(files) {
  if (!files) return null;
  if (files.status === "current") return "The project's files say what is named here.";
  const differences = (files.differences ?? []).map((d) => `- ${d}`).join("\n");
  return files.status === "drifted" ? `**Changed since:**\n\n${differences}` : `Not checked:\n\n${differences}`;
}

/** The bounded decision surface of one WHAT gate, the files it binds and how they stand, as card sections. */
export function whatSections(task, gate) {
  const what = gate?.what;
  if (!what) return [{ heading: "WHAT", text: "The proposal is not available." }];
  return [
    { heading: "Summary", text: what.summary },
    { heading: "Decisions", text: (what.decisions ?? []).map(decisionLine).join("\n") },
    { heading: "Specification files an approval binds", text: (what.artifacts ?? []).map(fileLine).join("\n") },
    { heading: "Project files", text: filesText(filesOf(task, gate)) },
  ].filter((s) => s.text);
}

/** What can be read of `gate`'s files on demand, or null when it names none. */
export function specificationOf(gate) {
  const paths = (gate?.what?.artifacts ?? []).map((a) => a.path);
  return paths.length ? { gateId: gate.id, paths } : null;
}

const fenced = (text) => {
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
