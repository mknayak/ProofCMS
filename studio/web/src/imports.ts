/** Shapes and helpers for the Import screen. The report comes from import_package (ProofCMS's ImportReport). */

export type ImportEntry = {
  key?: string | null; kind: string; schema?: string | null; title: string; url?: string | null; path?: string | null; itemId?: string | null;
  outcome: string; sourceStatus?: string | null; notes: string[];
};
export type ImportReport = {
  batchId: string; site: string; name?: string | null; action: "import" | "submit" | "undo"; dryRun: boolean; committed?: boolean; at: string;
  source?: string | null; problems: string[]; entries: ImportEntry[]; notes: string[];
};
export type ImportResult = { summary: string; batch_id?: string | null; report: ImportReport };
export type ImportBatch = { batchId: string; name: string; source?: string | null; status: string; at: string; summary: string; created: number };

/** Words for an entry's outcome, as the report reads it. */
export function outcomeLabel(action: ImportReport["action"], outcome: string): string {
  switch (outcome) {
    case "created": return "Created";
    case "would_create": return "Would create";
    case "kept": return action === "import" ? "Already there" : "Left as it was";
    case "failed": return action === "submit" ? "Not submitted" : "To fix";
    case "removed": return "Removed";
    case "would_remove": return "Would remove";
    case "published": return "Published";
    case "submitted": return "Sent for approval";
    default: return outcome;
  }
}

/** A batch's status in words. */
export function statusLabel(status: string): string {
  switch (status) {
    case "imported": return "Drafts, not submitted";
    case "submitted": return "Submitted";
    case "undone": return "Undone";
    case "partly undone": return "Partly undone";
    default: return status;
  }
}

/** Import is offered only after a check of the same file came back clean. */
export function readyToImport(r: ImportResult | null): boolean {
  return !!r && r.report.action === "import" && r.report.dryRun && r.report.problems.length === 0 && !r.report.entries.some((e) => e.outcome === "failed");
}

/** Totals per schema (parent pages the importer adds count apart), in the order they first appear. */
export function totals(report: ImportReport): Array<{ group: string; counts: Record<string, number> }> {
  const out: Array<{ group: string; counts: Record<string, number> }> = [];
  for (const e of report.entries) {
    const group = e.kind === "parent" ? "Parent pages added" : e.schema ?? e.kind;
    let row = out.find((r) => r.group === group);
    if (!row) { row = { group, counts: {} }; out.push(row); }
    row.counts[e.outcome] = (row.counts[e.outcome] ?? 0) + 1;
  }
  return out;
}

/** The outcomes worth a column for this kind of report. */
export function outcomesFor(action: ImportReport["action"]): string[] {
  return action === "undo" ? ["removed", "would_remove", "kept"] : action === "submit" ? ["published", "submitted", "kept", "failed"] : ["created", "would_create", "kept", "failed"];
}
