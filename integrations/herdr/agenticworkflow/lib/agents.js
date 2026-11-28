// Which Herdr terminals are a task's agents, what to call their tab and panes, and how to go to one. Pure.
//
// The association is the labels AgenticWorkflow puts on every agent terminal it starts in a task tab: the task, the role, and Herdr's own space and tab. Nothing is guessed from
// titles or folders, and showing an agent grants nothing: workflow decisions stay with the cockpit's buttons.

import { agentStateText } from "./native.js";
import { oneLine, roleLabel } from "./text.js";

export const TASK_LABEL = "aw_run";
export const ROLE_LABEL = "aw_role";

const ROLE_ORDER = ["primary", "worker", "reviewer", "prover"];

const roleName = (role) => (ROLE_ORDER.includes(role) ? roleLabel(role) : "Agent");

const isLive = (t) => t.state === undefined || t.state === "live";
const isLocal = (t) => typeof t.address === "string" && !t.address.includes("/");

/** Every live agent terminal of any task, from `terminals()`. */
export function agentTerminals(terminals) {
  const order = (a) => {
    const at = ROLE_ORDER.indexOf(a.role);
    return at < 0 ? ROLE_ORDER.length : at;
  };
  return (terminals ?? [])
    .filter((t) => t.labels?.[TASK_LABEL] && isLive(t) && isLocal(t))
    .map((t) => ({
      terminal: t.address,
      taskId: t.labels[TASK_LABEL],
      role: t.labels[ROLE_LABEL] ?? "agent",
      roleName: roleName(t.labels[ROLE_LABEL]),
      state: t.status ?? null,
      stateText: t.status ? agentStateText(t.status) : "no status reported",
      message: t.report?.msg ?? null,
      space: t.labels["herdr.space"] ?? null,
      tab: t.labels["herdr.tab"] ?? null,
    }))
    .sort((a, b) => order(a) - order(b));
}

export const agentsOfTask = (terminals, taskId) => agentTerminals(terminals).filter((a) => a.taskId === taskId);

export const taskTabName = (intent) => `AW: ${oneLine(intent, 36)}`;

/**
 * The renames that give task tabs and agent panes clear names: only ones nobody has named. A task's tab waits until its objective is known: the list shows one project, and another
 * project's task is named from there.
 *
 * A name is given once for as long as the tab or pane lasts, so a name the person clears stays cleared. Herdr makes a task's tab anew under the same id once its last pane was closed
 * (a conversation reopened by Resume or Request changes), so a tab is known again by its panes: one holding none of the panes already seen under a name is new and is named.
 * @param intentOf (taskId) => the task's objective, or null
 * @param done the keys of earlier plans: those of the renames that were made, and every `seen`
 * @returns {renames: [{keys, command, args}], seen: [key]} where `seen` is what is to be remembered although nothing is renamed
 */
export function renamePlan({ terminals, spaces, panes, intentOf, done }) {
  const tabs = new Map((spaces ?? []).flatMap((s) => s.tabs ?? []).map((t) => [t.id, t]));
  const renames = new Map();
  const seen = new Set();
  for (const agent of agentTerminals(terminals)) {
    const tab = tabs.get(agent.tab);
    const intent = intentOf(agent.taskId);
    const held = tab ? (panes ?? []).filter((p) => p.tab === tab.id).map((p) => `tab:${tab.id}:${p.pane}`) : [];
    if (tab?.named || held.some((key) => done.has(key))) held.forEach((key) => seen.add(key));
    else if (intent && held.length > 0) renames.set(tab.id, { keys: held, command: "tab.rename", args: { id: tab.id, name: taskTabName(intent) } });
    const pane = (panes ?? []).find((p) => p.terminal === agent.terminal);
    if (pane && !pane.name && !done.has(`pane:${pane.pane}`)) {
      renames.set(`pane:${pane.pane}`, { keys: [`pane:${pane.pane}`], command: "pane.rename", args: { pane: pane.pane, name: `AW ${agent.roleName}` } });
    }
  }
  return { renames: [...renames.values()], seen: [...seen] };
}

/** The command that takes the person to an agent's terminal. */
export function jumpCommand(agent, herdrAgents) {
  const listed = (herdrAgents ?? []).some((a) => a.address === agent.terminal);
  return { command: listed ? "agent.focus" : "pane.focus", args: { terminal: agent.terminal } };
}
