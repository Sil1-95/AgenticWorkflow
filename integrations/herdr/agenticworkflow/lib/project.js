// Which project a Herdr space is about, and whether a project belongs to the space the person is in. Pure: the file system is reached only through an injected `probe`.
//
// A space is where its terminals are (Herdr names it after its first terminal's repository), falling back to the folder it was made in. A project is the nearest folder at or above
// that place which holds a project configuration or is a repository. Work on one project is never started from the space of another.

import { folderName } from "./text.js";

// Where a project's configuration is. Whether it is valid is for `aw` to say.
export const CONFIG_FILE = ".aw/agenticworkflow.json";

const trimmed = (path) => {
  const text = String(path ?? "").trim();
  const cut = text.replace(/[\\/]+$/, "");
  // "/" and "C:/" are roots: their separator is part of the name.
  return cut === "" || /^[a-zA-Z]:$/.test(cut) ? text.slice(0, cut.length + 1) : cut;
};

/** A path as compared: forward slashes, no trailing separator, and case ignored on a Windows (drive-letter or UNC) path. */
export function pathKey(path) {
  const text = trimmed(path).replace(/\\/g, "/");
  return /^([a-zA-Z]:|\/\/)/.test(text) ? text.toLowerCase() : text;
}

export const samePath = (a, b) => !!a && !!b && pathKey(a) === pathKey(b);

const isRoot = (path) => /^([a-zA-Z]:[\\/]?|[\\/])$/.test(String(path ?? ""));

export function parentOf(path) {
  const text = trimmed(path);
  if (isRoot(text)) return null;
  const at = Math.max(text.lastIndexOf("/"), text.lastIndexOf("\\"));
  if (at < 0) return null;
  const parent = text.slice(0, at);
  if (parent === "" || /^[a-zA-Z]:$/.test(parent)) return text.slice(0, at + 1);
  return parent;
}

/**
 * The project a folder belongs to: the first folder, from it upwards, that holds a configuration or is a repository; the folder itself when none does. The search never climbs into the
 * home folder, so a configuration or repository there does not claim every folder under it.
 * @param probe async (folder) => {config: boolean, repository: boolean}
 */
export async function projectRootOf(folder, { home, probe }) {
  const start = trimmed(folder);
  for (let dir = start; dir; dir = parentOf(dir)) {
    if (!samePath(dir, start) && (samePath(dir, home) || isRoot(dir))) break;
    const found = await probe(dir);
    if (found.config || found.repository) return dir;
  }
  return start;
}

/** Where a space is, most telling first: its first terminal's folder (tab order), then the folder it was made in. */
export function spaceFolders(space, panes) {
  const out = [];
  for (const tab of space?.tabs ?? []) {
    const pane = (panes ?? []).find((p) => p.tab === tab.id && p.terminal && p.cwd);
    if (pane) {
      out.push({ folder: pane.cwd, source: "terminal" });
      break;
    }
  }
  if (space?.folder) out.push({ folder: space.folder, source: "space" });
  return out;
}

const SOURCE_TEXT = { terminal: "where this space's first terminal is", space: "the folder this space was made in" };

/**
 * The project of a space: `{space, root, name, source, sourceText, alternative}` or `{space, root: null, reason}` when it has none. `alternative` is the other folder the space points
 * at, when its terminals and its own folder disagree.
 */
export async function projectOfSpace(space, panes, { home, probe }) {
  const none = (reason) => ({ space: space ?? null, root: null, name: null, source: null, sourceText: null, alternative: null, reason });
  if (!space) return none("Herdr reports no current space.");
  if (space.machine) return none(`This space is on the machine '${space.machine}'. AgenticWorkflow works on this computer's projects only.`);

  const found = [];
  for (const candidate of spaceFolders(space, panes)) {
    if (samePath(candidate.folder, home) || isRoot(candidate.folder)) continue;
    const root = await projectRootOf(candidate.folder, { home, probe });
    if (!found.some((f) => samePath(f.root, root))) found.push({ root, source: candidate.source });
  }
  if (!found.length) return none("This space is not in a project folder.");

  const [first, second] = found;
  return { space, root: first.root, name: folderName(first.root), source: first.source, sourceText: SOURCE_TEXT[first.source], alternative: second?.root ?? null, reason: null };
}

/** Whether a folder is the project of this space. */
export const belongsTo = (project, folder) => !!project?.root && (samePath(project.root, folder) || samePath(project.alternative, folder));

/**
 * The folder whose tasks the cockpit lists: the one asked for while it is one of the space's folders, else the space's project. Null when the space has no project, and then
 * no task is listed: another project's tasks never stand in.
 */
export const listedFolder = (project, preferred = null) => (belongsTo(project, preferred) ? preferred : (project?.root ?? null));

/** Where to show a task's agents: the space the person is in, only when the task's project is that space's. Null keeps wherever the task was shown before. */
export function displayFor(project, workspace) {
  return belongsTo(project, workspace) ? { space: project.space.id } : null;
}

/**
 * What to do with a folder the person chose while in `current`: use it here (it is this space's project), switch to the spaces that are about it, or offer a new space for it.
 * @param others the projects of the other local spaces
 */
export function placeFolder(current, others, root) {
  if (belongsTo(current, root)) return { kind: "here", root };
  const matches = (others ?? []).filter((p) => p.space?.id !== current?.space?.id && belongsTo(p, root));
  return matches.length ? { kind: "switch", root, spaces: matches.map((p) => p.space) } : { kind: "new_space", root };
}
