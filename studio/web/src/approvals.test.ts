import assert from "node:assert/strict";
import { test } from "node:test";
import { approvalsLine, isLastApproval } from "./approvals";

test("one approval reads plainly", () => {
  assert.equal(approvalsLine({ approvals: 0, requiredApprovals: 1 }), "Needs 1 approval.");
  assert.equal(approvalsLine({ approvals: 0, requiredApprovals: 0 }), "Needs 1 approval.");
});

test("two approvals say how many are done and by whom", () => {
  assert.equal(approvalsLine({ approvals: 0, requiredApprovals: 2 }), "Needs 2 approvals. None yet.");
  assert.equal(approvalsLine({ approvals: 1, requiredApprovals: 2, approvedByNames: ["Priya"] }), "Needs 2 approvals. 1 done, by Priya.");
  assert.equal(approvalsLine({ approvals: 2, requiredApprovals: 3, approvedByNames: ["Priya", "Dev"] }), "Needs 3 approvals. 2 done, by Priya and Dev.");
});

test("only the approval that completes the count publishes", () => {
  assert.equal(isLastApproval({ approvals: 0, requiredApprovals: 1 }), true);
  assert.equal(isLastApproval({ approvals: 0, requiredApprovals: 2 }), false);
  assert.equal(isLastApproval({ approvals: 1, requiredApprovals: 2 }), true);
});
