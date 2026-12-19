import assert from "node:assert/strict";
import { test } from "node:test";
import { alwaysOn, joinList } from "./admin";

test("always-on lists what this site's policy enforces, and nothing it doesn't", () => {
  const lines = alwaysOn({ policy: { enabled: true, general_knowledge: true, manual_approval: { new_url: true, url_change: false, paths: ["/legal"], schemas: [] } },
    modelConfigured: true, model: "claude" });
  assert.ok(lines.includes("Always to a person: pages under /legal and new addresses"));
  assert.ok(lines.some((l) => l.includes("marked as general knowledge")));
  assert.ok(lines.includes("If the AI review fails, a person checks the change"));
  assert.ok(!lines.some((l) => /price/i.test(l)));
});

test("with the review off or no model, it says everything goes to a person", () => {
  assert.ok(alwaysOn({ policy: { enabled: false }, modelConfigured: true, model: "x" }).includes("The AI review is off, so every change goes to a person"));
  assert.ok(alwaysOn({ policy: { enabled: true }, modelConfigured: false, model: "none" }).includes("No review model is connected, so nothing publishes on its own"));
});

test("lists read naturally", () => {
  assert.equal(joinList(["a"]), "a");
  assert.equal(joinList(["a", "b", "c"]), "a, b and c");
});
