// Proof records as Studio shows them: plain words for what each part of a record means. No React here, so it's tested on its own.

export type ProofSummary = {
  id: string; record: string; seq: number; kind: string; title: string; approval?: string | null; itemId?: string | null; versionId?: string | null;
  version?: number | null; url?: string | null; summary: string; recordedAt: string; rebuilt: boolean; about?: string | null;
};
export type ProofIntegrity = { hash: string; previousHash?: string | null; keyId: string; algorithm: string; signature: string; verified: boolean; problem?: string | null };
export type ProofView = { summary: ProofSummary; record: Record<string, any>; body: string; integrity: ProofIntegrity; later: ProofSummary[] };
export type ProofList = { site: string; records: ProofSummary[]; next?: number | null };
export type ProofVerification = { site: string; ok: boolean; checked: number; keys: string[]; problems: Array<{ record: string; problem: string }>; summary: string };

/** The list's filters, as the prototype names them. */
export const PROOF_FILTERS: Array<{ key: string; label: string; query: Record<string, string> }> = [
  { key: "all", label: "All", query: {} },
  { key: "auto", label: "Published on its own", query: { approval: "auto" } },
  { key: "people", label: "Approved by a person", query: { approval: "people" } },
  { key: "spot", label: "Spot checks", query: { kind: "spot_check" } },
  { key: "down", label: "Taken down", query: { kind: "unpublished" } },
];

/** "How it was approved" in the list. */
export function howApproved(p: ProofSummary): string {
  switch (p.kind) {
    case "spot_check": return p.about ? `Spot check of ${p.about}` : "Spot check";
    case "unpublished": return p.about ? `Taken down (${p.about})` : "Taken down";
    case "rolled_back": return "Rolled back to this version";
    default: return p.approval === "auto" ? "Published on its own" : p.approval === "people" ? "Approved by people" : "No approval recorded";
  }
}

/** What backed a claim, in words. */
export function backedBy(kind: string): { text: string; ok: boolean } {
  switch (kind) {
    case "key_fact": return { text: "Matches a key fact", ok: true };
    case "source": return { text: "Backed by a source", ok: true };
    case "general_knowledge": return { text: "Passed as general knowledge (the AI's judgement)", ok: true };
    default: return { text: "Not traced to a source", ok: false };
  }
}

/** How an approver confirmed, in words. */
export function confirmedWith(method?: string | null): string {
  if (!method) return "no passkey or authenticator check recorded";
  if (method === "passkey") return "with passkey";
  if (method === "totp") return "with authenticator code";
  if (method.startsWith("sso:")) return `with single sign-on (${method.slice(4)})`;
  if (method === "system") return "by ProofCMS itself";
  return `with ${method}`;
}

export function shortHash(h?: string | null): string {
  return h ? `${h.slice(0, 8)}…${h.slice(-6)}` : "";
}

/** The four review dimensions in the prototype's words. */
export const DIMENSION_LABELS: Record<string, string> = { intent: "Intent", brand: "Brand voice", policy: "Policy", ui: "Access and layout" };

/**
 * What an approver's decision will add to the proof record, before they make it. The same words the record uses, so the decision
 * and the record match.
 */
export function willRecord(q: { approvals: number; requiredApprovals: number; approvedByNames?: string[] | null; className?: string | null }): string[] {
  const after = q.approvals + 1;
  const lines: string[] = [];
  if (after >= q.requiredApprovals) {
    lines.push(`Approved by ${q.requiredApprovals} of ${q.requiredApprovals} ${q.requiredApprovals === 1 ? "person" : "people"}${q.className ? ` under the ${q.className} rule` : ""}.`);
    lines.push("It goes live with a signed proof record once you confirm with your passkey.");
  } else {
    lines.push(`Your approval counts as ${after} of ${q.requiredApprovals}. The record is written when the last person approves and it goes live.`);
  }
  const others = q.approvedByNames ?? [];
  lines.push(`Approvers named in the record: ${[...others, "you"].join(", ")}, each with how they confirmed and when.`);
  return lines;
}

export function readOnlyUntil(until?: string | null): string {
  if (!until) return "Read-only access. You can open and verify proof records and read the audit log. You can't see drafts or change content.";
  const d = new Date(until);
  const when = d.toLocaleDateString(undefined, { year: "numeric", month: "short", day: "numeric" });
  return `Read-only access until ${when}. You can open and verify proof records and read the audit log. You can't see drafts or change content.`;
}

/** The signed record as a file: the exact text that was signed, with its signature and key, so it can be checked offline. */
/** The months an export offers, newest first: this month and the 11 before it, in UTC like the records. */
export function recentMonths(now = new Date(), count = 12): Array<{ value: string; label: string }> {
  const out: Array<{ value: string; label: string }> = [];
  for (let n = 0; n < count; n++) {
    const d = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth() - n, 1));
    out.push({ value: `${d.getUTCFullYear()}-${String(d.getUTCMonth() + 1).padStart(2, "0")}`,
      label: d.toLocaleString("en-US", { month: "long", year: "numeric", timeZone: "UTC" }) });
  }
  return out;
}

export type AuditRow = {
  id: number; at: string; userId: string; userName?: string | null; agent?: string | null; action: string; outcome: string; summary?: string | null;
  flagged: boolean; authMethod?: string | null;
};

/** Who did it, in the audit log: the person's name, and the AI client when one did the work for them. Studio, the CLI and ProofCMS's own jobs aren't AI. */
export function auditWho(r: AuditRow): string {
  const name = r.userName || r.userId;
  const people = ["studio", "browser", "bootstrap", "scheduler", "test", "proof"];
  if (!r.agent || people.includes(r.agent.toLowerCase()) || name === r.agent || name === "ProofCMS") return name;
  return `${name} via ${r.agent}`;
}
