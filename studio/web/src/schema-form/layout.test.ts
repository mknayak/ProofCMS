// Run with `npm test`. The compact form keeps short text on one line.
import { test } from "node:test";
import assert from "node:assert/strict";
import { isMultiline } from "./layout";

test("names, labels and short hints get one line; long or open text gets a text area", () => {
  assert.equal(isMultiline({ type: "string", pattern: "^[a-z0-9_]+$" }), false, "a key with a pattern");
  assert.equal(isMultiline({ type: "string", maxLength: 120 }), false, "a label");
  assert.equal(isMultiline({ type: "string", maxLength: 300 }), true, "a summary of one or two sentences");
  assert.equal(isMultiline({ type: "string", maxLength: 200 }), true, "a short bio");
  assert.equal(isMultiline({ type: "string", maxLength: 2000 }), true, "a long description");
  assert.equal(isMultiline({ type: "string" }), true, "text with no limit");
  assert.equal(isMultiline({ type: "string", maxLength: 80, "x-ui": { widget: "textarea" } }), true, "asked for a text area");
  assert.equal(isMultiline({ type: "string", "x-ui": { widget: "input" } }), false, "asked for one line");
});
