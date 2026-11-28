// What the cockpit says about the commands a project defines, from `aw`'s review of them (`commands` of a project inspection). Pure. The trust itself is `aw`'s: it is recorded
// only when the person presses the button under the list of what they approve, and nothing here infers it.

export const REVIEW_BUTTON = "Review and trust configured commands";

const STATUS = {
  untrusted: { tone: "attention", title: "Project commands: not trusted on this machine", text: "No task can start until you have reviewed and trusted them." },
  changed: { tone: "attention", title: "Project commands changed: review required", text: "They are not the commands you trusted. No new task can start until you have reviewed them." },
  trusted: { tone: "good", title: "Project commands: trusted on this machine", text: null },
};

export const needsTrust = (commands) => commands?.state === "untrusted" || commands?.state === "changed";

const checkLine = (check) => `${check.command}    (in ${check.workingDirectory ?? "the project folder"})`;

/** Where the project's commands stand, in short; null where there is nothing to trust or no valid configuration. */
export function trustStatus(commands) {
  const status = STATUS[commands?.state];
  if (!status) return null;
  const review = needsTrust(commands);
  const summary = review
    ? [
        commands.checks.length ? `Verification: ${commands.checks.map((c) => c.command).join(", ")}` : null,
        commands.agentCommands.length ? `Agent command allowances: ${commands.agentCommands.join(", ")}` : null,
      ].filter(Boolean)
    : [];
  return { ...status, review, summary, problem: commands.problem ?? null };
}

/** Everything the person is asked to approve, in sections. Nothing is shortened or left out. */
export function reviewSections(commands) {
  const sections = [
    { id: "checks", title: "Verification checks AgenticWorkflow runs", lines: commands.checks.map(checkLine), empty: "None." },
    { id: "allowed", title: "Commands agents may run without asking, with any further arguments", lines: commands.agentCommands, empty: "None beyond read-only Git inspection." },
    { id: "refused", title: "Also refused to agents", lines: commands.agentRefusals, empty: null },
  ];
  return sections.filter((s) => s.lines.length || s.empty).map((s) => ({ id: s.id, title: s.title, lines: s.lines.length ? s.lines : [s.empty] }));
}
