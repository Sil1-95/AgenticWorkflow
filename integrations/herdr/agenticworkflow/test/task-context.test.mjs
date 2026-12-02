import { test } from "node:test";
import assert from "node:assert/strict";

import { AwClient } from "../lib/aw.js";
import { CONTEXT_PARTS, newContext, pageSections, readContextPage, readLabel, staleContext } from "../lib/task-context.js";
import { TASK_ID } from "./fixtures.js";

const [CURRENT, HISTORY, WORK] = CONTEXT_PARTS;

const page = (view, text, nextCursor = null, semanticRevision = 5) => ({ schemaVersion: 1, taskId: TASK_ID, view, semanticRevision, text, nextCursor });

const refusal = (code, message) => ({ code: 1, stdout: JSON.stringify({ schemaVersion: 1, error: { code, message } }), stderr: "" });

/** A client over an `aw` whose pages are `serve(view, cursor)`: a page, or a whole exec result. Every call made is kept. */
function aw(serve) {
  const calls = [];
  const exec = async (program, args) => {
    calls.push(args);
    const view = args.includes("--history") ? "history" : args.includes("--work") ? "work" : "current";
    const at = args.indexOf("--cursor");
    const reply = serve(view, at < 0 ? null : args[at + 1]);
    return "stdout" in reply ? reply : { code: 0, stdout: JSON.stringify(reply), stderr: "" };
  };
  return { calls, client: new AwClient({ exec, writeFile: async () => assert.fail("reading writes nothing"), awPath: "aw", requestDir: "x", newId: () => "1" }) };
}

/** A history of `count` pages, one change each. */
const longHistory = (count) => (view, cursor) => {
  const n = cursor ? Number(cursor.split(":")[1]) + 1 : 1;
  return page(view, `Change ${n}.`, n < count ? `history:${n}` : null);
};

const textOf = (context, part) => pageSections(context, part).map((s) => `${s.heading}\n${s.text}`).join("\n");

async function readWhole(client, context, part) {
  while (readLabel(context, part)) await readContextPage(client, context, part.id);
}

test("the client asks aw for one bounded page of exactly the task, and explains a failure", async () => {
  const { calls, client } = aw((view) => page(view, "text"));

  await client.taskContextPage(TASK_ID, "current");
  await client.taskContextPage(TASK_ID, "current", "task:12000");
  await client.taskContextPage(TASK_ID, "history", "history:4");
  await client.taskContextPage(TASK_ID, "work");

  assert.deepEqual(calls, [
    ["context", TASK_ID, "--page", "--json"],
    ["context", TASK_ID, "--page", "--cursor", "task:12000", "--json"],
    ["context", TASK_ID, "--history", "--page", "--cursor", "history:4", "--json"],
    ["context", TASK_ID, "--work", "--page", "--json"],
  ]);

  const failing = aw(() => refusal("not_found", "No such run."));
  const context = newContext(TASK_ID);
  await readContextPage(failing.client, context, "current");

  assert.match(context.parts.current.error.message, /No such run/);
  assert.deepEqual(pageSections(context, CURRENT), []);
  assert.equal(readLabel(context, CURRENT), CURRENT.read, "it can be asked for again");
});

test("where the task stands, its changes and its work are each read on their own", async () => {
  const { calls, client } = aw((view) => page(view, `The ${view} page.`));
  const context = newContext(TASK_ID);

  await readContextPage(client, context, "work");

  assert.equal(calls.length, 1);
  assert.deepEqual(pageSections(context, WORK).map((s) => s.heading), ["Current work"]);
  assert.deepEqual(pageSections(context, CURRENT), []);
  assert.deepEqual(pageSections(context, HISTORY), []);
  assert.equal(readLabel(context, CURRENT), CURRENT.read);
  assert.equal(readLabel(context, WORK), null);

  await readContextPage(client, context, "work");
  assert.equal(calls.length, 1, "a complete part is not asked for again");
});

test("a history of many pages is read a page at a time, every change once and in order", async () => {
  const { calls, client } = aw(longHistory(40));
  const context = newContext(TASK_ID);

  await readContextPage(client, context, "history");
  assert.equal(pageSections(context, HISTORY).length, 1);
  assert.equal(readLabel(context, HISTORY), "Load older");

  await readWhole(client, context, HISTORY);

  const sections = pageSections(context, HISTORY);
  assert.equal(calls.length, 40);
  assert.deepEqual(sections.map((s) => s.text), Array.from({ length: 40 }, (_, i) => `\`\`\`\nChange ${i + 1}.\n\`\`\``));
  assert.equal(sections[1].heading, "Changes since it was given (continued)");
  assert.ok(calls.every((args) => args[0] === "context" && args.includes("--page")), "only pages of the context are read");
});

test("a page is shown whole and as written, so only what it calls approved is shown as approved", async () => {
  const text = "Approved HOW: none is approved.\n\n```\nnot a fence of the card\n```\nThis approval is no longer in force: it is history, not authority.";
  const { client } = aw((view) => page(view, text));
  const context = newContext(TASK_ID);

  await readContextPage(client, context, "current");

  assert.equal(textOf(context, CURRENT), `Where the task stands\n\`\`\`\`\n${text}\n\`\`\`\``);
});

test("work that changed while it was read is read again from its start, never mixed", async () => {
  let version = 1;
  const { calls, client } = aw((view, cursor) => {
    if (cursor && !cursor.endsWith(`@${version}`)) return refusal("invalid_cursor", "The work changed.");
    return page(view, `Work ${version}, part ${cursor ? 2 : 1}.`, cursor ? null : `work:1@${version}`);
  });
  const context = newContext(TASK_ID);
  await readContextPage(client, context, "work");
  version = 2;

  await readContextPage(client, context, "work");

  assert.equal(context.parts.work.restarted, true);
  assert.equal(context.parts.work.error, null);
  assert.match(textOf(context, WORK), /Work 2, part 1/);
  assert.doesNotMatch(textOf(context, WORK), /Work 1/);

  await readContextPage(client, context, "work");
  assert.equal(context.parts.work.restarted, false);
  assert.equal(calls.length, 4);
  assert.equal(pageSections(context, WORK).length, 2);
});

test("one request at a time is made for a part", async () => {
  const { calls, client } = aw(longHistory(3));
  const context = newContext(TASK_ID);

  const first = readContextPage(client, context, "history");
  assert.equal(readLabel(context, HISTORY), null);
  await Promise.all([first, readContextPage(client, context, "history")]);

  assert.equal(calls.length, 1);
});

test("pages read before the task changed say so", async () => {
  const { client } = aw((view, cursor) => page(view, "x", cursor ? null : "history:1", cursor ? 6 : 5));
  const context = newContext(TASK_ID);
  assert.equal(staleContext({ semanticRevision: { ordinal: 5 } }, context), null);

  await readContextPage(client, context, "history");
  assert.equal(staleContext({ semanticRevision: { ordinal: 5 } }, context), null);
  assert.match(staleContext({ semanticRevision: { ordinal: 6 } }, context), /revision 5.*now at 6/);

  await readContextPage(client, context, "history");
  assert.match(staleContext({ semanticRevision: { ordinal: 6 } }, context), /revision 5.*now at 6/, "an earlier page stays what it was");
});
