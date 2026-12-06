// Text that people decide on is shown as written: nothing in it is read as HTML or as an entity.

import { test } from "node:test";
import assert from "node:assert/strict";
import { readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { literalMarkdown } from "../lib/text.js";

test("angle-bracket text is left to the text view, which is told to show tags as text", () => {
  for (const text of ['returns "Hello, <name>!" for the name', "takes a List<string> and a Dictionary<string, List<int>>", "<script>alert(1)</script> <img src=x onerror=alert(1)> <!-- c -->", "<https://example.test>"])
    assert.equal(literalMarkdown(text), text);
});

test("an entity is shown as written, an ampersand alone stays as it is", () => {
  assert.equal(literalMarkdown("a && b, &lt;tag&gt; and &amp;"), "a \\&\\& b, \\&lt;tag\\&gt; and \\&amp;");
  assert.equal(literalMarkdown(`it's "quoted", 1 > 0 and x >= y`), `it's "quoted", 1 > 0 and x >= y`);
});

test("a backslash already in front of an ampersand is counted, so the ampersand is escaped once", () => {
  assert.equal(literalMarkdown("\\&amp;"), "\\&amp;");
  assert.equal(literalMarkdown("\\\\&amp;"), "\\\\\\&amp;");
});

test("code spans and fenced blocks are left to markdown, which shows them as they are", () => {
  assert.equal(literalMarkdown("use `a &lt; b` here, not &lt;"), "use `a &lt; b` here, not \\&lt;");
  assert.equal(literalMarkdown("``a ` &b`` and &c"), "``a ` &b`` and \\&c");
  assert.equal(literalMarkdown("a ` stray and &d"), "a ` stray and \\&d");
  const fenced = "before &x\n```cs\nList<string> a = b && c;\n```\nafter &y\n~~~\n&z\n~~~";
  assert.equal(literalMarkdown(fenced), "before \\&x\n```cs\nList<string> a = b && c;\n```\nafter \\&y\n~~~\n&z\n~~~");
});

test("the cockpit's own markup is untouched", () => {
  const own = "- **Verification**: passed\n  - `tests`: ok\n> quoted\n# Heading";
  assert.equal(literalMarkdown(own), own);
  assert.equal(literalMarkdown(undefined), "");
});

test("only ui.js hands text to the markdown view, so every text goes through the literal path", () => {
  const root = join(dirname(fileURLToPath(import.meta.url)), "..");
  const files = [];
  const walk = (dir) => {
    for (const name of readdirSync(dir)) {
      if (name === "test" || name === "node_modules") continue;
      const path = join(dir, name);
      if (statSync(path).isDirectory()) walk(path);
      else if (/\.(js|mjs)$/.test(name)) files.push(path);
    }
  };
  walk(root);
  const users = files.filter((f) => /TextView\s*\.\s*markdown/.test(readFileSync(f, "utf8"))).map((f) => f.slice(root.length + 1).split("\\").join("/"));
  assert.deepEqual(users, ["ui.js"]);
  assert.match(readFileSync(join(root, "ui.js"), "utf8"), /TextView\.markdown\(id, literalMarkdown\(text\)\)\.raw_html\(false\)/);
});
