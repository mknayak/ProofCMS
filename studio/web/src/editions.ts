/**
 * The two editions of one ProofCMS, as the hybrid prototype's Editions board words them. A site is on one; switching changes no
 * content, history or proof record. The server decides what each edition does (manage_site action=edition); this only words it.
 */
export type Edition = "lite" | "proof";

export const EDITIONS: Record<Edition, { label: string; for: string; lines: string[] }> = {
  lite: {
    label: "Lite",
    for: "For creators and educators",
    lines: [
      "A change goes live when it's submitted: there's no approval step",
      "AI review is advice, scored 0 to 10, and never holds a change",
      "An embargo or an expiry in the brief still stops an early publish",
      "Every version that goes live still gets a proof record",
    ],
  },
  proof: {
    label: "Proof",
    for: "For teams that must prove what AI changed",
    lines: [
      "Workflow rules decide what publishes on its own and what needs 1 to 3 people",
      "AI review can hold a change for a person, never release one",
      "Approvals with a passkey, and Author, Approver, Admin and Auditor roles",
      "Signed, chained proof records for every version that goes live",
    ],
  },
};

/** The site's edition from whoami; a server that doesn't say yet is on Proof, as every site was before editions. */
export function editionOf(sites: Array<{ site: string; edition?: string | null }>, site: string): Edition {
  return sites.find((s) => s.site === site)?.edition === "lite" ? "lite" : "proof";
}

/** What switching does, in one line for the confirm step. */
export function switchLine(to: Edition): string {
  return to === "lite"
    ? "Changes people submit from now on go live straight away. Anything already waiting for an Approver keeps waiting until someone approves or withdraws it."
    : "Changes people submit from now on follow the workflow rules, so some will wait for an Approver. Make sure someone has the Approver role.";
}

/** Installed packages first, then the built-in ones that aren't installed, each once. */
export type PackageRow = { name: string; version?: string | null; description?: string | null; installed: boolean };
export function packageRows(list: any): PackageRow[] {
  const installed: any[] = Array.isArray(list?.installed) ? list.installed : [];
  const builtIn: any[] = Array.isArray(list?.builtIn) ? list.builtIn : [];
  const about = new Map(builtIn.filter((p) => p?.name).map((p) => [p.name as string, p.description as string | null]));
  const seen = new Set<string>();
  const rows: PackageRow[] = [];
  for (const p of installed) if (p?.name && !seen.has(p.name)) { seen.add(p.name); rows.push({ name: p.name, version: p.version, description: about.get(p.name) ?? null, installed: true }); }
  for (const p of builtIn) if (p?.name && !seen.has(p.name)) { seen.add(p.name); rows.push({ name: p.name, version: p.version, description: p.description, installed: false }); }
  return rows;
}
