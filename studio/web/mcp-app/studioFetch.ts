/**
 * Studio's screens (the page editor, Publish, the new page form) call Studio's own server at /api/*. Inside an MCP host there is
 * no Studio server: the app talks to ProofCMS only through the host's tools/call, as the signed-in person. So the app answers
 * those /api calls itself, with the same ProofCMS tool and arguments that studio/server/index.ts uses for each route, and the
 * same response shapes ({ error, problems } on a refusal). Keep the two in step. No model is involved and nothing new is allowed:
 * ProofCMS checks every call exactly as when Claude makes it.
 */
import type { ToolResult } from "./bridge";

export type CallTool = (name: string, args: Record<string, unknown>) => Promise<ToolResult>;
export type ApiReply = { status: number; body: unknown };

/** A ProofCMS tool refused (its message), as opposed to the host failing to reach it. */
export class ToolError extends Error {}

const newKey = (prefix: string) =>
  `${prefix}-${typeof crypto !== "undefined" && crypto.randomUUID ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(36).slice(2)}`}`;

function textOf(r: ToolResult): string {
  return (r.content ?? []).filter((c) => c.type === "text" && typeof c.text === "string").map((c) => c.text).join("\n");
}

/** Calls one tool and returns its JSON, like studio/server/proofcms.ts call(): ProofCMS tools answer with JSON text. */
export async function callJson<T = any>(callTool: CallTool, name: string, args: Record<string, unknown>): Promise<T> {
  const r = await callTool(name, stripUndefined(args));
  const text = textOf(r);
  if (r.isError) throw new ToolError(text || `${name} failed.`);
  if (r.structuredContent !== undefined && r.structuredContent !== null) return r.structuredContent as T;
  try { return JSON.parse(text) as T; } catch { return text as unknown as T; }
}

function stripUndefined(o: Record<string, unknown>): Record<string, unknown> {
  return Object.fromEntries(Object.entries(o).filter(([, v]) => v !== undefined));
}

/** "InvalidArgument: The URL is taken.\nFix: Free alternatives: …" → "The URL is taken. Free alternatives: …" (as Studio's server). */
export function errorText(message: string): string {
  return message.split("\n").map((l) => l.trim()).filter((l) => l && !l.startsWith("- "))
    .map((l, i) => (i === 0 ? l.replace(/^[A-Z][A-Za-z]+: /, "") : l.replace(/^Fix: /, ""))).join(" ");
}

/** "- $.zones.main[0].inline.title: is required." lines as { path, message }. */
export function problemsOf(message: string): Array<{ path: string; message: string }> {
  return message.split("\n").map((l) => /^- (\$[^:]*): (.*)$/.exec(l.trim())).filter((m): m is RegExpExecArray => !!m).map((m) => ({ path: m[1], message: m[2] }));
}

const num = (v: unknown) => (typeof v === "number" && Number.isInteger(v) && v >= 0 ? v : undefined);
const str = (v: unknown) => (typeof v === "string" ? v : undefined);

/** Studio's POST /api/actions buttons, each exactly one ProofCMS tool (studio/server/index.ts ACTIONS). */
export const ACTIONS: Record<string, (b: any, site: string) => [string, Record<string, unknown>]> = {
  submit: (b, site) => ["submit_for_approval", { item: b.item, site, note: b.note || undefined }],
  withdraw: (b, site) => ["withdraw_submission", { item: b.item, site }],
  rerun_review: (b, site) => ["rerun_review", { item: b.item, site }],
  create_page: (b, site) => ["create_page", { site, url: String(b.url ?? ""), title: String(b.title ?? ""), description: String(b.description ?? ""), schema: String(b.schema ?? "") }],
  add_block: (b, site) => ["edit_blocks", { item: b.item, site, action: "add", zone: String(b.zone ?? ""), type: String(b.type ?? ""), inline: b.inline ?? {}, position: num(b.position) }],
  move_block: (b, site) => ["edit_blocks", { item: b.item, site, action: "move", block_id: String(b.blockId ?? ""), position: num(b.position) }],
  remove_block: (b, site) => ["edit_blocks", { item: b.item, site, action: "remove", block_id: String(b.blockId ?? "") }],
  set_details: (b, site) => ["set_seo", { item: b.item, site, title: str(b.title), description: str(b.description) }],
  move_page: (b, site) => ["move_page", typeof b.folder === "string" ? { item: b.item, site, folder: b.folder } : { item: b.item, site, new_url: String(b.url ?? "") }],
  set_brief: (b, site) => ["set_brief", { item: b.item, site, brief: b.brief && typeof b.brief === "object" ? b.brief : {} }],
};

/** What a ProofCMS refusal looks like to Studio's screens. A step-up (passkey) can't happen inside the chat, so it says where to go. */
function refusal(e: unknown, tool?: string): ApiReply {
  const message = e instanceof Error ? e.message : String(e);
  if (/StepUpRequired/.test(message))
    return { status: 428, body: { error: "ProofCMS wants you to confirm it's you for this step, which can't be done inside the chat. Do it in Studio, or ask Claude to.", tool } };
  if (e instanceof ToolError) return { status: 400, body: { error: errorText(message), problems: problemsOf(message), tool } };
  return { status: 502, body: { error: `Couldn't reach ProofCMS through the chat: ${message}`, tool } };
}

