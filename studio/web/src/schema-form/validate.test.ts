// Run with `npm test` (node's own test runner through tsx). Mirrors cases in tests/ProofCMS.Tests for ContentValidator.
import { test } from "node:test";
import assert from "node:assert/strict";
import { checkFormat, checkRich, linkProblem, prune, validate } from "./validate";
import { mergePatch } from "./mergePatch";

const link = {
  type: "object", required: ["label", "kind"],
  "x-required-when": { page: { kind: "page" }, url: { kind: "url" }, email: { kind: "email" } },
  properties: {
    label: { type: "string", maxLength: 60 },
    kind: { type: "string", enum: ["page", "url", "email", "media"] },
    page: { type: "object", "x-ref": { kind: "page" }, "x-when": { kind: "page" } },
    url: { type: "string", "x-format": "link", "x-when": { kind: "url" } },
    email: { type: "string", format: "email", "x-when": { kind: "email" } },
    new_tab: { type: "boolean" },
  },
};
const hero = {
  type: "object", required: ["title"], "x-variants": ["default", "dark", "centered"],
  properties: {
    title: { type: "string", maxLength: 90 },
    subtitle: { type: "string", maxLength: 200 },
    image: { type: "object", "x-ref": { kind: "media", schema: "Image" } },
    cta: { ...link, "x-component": { key: "Link", version: 1 } },
  },
};
const paths = (p: { path: string }[]) => p.map((x) => x.path).sort();

test("a good Hero passes", () => {
  assert.deepEqual(validate(hero, { title: "Hi", image: { ref: "itm_1" }, cta: { label: "Go", kind: "url", url: "/about" } }), []);
});

test("required, length, x-required-when and link format land on their paths", () => {
  const p = validate(hero, { title: "x".repeat(91), cta: { label: "Go", kind: "url", url: "http://x.test" }, image: { ref: "nope" } });
  assert.deepEqual(paths(p), ["$.cta.url", "$.image", "$.title"]);
  assert.match(p.find((x) => x.path === "$.cta.url")!.message, /https/);
  assert.deepEqual(paths(validate(hero, { cta: { label: "Go", kind: "email" } })), ["$.cta.email", "$.title"]);
});

test("a field set while its x-when is off is refused, and prune drops it", () => {
  const data = { title: "Hi", cta: { label: "Go", kind: "page", url: "/old", page: { ref: "itm_2" } } };
  assert.deepEqual(paths(validate(hero, data)), ["$.cta.url"]);
  const pruned = prune(hero, data);
  assert.deepEqual(pruned.cta, { label: "Go", kind: "page", page: { ref: "itm_2" } });
  assert.deepEqual(validate(hero, pruned), []);
});

test("unknown fields, enums and plain text tags", () => {
  const p = validate(hero, { title: "<b>Hi</b>", colour: "red", cta: { label: "Go", kind: "fax" } });
  assert.deepEqual(paths(p), ["$.colour", "$.cta.kind", "$.title"]);
});

test("lists check counts and each item; choices need _component", () => {
  const s = {
    type: "object",
    properties: {
      slides: { type: "array", minItems: 1, maxItems: 2, items: { type: "object", required: ["title"], properties: { title: { type: "string" } } } },
      body: { type: "array", items: { "x-component": [{ key: "A" }, { key: "B" }], "x-choices": {
        A: { type: "object", properties: { a: { type: "string" } } }, B: { type: "object", required: ["b"], properties: { b: { type: "string" } } } } } },
    },
  };
  assert.deepEqual(paths(validate(s, { slides: [] })), ["$.slides"]);
  assert.deepEqual(paths(validate(s, { slides: [{}, { title: "t" }, { title: "u" }] })), ["$.slides", "$.slides[0].title"]);
  assert.deepEqual(paths(validate(s, { body: [{ _component: "A", a: "x" }, { _component: "B" }, { a: "x" }] })), ["$.body[1].b", "$.body[2]._component"]);
});

test("rich text allows the small subset and nothing else", () => {
  assert.deepEqual(checkRich("## Hi\n\n**bold** [x](/about) <a href=\"https://a.test\">a</a>"), []);
  assert.equal(checkRich("<h1>x</h1>").length, 1);
  assert.equal(checkRich("<p style=\"x\">y</p>").length, 1);
  assert.equal(checkRich("<img src=x>").length, 1);
  assert.equal(checkRich("# Title").length, 1);
  assert.equal(checkRich("[x](javascript:alert(1))").length, 1);
});

test("links", () => {
  for (const ok of ["https://a.test/x", "/about", "#top", "mailto:a@b.test", "media:brochure-0123456789abcdef.pdf"]) assert.equal(linkProblem(ok), null, ok);
  for (const bad of ["http://a.test", "//a.test", "ftp://a", "mailto:x", "media:Bad.pdf", ""]) assert.notEqual(linkProblem(bad), null, bad);
});

test("merge patch: removed keys are null, objects recurse, arrays replace", () => {
  assert.equal(mergePatch({ a: 1, b: [1] }, { a: 1, b: [1] }), undefined);
  assert.deepEqual(mergePatch({ a: 1, b: { c: 1, d: 2 }, e: [1, 2] }, { b: { c: 1, d: 3 }, e: [2], f: "x" }), { a: null, b: { d: 3 }, e: [2], f: "x" });
});

test("code text keeps tags and generics as written, but not control characters", () => {
  const block = { type: "object", properties: { code: { type: "string", "x-format": "code" }, note: { type: "string" } } };
  assert.deepEqual(validate(block, { code: "var xs = new List<string>();\n\t<div class=\"x\">hi</div>" }), []);
  assert.deepEqual(paths(validate(block, { note: "<b>no</b>" })), ["$.note"]);
  assert.equal(checkFormat("code", "a\u0007b").length, 1);
});
