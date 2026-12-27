import { test } from "node:test";
import assert from "node:assert/strict";
import { fieldKeyProblem, fieldKind, fieldProperty, fieldRows, withField, zoneRows } from "./contentTypes";

const post = {
  type: "object", required: ["summary"],
  properties: {
    summary: { type: "string", maxLength: 300, description: "One or two sentences" },
    image: { type: "object", "x-ref": { kind: "media", schema: "Image" }, "x-ui": { label: "Hero image" } },
    tags: { type: "array", items: { type: "string" } },
    reading_time: { type: "integer" },
  },
  "x-zones": { body: { allow: ["RichText", "CodeBlock"], max: 200 } },
  "x-extends": { key: "BlogPost", package: "blog", version: "1.0.0" },
  "x-own": { type: "object", "x-extends": "BlogPost", properties: { reading_time: { type: "integer" } } },
};

test("fields read in an author's words, and a package type's own fields are marked", () => {
  const rows = fieldRows(post);
  assert.deepEqual(rows.map((r) => [r.key, r.label, r.kind, r.required, r.own]), [
    ["summary", "Summary", "Short text", true, false],
    ["image", "Hero image", "Image", false, false],
    ["tags", "Tags", "List of words", false, false],
    ["reading_time", "Reading time", "Number", false, true],
  ]);
  assert.equal(fieldKind({ type: "string", "x-format": "rich" }), "Rich text");
  assert.equal(fieldKind({ type: "string", enum: ["a", "b"] }), "Choice (2)");
  assert.deepEqual(zoneRows(post), [{ zone: "body", allow: ["RichText", "CodeBlock"], max: 200 }]);
});

test("a new field's key is checked", () => {
  assert.equal(fieldKeyProblem("quiz", post), null);
  assert.match(fieldKeyProblem("summary", post) ?? "", /already/);
  assert.match(fieldKeyProblem("Reading Time", post) ?? "", /lower-case/);
  assert.match(fieldKeyProblem("zones", post) ?? "", /reserved/);
});

test("Add a field builds the property and adds it where ProofCMS keeps the site's own fields", () => {
  assert.deepEqual(fieldProperty({ key: "level", label: "Level", kind: "choice", required: false, help: "", choices: "Beginner, Advanced" }),
    { type: "string", enum: ["Beginner", "Advanced"], "x-ui": { label: "Level" } });
  const doc = withField(post, { key: "quiz", label: "", kind: "item", required: true, help: "The lesson's quiz", itemType: "Quiz" });
  const own = doc["x-own"] as any;
  assert.deepEqual(own.properties.quiz, { type: "object", "x-ref": { kind: "content", schema: "Quiz" }, description: "The lesson's quiz" });
  assert.deepEqual(own.required, ["quiz"]);
  assert.ok((doc.properties as any).quiz, "the flattened document shows it too");
  assert.ok(!("quiz" in (post.properties as any)), "the original isn't changed");
  const plain = withField({ type: "object", properties: {} }, { key: "note", label: "", kind: "long", required: false, help: "" });
  assert.deepEqual((plain.properties as any).note, { type: "string", maxLength: 2000, "x-ui": { widget: "textarea" } });
  assert.equal(plain["x-own"], undefined);
});
