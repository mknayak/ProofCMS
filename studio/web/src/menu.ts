/** The left menu. Pages and Shared content are the same workspace on two trees (/web and /data). */
export type Area = "home" | "pages" | "shared" | "media" | "forms" | "jobs" | "health" | "reviews" | "proof" | "trust" | "audit" | "admin" | "change" | "copilot" | "import" | "types";

/** The menu's groups, in order: what waits on you, the content itself, whether it's right, and how the site is set up. */
export type MenuGroup = "work" | "content" | "quality" | "setup";
export const GROUP_LABELS: Record<MenuGroup, string> = { work: "Work", content: "Content", quality: "Quality", setup: "Site setup" };

export type MenuItem = { area: Area; label: string; group: MenuGroup; count?: number };

/**
 * What the left menu shows, in four groups. Everyone who works on content gets Home, Pages, Shared content, Media and Forms;
 * Reviews needs an approver, Admin and the Audit log a site Admin, Proof anyone who may read proof records (Trust is a tab inside
 * it), and Content types anyone who writes or sets up the site. CoPilot is a button in the header, not a place. An Auditor who does
 * nothing else sees only what they may read.
 */
export function menuItems(opts: { canApprove: boolean; isSiteAdmin: boolean; mine: number; queue: number; canReadProof?: boolean; auditorOnly?: boolean; lite?: boolean; jobs?: boolean; copilot?: boolean; imports?: boolean; types?: boolean }): MenuItem[] {
  if (opts.auditorOnly) return [{ area: "proof", label: "Proof", group: "quality" }, { area: "audit", label: "Audit log", group: "quality" }];
  // Lite publishes on submit, so Reviews shows only while something from before a switch still waits.
  const reviews = opts.canApprove && (!opts.lite || opts.queue > 0);
  return [
    { area: "home", label: "Home", group: "work", count: opts.mine || undefined },
    ...(reviews ? [{ area: "reviews" as Area, label: "Reviews", group: "work" as MenuGroup, count: opts.queue || undefined }] : []),
    { area: "pages", label: "Pages", group: "content" },
    { area: "shared", label: "Shared content", group: "content" },
    { area: "media", label: "Media", group: "content" },
    { area: "forms", label: "Forms", group: "content" },
    ...(opts.jobs ? [{ area: "health" as Area, label: "Content health", group: "quality" as MenuGroup }, { area: "jobs" as Area, label: "AI Jobs", group: "quality" as MenuGroup }] : []),
    ...(opts.canReadProof ? [{ area: "proof" as Area, label: "Proof", group: "quality" as MenuGroup }] : []),
    ...(opts.isSiteAdmin ? [{ area: "audit" as Area, label: "Audit log", group: "quality" as MenuGroup }] : []),
    // Content types: each type's fields. Authors ask for a field there; Developers add it and make it live.
    ...(opts.types ? [{ area: "types" as Area, label: "Content types", group: "setup" as MenuGroup }] : []),
    // Import is set-up work: Developers who also write on the site bring another site's content in.
    ...(opts.imports ? [{ area: "import" as Area, label: "Import", group: "setup" as MenuGroup }] : []),
    ...(opts.isSiteAdmin ? [{ area: "admin" as Area, label: "Admin", group: "setup" as MenuGroup }] : []),
  ];
}

/** The area the menu marks as open: Trust sits inside Proof, and "Change something everywhere" opens from Home. */
export function menuArea(area: Area): Area {
  return area === "trust" ? "proof" : area === "change" ? "home" : area;
}

/** Who sees Content types: anyone who writes or sets up the site (ProofCMS decides who may change a type). */
export function typesFor(roles: string[]): boolean {
  return roles.some((r) => r === "author" || r === "developer" || r === "admin");
}

/** Who may change a content type's fields (save_schema_draft and promote_schema need ManageSchemas; the server checks). */
export function editsTypes(roles: string[]): boolean {
  return roles.includes("developer") || roles.includes("admin");
}

/** Who sees Proof's Trust tab: Approvers on Proof, and Auditors. */
export function showsTrust(roles: string[], lite: boolean): boolean {
  return roles.includes("auditor") || ((roles.includes("approver") || roles.includes("admin")) && !lite);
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

/**
 * The workspace's tabs: Edit (a page's preview beside its fields, with AI writing on each text field), Checks and proof (the checks,
 * the AI review, what changed and the proof record), History, and the JSON for anyone who needs it. Submit isn't a tab: the
 * Review and submit button at the bottom opens it.
 */
export type CanvasTab = "edit" | "checks" | "history" | "json" | "submit";

export const TAB_LABELS: Record<CanvasTab, string> = {
  edit: "Edit", checks: "Checks and proof", history: "History", json: "Advanced (JSON)", submit: "Review and submit",
};

export function workspaceTabs(_kind: string, _canSubmit = false, _canWrite = false): { main: CanvasTab[]; more: CanvasTab[] } {
  return { main: ["edit", "checks", "history", "json"], more: [] };
}

export function defaultTab(_kind: string): CanvasTab {
  return "edit";
}

/** Where a tab name from before the tabs were merged lands now (Submit's links to Checks, Changes and AI review). */
export function mergedTab(t: string): CanvasTab {
  return t === "edit" || t === "history" || t === "json" || t === "submit" ? t : t === "preview" || t === "write" || t === "blocks" ? "edit" : "checks";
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