/** Answers one Studio /api request with ProofCMS tools. Unknown routes get 404, so a screen that needs Studio's server says so. */
export async function routeApi(callTool: CallTool, url: string, init?: { method?: string; body?: unknown }): Promise<ApiReply> {
  const u = new URL(url, "https://app.invalid");
  const q = (k: string) => u.searchParams.get(k) ?? "";
  const opt = (k: string) => (u.searchParams.get(k)?.trim() ? u.searchParams.get(k)!.trim() : undefined);
  const method = (init?.method ?? "GET").toUpperCase();
  let body: any = {};
  if (typeof init?.body === "string") { try { body = JSON.parse(init.body); } catch { body = {}; } }
  const call = <T = any>(name: string, args: Record<string, unknown>) => callJson<T>(callTool, name, args);
  const ok = (b: unknown): ApiReply => ({ status: 200, body: b });

  try {
    switch (`${method} ${u.pathname}`) {
      case "GET /api/tree": {
        const depth = Math.min(Math.max(Number(q("depth")) || 1, 0), 4);
        return ok(await call("browse_hierarchy", { site: q("site"), path: q("path") || "/web", depth, take: 200 }));
      }
      case "GET /api/search": {
        const query = q("q").trim();
        if (!query) return ok([]);
        const kind = ["page", "content", "media"].includes(q("kind")) ? q("kind") : undefined;
        return ok(await call("search_content", { query, site: q("site"), kind, schema: opt("schema"), take: 20 }));
      }
      case "GET /api/content": {
        const n = (k: string, d: number, max: number) => Math.min(Math.max(Math.floor(Number(u.searchParams.get(k))) || d, 0), max);
        return ok(await call("list_content", {
          site: q("site"), query: opt("q"), schema: opt("schema"), status: opt("status"), edited_by: opt("edited_by"), section: opt("section"),
          sort: opt("sort") ?? "edited", skip: n("skip", 0, 100_000), take: n("take", 50, 200) || 50,
        }));
      }
      case "GET /api/page-types": return ok(await call("list_schemas", { site: q("site"), kind: "page" }));
      case "GET /api/components": return ok(await call("search_components", { site: q("site"), page_schema: opt("page_schema"), zone: opt("zone") }));
      case "GET /api/schema": return ok(await call("get_schema", { site: q("site"), key: q("key"), include_json: true }));
      case "GET /api/item": {
        const site = q("site");
        const detail = await call<any>("get_item", { item: q("item"), site, include_fields: true });
        const id = detail?.item?.id ?? q("item");
        const [preview, checks, review] = await Promise.all([
          call("get_preview", { item: id, site }).catch(() => null),
          call("check_draft", { item: id, site }).catch(() => null),
          call("get_review", { item: id, site }).catch(() => null),
        ]);
        return ok({ ...detail, preview, checks, review });
      }
      case "GET /api/diff": return ok(await call("diff_versions", { from_version: q("from"), to_version: q("to") }));
      case "GET /api/review": return ok(await call("review_submission", { item: q("item"), site: q("site") }));
      case "POST /api/edit": {
        const site = String(body.site ?? "");
        const item = String(body.item ?? "");
        let tool: string, args: Record<string, unknown>;
        if (body.kind === "block") {
          tool = "edit_blocks";
          args = { item, site, action: "update", block_id: String(body.blockId ?? ""), inline: body.data ?? undefined, variant: typeof body.variant === "string" ? body.variant : undefined };
        } else if (body.kind === "item") {
          tool = "update_draft";
          args = { item, site, fields: body.patch ?? {} };
        } else return { status: 400, body: { error: "kind must be block or item." } };
        try { return ok({ tool, result: await call(tool, { ...args, idempotency_key: newKey("edit") }) }); } catch (e) { return refusal(e, tool); }
      }
      case "POST /api/actions": {
        const make = ACTIONS[String(body.action ?? "")];
        if (!make) return { status: 400, body: { error: `"${String(body.action ?? "")}" isn't available inside the chat. Use Studio for it.` } };
        const [tool, args] = make(body, String(body.site ?? ""));
        try { return ok({ tool, result: await call(tool, { ...args, idempotency_key: newKey("act") }) }); } catch (e) { return refusal(e, tool); }
      }
      default:
        return { status: 404, body: { error: `${u.pathname} needs Studio, so it isn't available inside the chat.` } };
    }
  } catch (e) {
    return refusal(e);
  }
}

/** Points the page's fetch for /api/* at routeApi; everything else (there is nothing else: the CSP blocks the network) is left as is. */
export function installStudioFetch(callTool: CallTool) {
  const original = window.fetch.bind(window);
  window.fetch = async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = typeof input === "string" ? input : input instanceof URL ? input.href : input.url;
    if (!new URL(url, "https://app.invalid").pathname.startsWith("/api/")) return original(input, init);
    const reply = await routeApi(callTool, url, { method: init?.method ?? (typeof input === "object" && "method" in input ? input.method : "GET"), body: init?.body ?? undefined });
    return new Response(JSON.stringify(reply.body ?? null), { status: reply.status, headers: { "Content-Type": "application/json" } });
  };
}
