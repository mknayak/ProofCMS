// node --import tsx --test web/mcp-app/*.test.ts
import { test } from "node:test";
import assert from "node:assert/strict";
import { contextNote, opensAs, readScreen, reviewRunning, screenKey, stateChip } from "./appModel";

const text = (v: unknown) => ({ content: [{ type: "text", text: JSON.stringify(v) }] });
const can = { edit: true, submit: true, approve: false, publish: false };
const home = { id: "itm_1", site: "demo", kind: "page", path: "/web/index", url: "/", name: "Home", schema: "LandingPage", latestVersionId: "v1", latestState: "draft", liveVersionId: null, archived: false };

test("each open_* result opens its screen", () => {
  const tree = readScreen(text({ view: "tree", site: "demo", siteName: "Demo", path: "/web", tree: { item: { ...home, kind: "folder", path: "/web", url: null }, childCount: 1, children: [] }, sites: [{ key: "demo", name: "Demo" }], can, summary: "…" }));
  assert.ok("screen" in tree && tree.screen.kind === "tree" && tree.screen.view.can.edit);

  const page = readScreen(text({ view: "page", site: "demo", item: home, latest: null, live: null, can, summary: "…" }));
  assert.deepEqual("screen" in page && page.screen, { kind: "page", site: "demo", item: "itm_1", can, title: "Home" });

  const form = readScreen(text({ view: "new_page", site: "demo", parent: "/products", pageTypes: [], can: { edit: true }, summary: "…" }));
  assert.ok("screen" in form && form.screen.kind === "new_page" && form.screen.parent === "/products" && form.screen.can.submit === false);
});

test("the block and item editors still open, and refusals and odd answers say so", () => {
  const editor = readScreen(text({ editor: "item", site: "demo", item: home, schema: { type: "object" }, data: {}, variants: [], save: { tool: "update_draft", args: {}, dataArgument: "fields", mode: "merge_patch" }, summary: "" }));
  assert.ok("screen" in editor && editor.screen.kind === "editor");

  const refused = readScreen({ isError: true, content: [{ type: "text", text: "Forbidden: Creating pages on demo needs the Author role.\nFix: Ask an Admin." }] });
  assert.ok("error" in refused && /Author role/.test(refused.error));
  assert.ok("error" in readScreen(text({ hello: 1 })));
  assert.ok("error" in readScreen(undefined));
});

test("screens have stable keys so moving back and forth keeps the right one", () => {
  assert.equal(screenKey({ kind: "page", site: "demo", item: "itm_1", can }), "page/demo/itm_1");
  assert.notEqual(screenKey({ kind: "new_page", site: "demo", parent: "/", can }), screenKey({ kind: "new_page", site: "demo", parent: "/a", can }));
});

test("state chips say where a page stands", () => {
  assert.equal(stateChip({ kind: "page", latestState: "draft", latestVersionId: "v1", liveVersionId: null }).label, "Draft");
  assert.equal(stateChip({ kind: "page", latestState: "published", latestVersionId: "v1", liveVersionId: "v1" }).label, "Live");
  assert.equal(stateChip({ kind: "page", latestState: "draft", latestVersionId: "v2", liveVersionId: "v1" }).label, "Live, with edits");
  assert.equal(stateChip({ kind: "page", latestState: "in_review", latestVersionId: "v2", liveVersionId: "v1" }).label, "In AI review");
  assert.equal(stateChip({ kind: "page", latestState: "pending_approval", latestVersionId: "v2", liveVersionId: null }).label, "Awaiting approval");
  assert.equal(stateChip({ kind: "page", latestState: "returned", latestVersionId: "v2", liveVersionId: null }).label, "Changes requested");
  assert.equal(stateChip({ kind: "folder", latestState: null, latestVersionId: null, liveVersionId: null }).label, "");
});

test("what opens where, when to look again, and the note the model gets", () => {
  assert.equal(opensAs({ kind: "page" }), "page");
  assert.equal(opensAs({ kind: "content" }), "item");
  assert.equal(opensAs({ kind: "media" }), "item");
  assert.equal(opensAs({ kind: "folder" }), "folder");
  assert.ok(reviewRunning("in_review", null));
  assert.ok(reviewRunning("pending_approval", "running"));
  assert.ok(!reviewRunning("pending_approval", "completed"));
  assert.match(contextNote("submitted", home, "AI agents are reviewing it now."), /submitted Home \(\/\) for review.*get_review/);
  assert.match(contextNote("created", { name: "Pricing", url: null, path: "itm_9" }), /Nothing is published/);
});
