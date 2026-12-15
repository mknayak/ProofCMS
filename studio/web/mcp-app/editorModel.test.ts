// node --import tsx --test web/mcp-app/*.test.ts
import { test } from "node:test";
import assert from "node:assert/strict";
import { planSave, readView, saveErrors, savedNote, type EditorView } from "./editorModel";
import { HostBridge, PROTOCOL_VERSION } from "./bridge";

const hero = {
  type: "object", additionalProperties: false, required: ["title"],
  properties: {
    title: { type: "string", maxLength: 80 },
    subtitle: { type: "string" },
    cta: { type: "object", properties: { label: { type: "string" }, href: { type: "string", "x-format": "link" } } },
  },
};

const blockView = (over: Partial<EditorView> = {}): EditorView => ({
  editor: "block", site: "demo",
  item: { id: "it_1", site: "demo", kind: "page", path: "/home", url: "/", name: "Home", schema: "Page" },
  version: { id: "v_1", versionNo: 3, state: "draft" },
  schema: hero, data: { title: "Hello", subtitle: "World" },
  block: { id: "b1", zone: "hero", index: 0, type: "Hero", variant: null },
  variants: ["split", "centered"],
  save: { tool: "edit_blocks", args: { item: "it_1", site: "demo", action: "update", block_id: "b1" }, dataArgument: "inline", mode: "replace" },
  summary: "Opened.", ...over,
});

const itemView = (): EditorView => ({
  editor: "item", site: "demo",
  item: { id: "it_2", site: "demo", kind: "content", path: "/data/quote", name: "Quote", schema: "Testimonial" },
  version: { id: "v_9", versionNo: 1, state: "published" },
  schema: { type: "object", properties: { quote: { type: "string" }, author: { type: "string" }, role: { type: "string" } }, required: ["quote"] },
  data: { quote: "Great", author: "Ana", role: "CTO" },
  block: null, variants: [],
  save: { tool: "update_draft", args: { item: "it_2", site: "demo" }, dataArgument: "fields", mode: "merge_patch" },
  summary: "Opened.",
});

test("readView reads the JSON text ProofCMS tools return, and errors as a status line", () => {
  const v = blockView();
  const ok = readView({ content: [{ type: "text", text: JSON.stringify(v) }] });
  assert.ok("view" in ok && ok.view.block?.id === "b1");
  const err = readView({ isError: true, content: [{ type: "text", text: "invalid: Block b3 shows the shared item it_7.\nFix: Open the shared item with open_item_editor." }] });
  assert.deepEqual(err, { error: "Block b3 shows the shared item it_7. Open the shared item with open_item_editor." });
  assert.ok("error" in readView({ content: [{ type: "text", text: "{\"hits\":[]}" }] }));
});

test("block save sends the whole data, the look only when it changed, and the key", () => {
  const v = blockView();
  const plan = planSave(v, { value: { title: "Hi", subtitle: "World", cta: undefined }, variant: "" }, "k1");
  assert.equal(plan.kind, "save");
  if (plan.kind !== "save") return;
  assert.equal(plan.tool, "edit_blocks");
  assert.deepEqual(plan.args, { item: "it_1", site: "demo", action: "update", block_id: "b1", idempotency_key: "k1", inline: { title: "Hi", subtitle: "World" } });
  const look = planSave(v, { value: v.data, variant: "centered" }, "k2");
  assert.ok(look.kind === "save" && look.args.variant === "centered" && !("inline" in look.args));
  assert.equal(planSave(v, { value: { ...v.data }, variant: "" }, "k3").kind, "unchanged");
  assert.match(savedNote(v, look as any), /its look \(centered\) of the Hero block b1 on \//);
});

test("block save stops on the form's own checks", () => {
  const plan = planSave(blockView(), { value: { subtitle: "x" }, variant: "wide" }, "k");
  assert.equal(plan.kind, "invalid");
  if (plan.kind !== "invalid") return;
  assert.ok(plan.problems.some((p) => p.path === "$.title"));
  assert.deepEqual(plan.variantErrors, ["must be one of split, centered."]);
});

test("item save sends a merge patch of the fields", () => {
  const v = itemView();
  const plan = planSave(v, { value: { quote: "Great", author: "Ana B" }, variant: "" }, "k");
  assert.ok(plan.kind === "save");
  if (plan.kind !== "save") return;
  assert.deepEqual(plan.args, { item: "it_2", site: "demo", fields: { author: "Ana B", role: null }, idempotency_key: "k" });
  assert.match(savedNote(v, plan), /2 fields \(role, author\) of Quote/);
});

test("server errors land on the form's fields", () => {
  const msg = "invalid: The draft doesn't match the Page schema.\nFix: Correct the fields listed.\n- $.zones.hero[0].inline.title: is longer than 80 characters.\n- $.zones.hero[0].variant: must be one of split, centered.\n- $.meta.slug: is taken.";
  const e = saveErrors(blockView(), msg);
  assert.deepEqual(e.problems, [{ path: "$.title", message: "is longer than 80 characters." }]);
  assert.deepEqual(e.variantErrors, ["must be one of split, centered."]);
  assert.equal(e.status, "The draft doesn't match the Page schema. Correct the fields listed. $.meta.slug: is taken.");
  assert.deepEqual(saveErrors(itemView(), "invalid: Bad.\n- $.quote: is required.").problems, [{ path: "$.quote", message: "is required." }]);
});

test("the bridge does the ui/initialize handshake, takes tool results and answers teardown", async () => {
  const sent: any[] = [];
  const host = { postMessage: (m: any) => sent.push(m) };
  const win = Object.assign(new EventTarget(), { parent: host });
  (globalThis as any).window = win;
  const deliver = (data: unknown, source: unknown = host) => { const ev: any = new Event("message"); ev.data = data; ev.source = source; win.dispatchEvent(ev); };
  const bridge = new HostBridge(host as any);
  const results: any[] = [];
  bridge.handlers.toolResult = (r) => results.push(r);
  const ready = bridge.connect({ name: "t", version: "1" });
  assert.equal(sent[0].method, "ui/initialize");
  assert.equal(sent[0].params.protocolVersion, PROTOCOL_VERSION);
  deliver({ jsonrpc: "2.0", id: sent[0].id, result: { protocolVersion: PROTOCOL_VERSION, hostContext: { theme: "dark" } } });
  assert.deepEqual(await ready, { theme: "dark" });
  assert.equal(sent[1].method, "ui/notifications/initialized");
  deliver({ jsonrpc: "2.0", method: "ui/notifications/tool-result", params: { content: [] } }, {});
  assert.equal(results.length, 0, "ignores messages from other windows");
  deliver({ jsonrpc: "2.0", method: "ui/notifications/tool-result", params: { content: [{ type: "text", text: "{}" }] } });
  assert.equal(results.length, 1);
  deliver({ jsonrpc: "2.0", id: 77, method: "ui/resource-teardown", params: {} });
  assert.deepEqual(sent.at(-1), { jsonrpc: "2.0", id: 77, result: {} });
  const call = bridge.callTool("edit_blocks", { item: "x" });
  const req = sent.at(-1);
  assert.deepEqual([req.method, req.params], ["tools/call", { name: "edit_blocks", arguments: { item: "x" } }]);
  deliver({ jsonrpc: "2.0", id: req.id, error: { code: -32000, message: "nope" } });
  await assert.rejects(call, /nope/);
});
