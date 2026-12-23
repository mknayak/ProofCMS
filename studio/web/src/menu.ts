/** The left menu. Pages and Shared content are the same workspace on two trees (/web and /data). */
export type Area = "home" | "pages" | "shared" | "media" | "forms" | "jobs" | "health" | "reviews" | "proof" | "trust" | "audit" | "admin" | "change" | "copilot" | "import";

export type MenuItem = { area: Area; label: string; count?: number };

/**
 * What the left menu shows: everyone who works on content gets Home, Pages and Shared content; Reviews needs an approver, Admin a
 * site Admin, and Proof anyone who may read proof records. An Auditor who does nothing else sees only what they may read.
 */
export function menuItems(opts: { canApprove: boolean; isSiteAdmin: boolean; mine: number; queue: number; canReadProof?: boolean; auditorOnly?: boolean; lite?: boolean; jobs?: boolean; copilot?: boolean; imports?: boolean }): MenuItem[] {
  if (opts.auditorOnly) return [{ area: "proof", label: "Proof" }, { area: "trust", label: "Trust" }, { area: "audit", label: "Audit log" }];
  // Lite publishes on submit, so Reviews shows only while something from before a switch still waits, and Trust not at all.
  const reviews = opts.canApprove && (!opts.lite || opts.queue > 0);
  return [
    { area: "home", label: "Home", count: opts.mine || undefined },
    // CoPilot needs the AI: a site-wide chat grounded in the site's own pages.
    ...(opts.copilot ? [{ area: "copilot" as Area, label: "CoPilot" }] : []),
    { area: "pages", label: "Pages" },
    { area: "shared", label: "Shared content" },
    { area: "media", label: "Media" },
    { area: "forms", label: "Forms" },
    ...(opts.jobs ? [{ area: "health" as Area, label: "Content health" }, { area: "jobs" as Area, label: "AI Jobs" }] : []),
    ...(reviews ? [{ area: "reviews" as Area, label: "Reviews", count: opts.queue || undefined }] : []),
    ...(opts.canReadProof ? [{ area: "proof" as Area, label: "Proof" }] : []),
    ...(opts.canApprove && !opts.lite ? [{ area: "trust" as Area, label: "Trust" }] : []),
    // Import is set-up work: Developers who also write on the site bring another site's content in.
    ...(opts.imports ? [{ area: "import" as Area, label: "Import" }] : []),
    ...(opts.isSiteAdmin ? [{ area: "audit" as Area, label: "Audit log" }, { area: "admin" as Area, label: "Admin" }] : []),
  ];
}

/** Who gets the Import screen: the import_package tool is a Developer tool, and it writes drafts, so Author too (the server checks). */
export function importsFor(roles: string[]): boolean {
  return roles.includes("developer") && (roles.includes("author") || roles.includes("admin"));
}

/** Roles that may read proof records (the server checks too). */
export function readsProof(roles: string[]): boolean {
  return roles.some((r) => r === "author" || r === "approver" || r === "admin" || r === "auditor");
}

/** Someone whose only role on the site is Auditor: read-only, no drafts. */
export function isAuditorOnly(roles: string[]): boolean {
  return roles.includes("auditor") && !roles.some((r) => r === "author" || r === "approver" || r === "developer" || r === "admin");
}

/** How many things wait on the author, the same groups My work shows. */
export function workCount(work: Record<string, unknown[] | undefined> | null | undefined): number {
  if (!work) return 0;
  return ["returnedByAgent", "rejected", "inReview", "pending", "drafts"].reduce((n, k) => n + (work[k]?.length ?? 0), 0);
}

/** When an opened item lives in the other tree, the menu follows it; Home, Reviews and Admin stay as they are. */
export function areaForPath(area: Area, path: string): Area {
  if (area === "pages" && path.startsWith("/data")) return "shared";
  if (area === "shared" && path.startsWith("/web")) return "pages";
  return area;
}

/** The page workspace's tabs. A page opens on itself; the rest of today's canvas sits under More. */
export type CanvasTab = "preview" | "edit" | "write" | "submit" | "review" | "brief" | "blocks" | "changes" | "checks" | "json" | "history" | "proof";

export const TAB_LABELS: Record<CanvasTab, string> = {
  preview: "Page", edit: "Fields", write: "AI writing", submit: "Submit", review: "AI review", brief: "Brief", blocks: "Zones and blocks",
  changes: "Changes", checks: "Checks", json: "JSON", history: "History", proof: "Proof",
};

export function workspaceTabs(kind: string, canSubmit: boolean, canWrite = false): { main: CanvasTab[]; more: CanvasTab[] } {
  const write: CanvasTab[] = canWrite ? ["write"] : [];
  const main: CanvasTab[] = kind === "page" ? ["preview", "edit", ...write, "changes", "history", "checks", "proof"] : ["edit", ...write, "changes", "history", "checks", "proof"];
  const more: CanvasTab[] = [...(canSubmit ? ["submit" as CanvasTab] : []), "review", "brief", "blocks", "json", ...(kind === "page" ? [] : ["preview" as CanvasTab])];
  return { main, more };
}

export function defaultTab(kind: string): CanvasTab {
  return kind === "page" ? "preview" : "edit";
}

/** Which Home someone lands on, as the prototype shows each role. Admins get the site's week; approvers who don't write get the
 *  decisions waiting on them; everyone else who writes gets "What do you need to get done". Auditors have no Home. */
export type HomeKind = "author" | "approver" | "admin" | "none";
export function homeFor(roles: string[]): HomeKind {
  if (isAuditorOnly(roles)) return "none";
  if (roles.includes("admin")) return "admin";
  if (roles.includes("approver") && !roles.includes("author")) return "approver";
  return "author";
}

/** The phone layout starts below this width (the prototype's Mobile board). */
export const PHONE_MAX = 720;

/** The preview's starting device: a phone shows the mobile page, which fits its width, rather than a desktop page shrunk to a sliver. */
export function defaultDevice(width: number): "desktop" | "mobile" {
  return width < PHONE_MAX ? "mobile" : "desktop";
}

/** First name for a greeting: the first word of the name, or the part of the email before @. */
export function firstName(name?: string | null, email?: string | null): string {
  const n = (name ?? "").trim().split(/\s+/)[0];
  return n || (email ?? "").split("@")[0] || "there";
}
