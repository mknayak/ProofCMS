/** The left menu. Pages and Shared content are the same workspace on two trees (/web and /data). */
export type Area = "home" | "pages" | "shared" | "reviews" | "admin";

export type MenuItem = { area: Area; label: string; count?: number };

/** What the left menu shows: everyone gets Home, Pages and Shared content; Reviews needs approver, Admin a site Admin. */
export function menuItems(opts: { canApprove: boolean; isSiteAdmin: boolean; mine: number; queue: number }): MenuItem[] {
  return [
    { area: "home", label: "Home", count: opts.mine || undefined },
    { area: "pages", label: "Pages" },
    { area: "shared", label: "Shared content" },
    ...(opts.canApprove ? [{ area: "reviews" as Area, label: "Reviews", count: opts.queue || undefined }] : []),
    ...(opts.isSiteAdmin ? [{ area: "admin" as Area, label: "Admin" }] : []),
  ];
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
export type CanvasTab = "preview" | "edit" | "submit" | "review" | "brief" | "blocks" | "changes" | "checks" | "json" | "history";

export const TAB_LABELS: Record<CanvasTab, string> = {
  preview: "Page", edit: "Fields", submit: "Submit", review: "AI review", brief: "Brief", blocks: "Zones and blocks",
  changes: "Changes", checks: "Checks", json: "JSON", history: "History",
};

export function workspaceTabs(kind: string, canSubmit: boolean): { main: CanvasTab[]; more: CanvasTab[] } {
  const main: CanvasTab[] = kind === "page" ? ["preview", "edit", "changes", "history", "checks"] : ["edit", "changes", "history", "checks"];
  const more: CanvasTab[] = [...(canSubmit ? ["submit" as CanvasTab] : []), "review", "brief", "blocks", "json", ...(kind === "page" ? [] : ["preview" as CanvasTab])];
  return { main, more };
}

export function defaultTab(kind: string): CanvasTab {
  return kind === "page" ? "preview" : "edit";
}
