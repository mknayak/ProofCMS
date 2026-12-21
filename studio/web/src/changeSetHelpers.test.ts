import assert from "node:assert/strict";
import { test } from "node:test";
import { defaultPicks, inSets, sendLabel, waitingOn, type ChangePlace, type ChangeSetView } from "./changeSetHelpers";

const place = (itemId: string, status: ChangePlace["status"]): ChangePlace => ({ itemId, path: `/web/${itemId}`, name: itemId, kind: "page", where: "title", before: "a", after: "b", count: 1, status });

test("ready places start ticked, ones with unsent edits don't, and ones in review can't be", () => {
  assert.deepEqual(defaultPicks([place("a", "ready"), place("b", "draft"), place("c", "in_review")]), { a: true, b: false, c: false });
});

test("the send button counts what goes", () => {
  assert.equal(sendLabel(0), "Pick at least one place");
  assert.equal(sendLabel(1), "Send 1 change for approval as one change set");
  assert.equal(sendLabel(6), "Send 6 changes for approval as one change set");
});

const set = (status: string, items: Array<Partial<ChangeSetView["items"][0]>>): ChangeSetView => ({
  id: "cs_1", site: "demo", title: "t", find: "a", replace: "b", status, createdBy: "u", createdAt: "", changes: [], leftOut: [], why: "",
  items: items.map((i, n) => ({ itemId: `i${n}`, path: "/p", name: `Page ${n}`, versionId: `v${n}`, versionNo: 1, state: "pending_approval", approvals: 0, requiredApprovals: 1, ...i })),
});

test("the queue hides items that belong to a pending set", () => {
  assert.deepEqual([...inSets([set("pending", [{}, {}]), set("published", [{ versionId: "x" }])])], ["v0", "v1"]);
});

test("a set says which item still waits for another approver", () => {
  assert.equal(waitingOn(set("pending", [{ approvals: 1, requiredApprovals: 2, name: "Privacy policy" }, { state: "approved" }])), "approval 1 of 2 on Privacy policy");
  assert.equal(waitingOn(set("pending", [{}])), "");
});
