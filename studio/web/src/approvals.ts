/** How far a submission's approval has got, in plain words. */

/** Plain words for how far approval has got: "Needs 2 approvals. 1 done, by Priya." */
export function approvalsLine(q: { approvals: number; requiredApprovals: number; approvedByNames?: string[] | null }): string {
  const need = Math.max(1, q.requiredApprovals);
  if (need === 1) return "Needs 1 approval.";
  const names = q.approvedByNames ?? [];
  return `Needs ${need} approvals. ${q.approvals ? `${q.approvals} done${names.length ? `, by ${names.join(" and ")}` : ""}.` : "None yet."}`;
}

/** Whether this approval is the one that publishes. */
export const isLastApproval = (q: { approvals: number; requiredApprovals: number }) => q.approvals + 1 >= Math.max(1, q.requiredApprovals);
