// The durable task context as the cockpit shows it: the pages `aw context <run> --page` answers, which are the pages the task's agents read. Pure.
//
// Nothing here interprets or shortens a page: it is shown as written. A part is read one bounded page at a time, as far as the person asks.

import { fenced } from "./specification.js";

export const CONTEXT_PARTS = [
  { id: "current", title: "Where the task stands", read: "Load where the task stands", more: "Show more" },
  { id: "history", title: "Changes since it was given", read: "Load the changes", more: "Load older" },
  { id: "work", title: "Current work", read: "Load the current work", more: "Show more" },
];

const newPart = () => ({ pages: [], reading: false, error: null, restarted: false });

/** What has been read of one task's context: nothing yet. */
export const newContext = (taskId) => ({ taskId, parts: Object.fromEntries(CONTEXT_PARTS.map((p) => [p.id, newPart()])) });

const nextCursor = (part) => part.pages.at(-1)?.nextCursor ?? null;

/** What asking for the next page of a part would be called, or null when there is none to ask for. */
export function readLabel(context, { id, read, more }) {
  const part = context.parts[id];
  if (part.reading) return null;
  if (!part.pages.length) return read;
  return nextCursor(part) ? more : null;
}

/**
 * Reads the next page of a part into `context`. The work is replaced as the task moves, so when `aw` says it changed since the pages on screen, they are dropped and
 * it is read again from its start: pages of two states are never shown as one.
 */
export async function readContextPage(client, context, id) {
  const part = context.parts[id];
  if (part.reading || (part.pages.length && !nextCursor(part))) return;
  Object.assign(part, { reading: true, error: null, restarted: false });

  let reply = await client.taskContextPage(context.taskId, id, nextCursor(part));
  if (!reply.ok && reply.error.code === "invalid_cursor" && part.pages.length) {
    Object.assign(part, { pages: [], restarted: true });
    reply = await client.taskContextPage(context.taskId, id, null);
  }

  if (reply.ok) part.pages.push(reply.value);
  else part.error = reply.error;
  part.reading = false;
}

/** One card section per page of a part, in the order read. */
export function pageSections(context, { id, title }) {
  return context.parts[id].pages.map((page, i) => ({ heading: i ? `${title} (continued)` : title, text: fenced(page.text) }));
}

/** What to say when the task has changed since a page on screen was read, else null. */
export function staleContext(task, context) {
  const now = task?.semanticRevision?.ordinal;
  const read = Object.values(context.parts).flatMap((part) => part.pages.map((page) => page.semanticRevision));
  if (!now || !read.length || Math.min(...read) >= now) return null;
  return `Read at semantic revision ${Math.min(...read)}; the task is now at ${now}. Hide it and read it again.`;
}
