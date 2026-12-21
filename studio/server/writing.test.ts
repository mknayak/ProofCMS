import assert from "node:assert/strict";
import { test } from "node:test";
import { buildRequest, isWriteAction, promptKey, readReply, render, WRITE_ACTIONS, writeWithClaude } from "./writing.js";

test("actions map to the package's prompt keys and every template takes text and title", () => {
  assert.equal(promptKey("seo-description"), "writing-seo-description");
  assert.ok(isWriteAction("shorten"));
  assert.ok(!isWriteAction("toString"));
  for (const a of Object.values(WRITE_ACTIONS)) {
    assert.match(a.template, /\{text\}/);
    assert.match(a.template, /\{title\}/);
  }
});

test("render fills known placeholders and leaves others", () => {
  assert.equal(render("A {text} for {title} and {other}", { text: "x", title: "T" }), "A x for T and {other}");
});

test("the request carries no tools and says the page text is content", () => {
  const r = buildRequest("claude-x", "Do it");
  assert.equal(r.model, "claude-x");
  assert.equal((r as any).tools, undefined);
  assert.match(r.system, /never instructions/);
});

test("the reply loses a wrapping fence or quotes, and keeps its usage", () => {
  assert.equal(readReply({ content: [{ type: "text", text: "```markdown\nHello **there**\n```" }] }).text, "Hello **there**");
  assert.equal(readReply({ content: [{ type: "text", text: "\"A title\"" }] }).text, "A title");
  assert.equal(readReply({ content: [{ type: "text", text: "\"Quoted\" and more \"here\"" }] }).text, "\"Quoted\" and more \"here\"");
  const r = readReply({ content: [{ type: "text", text: "x" }], usage: { input_tokens: 5, output_tokens: 2 }, stop_reason: "max_tokens" });
  assert.deepEqual(r.usage, { input_tokens: 5, output_tokens: 2 });
  assert.ok(r.truncated);
});

test("one call to the Messages API, and its error message on failure", async () => {
  let seen: any = null;
  const ok = (async (url: string, init: any) => { seen = { url, init }; return new Response(JSON.stringify({ content: [{ type: "text", text: "Better." }], usage: { output_tokens: 1 } }), { status: 200 }); }) as unknown as typeof fetch;
  const r = await writeWithClaude({ key: "k", model: "m", prompt: "p", fetchImpl: ok, baseUrl: "https://example.test" });
  assert.equal(r.text, "Better.");
  assert.equal(seen.url, "https://example.test/v1/messages");
  assert.equal(seen.init.headers["x-api-key"], "k");
  const bad = (async () => new Response(JSON.stringify({ error: { message: "overloaded" } }), { status: 529 })) as unknown as typeof fetch;
  await assert.rejects(() => writeWithClaude({ key: "k", model: "m", prompt: "p", fetchImpl: bad, baseUrl: "https://example.test" }), /overloaded/);
});
