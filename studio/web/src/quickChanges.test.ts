import assert from "node:assert/strict";
import { test } from "node:test";
import { quickChanges } from "./quickChanges";

test("a hero with an image gets heading and alt text changes", () => {
  const c = quickChanges("hero", { heading: "Hello", image: { src: "/a.png" } });
  assert.ok(c.includes("Make the heading shorter and clearer"));
  assert.ok(c.includes("Write alt text for the image"));
});

test("rich text gets reading and spelling changes", () => {
  assert.deepEqual(quickChanges("rich-text", { body: "Some text" }), ["Make this easier to read", "Fix spelling and grammar"]);
});

test("a call to action gets a link check", () => {
  assert.ok(quickChanges("cta", { label: "Go", link: { href: "/x" } }).includes("Check the link goes to the right page"));
});

test("an unknown block with text still gets something, an empty one gets nothing, never more than four", () => {
  assert.deepEqual(quickChanges("widget", { label: "Hi" }), ["Make it shorter", "Fix spelling and grammar"]);
  assert.deepEqual(quickChanges("spacer", {}), []);
  assert.ok(quickChanges("hero", { heading: "a", body: "b", image: {}, link: {} }).length <= 4);
});
