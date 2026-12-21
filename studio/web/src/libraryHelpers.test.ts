import assert from "node:assert/strict";
import { test } from "node:test";
import { answersCsv, toBase64 } from "./libraryHelpers";

test("form answers download as CSV with one column per question, and formulas stay text", () => {
  const csv = answersCsv([
    { id: "1", itemId: "i", createdAt: "2026-12-19T10:00:00Z", pageUrl: "/contact", answers: { email: "a@b.co", message: "Hi, there" } },
    { id: "2", itemId: "i", createdAt: "2026-12-19T11:00:00Z", answers: { email: "c@d.co", topic: "=HYPERLINK(1)" } },
  ]);
  assert.equal(csv, 'sent_at,page,email,message,topic\n2026-12-19T10:00:00Z,/contact,a@b.co,"Hi, there",\n2026-12-19T11:00:00Z,,c@d.co,,\'=HYPERLINK(1)\n');
});

test("files go up as base64", () => {
  assert.equal(toBase64(new TextEncoder().encode("hello")), "aGVsbG8=");
});
