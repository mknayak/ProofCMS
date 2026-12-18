// node --import tsx --test web/mcp-app/*.test.ts
import { test } from "node:test";
import assert from "node:assert/strict";
import { errorText, problemsOf, routeApi, type CallTool } from "./studioFetch";

/** A host that records each tools/call and answers from a table (JSON text, as ProofCMS tools do). */
function host(answers: Record<string, unknown | ((args: any) => unknown)>) {
  const calls: Array<{ name: string; args: Record<string, unknown> }> = [];
  const callTool: CallTool = async (name, args) => {
    calls.push({ name, args });
    const a = answers[name];
    const v = typeof a === "function" ? (a as (x: any) => unknown)(args) : a;
    if (v instanceof Error) return { isError: true, content: [{ type: "text", text: v.message }] };
    return { content: [{ type: "text", text: JSON.stringify(v ?? null) }] };
  };
  return { calls, callTool };
}

test("reads go to the same tools as Studio's server", async () => {
  const h = host({ browse_hierarchy: { item: { id: "root" }, childCount: 0 }, search_content: [{ itemId: "a" }], list_schemas: [], get_schema: { key: "Hero" } });
  assert.deepEqual((await routeApi(h.callTool, "/api/tree?site=demo&path=%2Fweb%2Fabout&depth=9")).body, { item: { id: "root" }, childCount: 0 });
  await routeApi(h.callTool, "/api/search?site=demo&q=acme&kind=media&schema=Image");
  assert.deepEqual((await routeApi(h.callTool, "/api/search?site=demo&q=")).body, []);
  await routeApi(h.callTool, "/api/page-types?site=demo");
  await routeApi(h.callTool, "/api/schema?site=demo&key=Hero");
  assert.deepEqual(h.calls, [
    { name: "browse_hierarchy", args: { site: "demo", path: "/web/about", depth: 4, take: 200 } },
    { name: "search_content", args: { query: "acme", site: "demo", kind: "media", schema: "Image", take: 20 } },
    { name: "list_schemas", args: { site: "demo", kind: "page" } },
    { name: "get_schema", args: { site: "demo", key: "Hero", include_json: true } },
  ]);
});

test("the page screen's item load merges the item, preview, checks and review, and survives a missing part", async () => {
  const h = host({
    get_item: { item: { id: "itm_1" }, latest: { id: "v2" } }, get_preview: new Error("NotFound: no preview"),
    check_draft: { errors: 0, warnings: 1, findings: [] }, get_review: { stateLabel: "Draft" },
  });
  const r = await routeApi(h.callTool, "/api/item?site=demo&item=%2Fabout");
  assert.equal(r.status, 200);
  assert.deepEqual(r.body, { item: { id: "itm_1" }, latest: { id: "v2" }, preview: null, checks: { errors: 0, warnings: 1, findings: [] }, review: { stateLabel: "Draft" } });
  assert.deepEqual(h.calls[0], { name: "get_item", args: { item: "/about", site: "demo", include_fields: true } });
  assert.ok(h.calls.slice(1).every((c) => c.args.item === "itm_1"));
});

test("buttons call one tool each with an idempotency key, and Publish is submit_for_approval", async () => {
  const h = host({ submit_for_approval: { data: { state: "in_review" } }, create_page: { data: { item: { id: "itm_9" } } }, edit_blocks: { data: {} }, set_seo: { data: {} } });
  const post = (body: unknown) => routeApi(h.callTool, "/api/actions", { method: "POST", body: JSON.stringify(body) });
  const submitted = await post({ site: "demo", action: "submit", item: "itm_1", note: "New pricing" });
  assert.deepEqual(submitted.body, { tool: "submit_for_approval", result: { data: { state: "in_review" } } });
  await post({ site: "demo", action: "create_page", schema: "LandingPage", title: "Pricing", url: "/pricing", description: "" });
  await post({ site: "demo", action: "move_block", item: "itm_1", blockId: "b2", position: 0 });
  await post({ site: "demo", action: "set_details", item: "itm_1", title: "Home" });
  const [submit, create, move, seo] = h.calls;
  assert.equal(submit.name, "submit_for_approval");
  assert.deepEqual({ ...submit.args, idempotency_key: undefined }, { item: "itm_1", site: "demo", note: "New pricing", idempotency_key: undefined });
  assert.match(String(submit.args.idempotency_key), /^act-/);
  assert.deepEqual({ ...create.args, idempotency_key: undefined }, { site: "demo", url: "/pricing", title: "Pricing", description: "", schema: "LandingPage", idempotency_key: undefined });
  assert.deepEqual([move.name, move.args.action, move.args.block_id, move.args.position], ["edit_blocks", "move", "b2", 0]);
  assert.equal(seo.name, "set_seo");
  assert.ok(!("description" in seo.args)); // undefined arguments are left out
});

test("actions Studio has but the chat doesn't (approve, publish, rollback) are refused without calling anything", async () => {
  const h = host({});
  for (const action of ["approve", "unpublish", "rollback", "publish"]) {
    const r = await routeApi(h.callTool, "/api/actions", { method: "POST", body: JSON.stringify({ site: "demo", action, item: "itm_1" }) });
    assert.equal(r.status, 400);
  }
  assert.equal((await routeApi(h.callTool, "/api/me")).status, 404);
  assert.equal(h.calls.length, 0);
});

test("refusals come back as Studio's { error, problems }, and a step-up says it can't happen in the chat", async () => {
  const h = host({
    edit_blocks: new Error("InvalidArgument: The block isn't valid.\nFix: Fill in the title.\n- $.zones.hero[0].inline.title: is required."),
    set_brief: new Error("StepUpRequired: confirm it's you"),
  });
  const bad = await routeApi(h.callTool, "/api/edit", { method: "POST", body: JSON.stringify({ kind: "block", site: "demo", item: "itm_1", blockId: "b1", data: {} }) });
  assert.equal(bad.status, 400);
  assert.deepEqual(bad.body, { error: "The block isn't valid. Fill in the title.", problems: [{ path: "$.zones.hero[0].inline.title", message: "is required." }], tool: "edit_blocks" });
  const step = await routeApi(h.callTool, "/api/actions", { method: "POST", body: JSON.stringify({ site: "demo", action: "set_brief", item: "itm_1", brief: {} }) });
  assert.equal(step.status, 428);
  assert.ok(!("stepUp" in (step.body as object)));

  const unreachable: CallTool = async () => { throw new Error("the host refused tools/call"); };
  const r = await routeApi(unreachable, "/api/page-types?site=demo");
  assert.equal(r.status, 502);
  assert.match((r.body as any).error, /host refused/);
});

test("error text and field problems read like Studio's server", () => {
  const m = "Conflict: The URL /about is taken.\nFix: Free alternatives: /about-us\n- $.url: is taken.";
  assert.equal(errorText(m), "The URL /about is taken. Free alternatives: /about-us");
  assert.deepEqual(problemsOf(m), [{ path: "$.url", message: "is taken." }]);
});
