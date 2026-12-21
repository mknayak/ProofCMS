import assert from "node:assert/strict";
import { test } from "node:test";
import { countWritten, isBusy, jobButtons, targetLabel, type Job } from "./jobs";

const job = (o: Partial<Job>): Job => ({
  id: "job_1", site: "demo", title: "t", instruction: "i", target: "description", status: "planned", items: 2,
  changes: [{ item_id: "a", path: "/web/a", name: "A", version_id: "v1", after: "x" }, { item_id: "b", path: "/web/b", name: "B", error: "down" }],
  createdBy: "u1", createdAt: "", tokens: 0, estimatedTokens: 0, edition: "proof", next: "", ...o,
});

test("on Proof only another Approver approves; on Lite the planner can", () => {
  assert.deepEqual(jobButtons(job({}), "u1", ["approver", "author"]).map((b) => b.action), ["cancel"]);
  assert.deepEqual(jobButtons(job({}), "u2", ["approver"]).map((b) => b.action), ["approve", "cancel"]);
  assert.deepEqual(jobButtons(job({ edition: "lite" }), "u1", ["author"]).map((b) => b.action), ["approve", "cancel"]);
});

test("a ready job publishes on Lite and goes for approval on Proof", () => {
  const lite = jobButtons(job({ status: "ready", edition: "lite" }), "u1", ["author"]);
  assert.equal(lite[0].label, "Publish all");
  assert.match(lite[0].confirm ?? "", /Publish 1 changes/);
  assert.equal(jobButtons(job({ status: "ready" }), "u1", ["author"])[0].label, "Send for approval");
  assert.equal(countWritten(job({})), 1);
});

test("rolling back a published job needs an Approver on Proof", () => {
  assert.deepEqual(jobButtons(job({ status: "published" }), "u1", ["author"]).map((b) => b.action), []);
  assert.deepEqual(jobButtons(job({ status: "published", edition: "lite" }), "u1", ["author"]).map((b) => b.action), ["roll_back"]);
});

test("labels and polling", () => {
  assert.equal(targetLabel("description"), "Search description");
  assert.equal(targetLabel("field:summary"), "summary");
  assert.ok(isBusy("running"));
  assert.ok(!isBusy("ready"));
});
