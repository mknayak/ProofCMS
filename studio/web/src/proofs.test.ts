import assert from "node:assert/strict";
import { test } from "node:test";
import { auditWho, backedBy, confirmedWith, howApproved, readOnlyUntil, recentMonths, willRecord, type ProofSummary } from "./proofs";

const base: ProofSummary = { id: "prf_1", record: "PR-0042", seq: 42, kind: "published", title: "RAG", summary: "", recordedAt: "2026-12-19T10:00:00Z", rebuilt: false };

test("the list says how each record went live", () => {
  assert.equal(howApproved({ ...base, approval: "auto" }), "Published on its own");
  assert.equal(howApproved({ ...base, approval: "people" }), "Approved by people");
  assert.equal(howApproved({ ...base, kind: "spot_check", about: "PR-0041" }), "Spot check of PR-0041");
  assert.equal(howApproved({ ...base, kind: "unpublished" }), "Taken down");
});

test("claims and confirmations read as plain words", () => {
  assert.deepEqual(backedBy("source"), { text: "Backed by a source", ok: true });
  assert.equal(backedBy("not_traced").ok, false);
  assert.equal(confirmedWith("passkey"), "with passkey");
  assert.equal(confirmedWith("totp"), "with authenticator code");
  assert.equal(confirmedWith("sso:entra"), "with single sign-on (entra)");
});

test("an approver sees what their decision adds to the record", () => {
  const last = willRecord({ approvals: 1, requiredApprovals: 2, approvedByNames: ["Alex Tan"], className: "Policy and legal" });
  assert.match(last[0], /Approved by 2 of 2 people under the Policy and legal rule/);
  assert.match(last[2], /Alex Tan, you/);
  const first = willRecord({ approvals: 0, requiredApprovals: 2 });
  assert.match(first[0], /1 of 2/);
});

test("an auditor's banner names the end date", () => {
  assert.match(readOnlyUntil("2027-03-31T16:00:00Z"), /^Read-only access until /);
  assert.match(readOnlyUntil(null), /^Read-only access\./);
});

test("the export offers this month and the eleven before it", () => {
  const months = recentMonths(new Date("2026-12-19T10:00:00Z"));
  assert.equal(months.length, 12);
  assert.deepEqual(months[0], { value: "2026-12", label: "December 2026" });
  assert.deepEqual(months[1], { value: "2026-11", label: "November 2026" });
  assert.deepEqual(months[11], { value: "2026-01", label: "January 2026" });
});

test("audit log names the AI client only when one did the work", () => {
  const row = { id: 1, at: "2026-12-01T00:00:00Z", userId: "u1", userName: "Manas", action: "edit", outcome: "ok", flagged: false };
  assert.equal(auditWho({ ...row, agent: "Studio" }), "Manas");
  assert.equal(auditWho({ ...row, agent: null }), "Manas");
  assert.equal(auditWho({ ...row, agent: "claude-desktop" }), "Manas via claude-desktop");
  assert.equal(auditWho({ ...row, userName: "ProofCMS", agent: "scheduler" }), "ProofCMS");
  assert.equal(auditWho({ ...row, userName: null, agent: "Studio" }), "u1");
});
