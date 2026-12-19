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
