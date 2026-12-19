// Change sets as Studio shows them. No React here, so it's tested on its own.

export type ChangePlace = { itemId: string; path: string; name: string; kind: string; url?: string | null; where: string; before: string; after: string;
  count: number; status: "ready" | "draft" | "in_review"; note?: string | null };
export type FindResult = { site: string; find: string; replace: string; places: number; found: ChangePlace[]; summary: string };
export type ChangeSetItem = { itemId: string; path: string; name: string; versionId: string; versionNo: number; state: string; approvals: number; requiredApprovals: number };
export type ChangeSetView = {
  id: string; site: string; title: string; find: string; replace: string; note?: string | null; status: string; createdBy: string; createdByName?: string | null;
  agent?: string | null; createdAt: string; changes: Array<{ item_id: string; path: string; name: string; url?: string; where: string; before: string; after: string; count?: number; note?: string }>;
  leftOut: Array<{ item_id: string; why: string }>; items: ChangeSetItem[]; decidedBy?: string | null; decidedAt?: string | null; decisionNote?: string | null;
  publishJobId?: string | null; why: string;
};

/** Which places start ticked: ready ones. A place with someone's unsent edits starts unticked, since those edits would go with it. */
export function defaultPicks(found: ChangePlace[]): Record<string, boolean> {
  return Object.fromEntries(found.map((p) => [p.itemId, p.status === "ready"]));
}

/** The send button's words. */
export function sendLabel(n: number): string {
  return n === 0 ? "Pick at least one place" : `Send ${n} ${n === 1 ? "change" : "changes"} for approval as one change set`;
}

/** Versions that belong to pending sets, so the review queue shows each set once instead of item by item. */
export function inSets(sets: ChangeSetView[]): Set<string> {
  return new Set(sets.filter((s) => s.status === "pending").flatMap((s) => s.items.map((i) => i.versionId)));
}

/** "Approval 1 of 2 on Privacy policy" when some item needs more than one person; otherwise nothing. */
export function waitingOn(set: ChangeSetView): string {
  const more = set.items.filter((i) => i.state === "pending_approval" && i.requiredApprovals > 1 && i.approvals > 0);
  return more.length ? more.map((i) => `approval ${i.approvals} of ${i.requiredApprovals} on ${i.name}`).join("; ") : "";
}
