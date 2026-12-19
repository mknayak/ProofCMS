import assert from "node:assert/strict";
import { test } from "node:test";
import { proofPrintHtml } from "./proofPrint.js";

const view = {
  summary: { record: "PR-0042", title: "Pricing" },
  record: {
    site: { name: "TechWayFit" }, recorded_at: "2026-12-19T10:00:00Z", summary: "Approved by 1 of 1 person, with passkey",
    what_went_live: { title: "<script>alert(1)</script>", url: "/pricing", version: 11 },
    decision: { approvals: [{ user_id: "usr_1", name: "Jordan Lim", at: "2026-12-19T09:59:00Z", confirmed_with: "passkey", comment: "Looks right" }] },
    claims: [{ claim: "S$190 a year", backed_by: "key_fact", source: "Price list 2027" }],
    chain: { previous: { record: "PR-0041", hash: "abc" } },
  },
  integrity: { hash: "f00d", keyId: "2026-12-19-77c9", algorithm: "ES256", signature: "sig", verified: true },
};

test("the print view puts the record and fingerprint on every page and escapes what the record holds", () => {
  const html = proofPrintHtml(view);
  assert.ok(html.includes("<footer>PR-0042 · fingerprint f00d</footer>"));
  assert.ok(!html.includes("<script>alert(1)</script>"));
  assert.ok(html.includes("&lt;script&gt;alert(1)&lt;/script&gt;"));
  assert.ok(html.includes("Jordan Lim, Sat, 19 Dec 2026 09:59:00 UTC, confirmed with passkey: “Looks right”"));
  assert.ok(html.includes("Matched a key fact: Price list 2027"));
  assert.ok(html.includes("PR-0041 · abc"));
});
