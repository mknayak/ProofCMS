import assert from "node:assert/strict";
import { test } from "node:test";
import { outcomeLabel, readyToImport, statusLabel, totals, type ImportReport } from "./imports";

const report = (over: Partial<ImportReport> = {}): ImportReport => ({
  batchId: "", site: "demo", action: "import", dryRun: true, at: "2026-12-23T00:00:00Z", problems: [], notes: [],
  entries: [
    { key: "post/a", kind: "page", schema: "BlogPost", title: "A", outcome: "would_create", notes: [] },
    { key: "post/b", kind: "page", schema: "BlogPost", title: "B", outcome: "kept", notes: [] },
    { kind: "parent", schema: "BlogIndex", title: "Blogs", url: "/blogs", outcome: "would_create", notes: [] },
  ],
  ...over,
});

test("a clean check offers Import; a problem or a real run doesn't", () => {
  assert.ok(readyToImport({ summary: "", report: report() }));
  assert.ok(!readyToImport({ summary: "", report: report({ problems: ["The site needs the blog package"] }) }));
  assert.ok(!readyToImport({ summary: "", report: report({ entries: [{ key: "x", kind: "page", title: "X", outcome: "failed", notes: ["bad"] }] }) }));
  assert.ok(!readyToImport({ summary: "", report: report({ dryRun: false }) }));
  assert.ok(!readyToImport(null));
});

test("totals group by schema with added parent pages apart, and labels read as the report does", () => {
  assert.deepEqual(totals(report()), [
    { group: "BlogPost", counts: { would_create: 1, kept: 1 } },
    { group: "Parent pages added", counts: { would_create: 1 } },
  ]);
  assert.equal(outcomeLabel("import", "kept"), "Already there");
  assert.equal(outcomeLabel("submit", "failed"), "Not submitted");
  assert.equal(statusLabel("imported"), "Drafts, not submitted");
});
