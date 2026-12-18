/**
 * Which screen a ProofCMS tool result opens, and the small rules the screens share, kept apart from React so node tests can
 * check them. open_block_editor / open_item_editor return an editor view; open_content_tree (new_page_under for the form) and open_page
 * return { view: "tree" | "page" | "new_page", ... } (src/ProofCMS.Services/Authoring/AppViews.cs).
 */
import type { ItemSummary, TreeNode, VersionSummary } from "../src/api";
import { errorSummary } from "../src/schema-form/problems";
import type { ToolResult } from "./bridge";
import { readView, textOf, type EditorView } from "./editorModel";

export type Access = { edit: boolean; submit: boolean; approve: boolean; publish: boolean };
export const NO_ACCESS: Access = { edit: false, submit: false, approve: false, publish: false };

export type TreeView = { view: "tree"; site: string; siteName: string; path: string; tree: TreeNode; sites: Array<{ key: string; name: string }>; can: Access; summary: string };
export type PageView = { view: "page"; site: string; item: ItemSummary; latest?: VersionSummary | null; live?: VersionSummary | null; can: Access; summary: string };
export type NewPageView = { view: "new_page"; site: string; parent: string; pageTypes: Array<{ key: string; name: string }>; can: Access; summary: string };

/** One screen of the app. page and new_page can also be reached from the tree, with what the tree already knows. */
export type Screen =
  | { kind: "editor"; view: EditorView }
  | { kind: "tree"; view: TreeView }
  | { kind: "page"; site: string; item: string; can: Access; title?: string }
  | { kind: "new_page"; site: string; parent: string; can: Access };

export function screenKey(s: Screen): string {
  switch (s.kind) {
    case "editor": return `editor/${s.view.item.id}/${s.view.block?.id ?? ""}/${s.view.version?.id ?? ""}`;
    case "tree": return `tree/${s.view.site}/${s.view.path}`;
    case "page": return `page/${s.site}/${s.item}`;
    case "new_page": return `new/${s.site}/${s.parent}`;
  }
}

/** The screen in a tool result, or why there isn't one. */
export function readScreen(result: ToolResult | undefined): { screen: Screen } | { error: string } {
  if (!result) return { error: "ProofCMS sent nothing to show." };
  if (result.isError) return { error: errorSummary(textOf(result) || "ProofCMS couldn't open this screen.") };
  let v: any = result.structuredContent;
  if (!v || typeof v !== "object") {
    try { v = JSON.parse(textOf(result)); } catch { v = undefined; }
  }
  if (v && typeof v === "object" && typeof v.editor === "string") {
    const e = readView(result);
    return "view" in e ? { screen: { kind: "editor", view: e.view } } : e;
  }
  const can: Access = { ...NO_ACCESS, ...(v?.can ?? {}) };
  if (v?.view === "tree" && v.tree?.item && typeof v.site === "string")
    return { screen: { kind: "tree", view: { ...v, sites: Array.isArray(v.sites) ? v.sites : [], can } } };
  if (v?.view === "page" && v.item?.id && typeof v.site === "string")
    return { screen: { kind: "page", site: v.site, item: v.item.id, can, title: v.item.name } };
  if (v?.view === "new_page" && typeof v.site === "string")
    return { screen: { kind: "new_page", site: v.site, parent: typeof v.parent === "string" && v.parent ? v.parent : "/", can } };
  return { error: "ProofCMS's answer wasn't a screen this app knows. Ask Claude to open it again." };
}

export type Chip = { label: string; tone: "live" | "edits" | "draft" | "review" | "pending" | "back" | "none" };

/** Where an item stands, in a word or two, for the tree and the page header. */
export function stateChip(item: Pick<ItemSummary, "kind" | "latestState" | "latestVersionId" | "liveVersionId">): Chip {
  if (item.kind === "folder") return { label: "", tone: "none" };
  const live = !!item.liveVersionId;
  const editsAfterLive = live && !!item.latestVersionId && item.latestVersionId !== item.liveVersionId;
  switch (item.latestState) {
    case "in_review": return { label: "In AI review", tone: "review" };
    case "pending_approval": return { label: "Awaiting approval", tone: "pending" };
    case "returned": return { label: "Changes requested", tone: "back" };
    case "archived": return { label: "Archived", tone: "none" };
    case "approved": return { label: "Approved", tone: "pending" };
    case "published": return { label: "Live", tone: "live" };
  }
  if (editsAfterLive) return { label: "Live, with edits", tone: "edits" };
  if (live) return { label: "Live", tone: "live" };
  if (item.latestState === "draft" || item.latestVersionId) return { label: "Draft", tone: "draft" };
  return { label: "", tone: "none" };
}

/** Pages and folders open in the page screen or expand; reusable items open in the item editor. */
export function opensAs(item: Pick<ItemSummary, "kind">): "page" | "item" | "folder" {
  return item.kind === "page" ? "page" : item.kind === "folder" ? "folder" : "item";
}

/** Whether a submitted page is still being worked on by AI review, so the screen should look again shortly. */
export function reviewRunning(state?: string | null, reviewStatus?: string | null): boolean {
  return state === "in_review" || reviewStatus === "running";
}

/** The one-line note the model gets after the author does something in a screen (ui/update-model-context). */
export function contextNote(what: "edited" | "created" | "submitted" | "withdrawn", page: { name: string; url?: string | null; path: string }, extra = ""): string {
  const where = `${page.name} (${page.url ?? page.path})`;
  switch (what) {
    case "edited": return `The author changed the draft of ${where} in the ProofCMS page screen. Call get_item before describing or editing it again.`;
    case "created": return `The author created a new draft page ${where} in the ProofCMS app. Nothing is published.`;
    case "submitted": return `The author submitted ${where} for review in the ProofCMS app${extra ? `: ${extra}` : ""}. get_review shows where it stands.`;
    case "withdrawn": return `The author withdrew ${where} from review in the ProofCMS app. It is a draft again.`;
  }
}
