/** AI Jobs as Studio shows them: what each status means, and which buttons a job shows to whom. ProofCMS decides; this only words it. */

export type JobChange = { item_id: string; path: string; name: string; before?: string | null; after?: string | null; error?: string | null; version_id?: string | null };
export type Job = {
  id: string; site: string; title: string; instruction: string; target: string; status: string; items: number; changes: JobChange[];
  createdBy: string; createdByName?: string | null; approvedBy?: string | null; createdAt: string; finishedAt?: string | null;
  changeSetId?: string | null; publishJobId?: string | null; tokens: number; estimatedTokens: number; error?: string | null; edition: string; next: string;
};

export const STATUS: Record<string, [string, "ok" | "warn" | "bad" | "mute"]> = {
  planned: ["Waiting for approval", "warn"], approved: ["Approved, about to run", "mute"], running: ["Writing drafts", "mute"],
  ready: ["Ready to publish", "warn"], published: ["Published", "ok"], submitted: ["Sent for approval", "mute"],
  rolled_back: ["Rolled back", "mute"], failed: ["Failed", "bad"], cancelled: ["Cancelled", "mute"],
};

export type JobButton = { action: "approve" | "publish" | "roll_back" | "cancel"; label: string; primary?: boolean; confirm?: string };

/** The buttons for a job. On Proof the person who planned it can't approve it; ProofCMS checks again. */
export function jobButtons(job: Job, meId: string, roles: string[]): JobButton[] {
  const lite = job.edition === "lite";
  const approver = roles.includes("approver");
  const writer = roles.includes("author") || roles.includes("admin");
  const out: JobButton[] = [];
  if (job.status === "planned" && (lite ? writer : approver && job.createdBy !== meId))
    out.push({ action: "approve", label: "Approve and run", primary: true });
  if (job.status === "ready" && writer)
    out.push(lite
      ? { action: "publish", label: "Publish all", primary: true, confirm: `Publish ${countWritten(job)} changes now, in one publish?` }
      : { action: "publish", label: "Send for approval", primary: true });
  if (job.status === "published" && (lite ? writer : approver))
    out.push({ action: "roll_back", label: "Roll back", confirm: "Put back what was live before this job, on every page it changed?" });
  if (["planned", "approved", "ready"].includes(job.status) && (job.createdBy === meId || approver)) out.push({ action: "cancel", label: "Cancel" });
  return out;
}

export function countWritten(job: Job): number {
  return job.changes.filter((c) => c.version_id).length;
}

/** "description" reads as "Search description"; "field:summary" as "summary". */
export function targetLabel(target: string): string {
  return target === "description" ? "Search description" : target.startsWith("field:") ? target.slice(6) : target;
}

/** While the Worker has it, the screen checks again every few seconds. */
export const isBusy = (status: string) => status === "approved" || status === "running";
