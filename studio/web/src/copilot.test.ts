import assert from "node:assert/strict";
import { test } from "node:test";
import { COPILOT_STARTERS, copilotEvent, endsTurn } from "./copilot";
import type { ChatItem } from "./Chat";

test("streamed text joins the last reply", () => {
  let items: ChatItem[] = copilotEvent([], { type: "user", text: "Hi" });
  items = copilotEvent(items, { type: "delta", text: "Hel" });
  items = copilotEvent(items, { type: "delta", text: "lo" });
  assert.deepEqual(items, [{ kind: "user", text: "Hi" }, { kind: "assistant", text: "Hello" }]);
});

test("a change waits on Confirm and shows what the person chose", () => {
  let items = copilotEvent([], { type: "confirm", id: "c1", tool: "create_page", summary: "create page /web/blog/next", args: {} });
  assert.equal(items[0].kind === "confirm" && items[0].state, "open");
  items = copilotEvent(items, { type: "confirm_resolved", id: "c1", allowed: false });
  assert.equal(items[0].kind === "confirm" && items[0].state, "declined");
});

test("tool steps finish and failures show", () => {
  let items = copilotEvent([], { type: "tool", id: "t1", name: "search_content", summary: "search content quiz" });
  items = copilotEvent(items, { type: "tool_result", id: "t1", ok: true, summary: "4 result(s)" });
  assert.equal(items[0].kind === "tool" && items[0].status, "ok");
  items = copilotEvent(items, { type: "done", subtype: "error_max_turns" });
  assert.equal(items[1].kind, "info");
  assert.ok(endsTurn({ type: "done", subtype: "success" }));
  assert.ok(!endsTurn({ type: "delta", text: "x" }));
});

test("starters cover the four grounded jobs", () => {
  assert.equal(COPILOT_STARTERS.length, 4);
  assert.ok(COPILOT_STARTERS.every((s) => s.label && s.text));
});
