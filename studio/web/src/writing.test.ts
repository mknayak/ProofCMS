import assert from "node:assert/strict";
import { test } from "node:test";
import { editBody, introTarget, pageText, textTargets, withIntro } from "./writing";

const long = (s: string) => s + " ".repeat(0) + "x".repeat(30);
const fields = {
  summary: long("A summary "), slug: long("a-slug-"), cover: "https://example.com/" + "a".repeat(30), short: "too short",
  zones: {
    main: [
      { id: "b1", type: "Hero", inline: { title: "Hi", subtitle: long("The subtitle ") } },
      { id: "b2", type: "RichText", inline: { body: long("Body text ") } },
      { id: "b3", type: "Testimonial", ref: "itm_shared" },
    ],
  },
};

test("passages are long strings in fields and inline blocks; slugs, links and shared items are left out", () => {
  const t = textTargets(fields);
  assert.deepEqual(t.map((x) => x.id), ["field:summary", "block:b1:subtitle", "block:b2:body"]);
  assert.equal(t[1].label, "main 1 · Hero · subtitle");
  assert.deepEqual(textTargets(null), []);
});

test("keeping a block result saves its whole inline data with the one field changed", () => {
  const t = textTargets(fields);
  assert.deepEqual(editBody("demo", "itm_1", t[1], "New"), { site: "demo", item: "itm_1", kind: "block", blockId: "b1", data: { title: "Hi", subtitle: "New" } });
  assert.deepEqual(editBody("demo", "itm_1", t[0], "New"), { site: "demo", item: "itm_1", kind: "item", patch: { summary: "New" } });
});

test("an introduction goes at the start of the first rich text block", () => {
  const t = textTargets(fields);
  assert.equal(introTarget(t)?.id, "block:b2:body");
  assert.equal(withIntro(" Hello. ", "Body"), "Hello.\n\nBody");
  assert.equal(introTarget([]), null);
  assert.match(pageText("Title", t), /^# Title\n\n/);
});
