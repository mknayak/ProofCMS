import { timingSafeEqual } from "node:crypto";
import { existsSync } from "node:fs";
import { join } from "node:path";
import { Readable } from "node:stream";
import cookieParser from "cookie-parser";
import express, { type NextFunction, type Request, type Response } from "express";
import { Task } from "./agent.js";
import { config, serverUrl } from "./config.js";
import { proofPrintHtml } from "./proofPrint.js";
import { zip } from "./zip.js";
import { isWriteAction, MAX_TEXT, promptKey, render, WRITE_ACTIONS, writeWithClaude } from "./writing.js";
import { newId, sign, unsign } from "./crypto.js";
import { ApiKeySource, Credential, finishSignIn, SignInExpired, startSignIn, stepUpUrl, type TokenSource } from "./auth.js";
import { ProofCms, ProofCmsError, STUDIO_AGENT, type WhoAmI } from "./proofcms.js";
import { chats, keys, usage, type ChatLine } from "./store.js";

/**
 * ProofCMS Studio backend. Signs users in through ProofCMS (OAuth 2.1 + PKCE: passkey, email code + authenticator, or SSO),
 * runs one agent session per task (one task per page) on the application's Anthropic key with a monthly token allowance per user,
 * and streams events to the browser over SSE. Tokens and keys stay on the server. Each user's last chat per page is saved so
 * switching pages can start fresh; a saved chat reaches the model again only as a short summary when the user continues it.
 * The agent reaches ProofCMS through a per-task proxy here, which adds the user's current access token.
 */
type Session = { id: string; auth: TokenSource; who: WhoAmI; lastSeen: number; tasks: Set<string> };

const sessions = new Map<string, Session>();
const tasks = new Map<string, Task>();
const app = express();
app.disable("x-powered-by");

// ---------- MCP proxy for task agents (before body parsing: bodies pass through untouched) ----------
// Bound to one task by a random bearer secret; forwards to ProofCMS with the user's fresh access token.
app.all("/mcp-proxy/:id", express.raw({ type: "*/*", limit: "4mb" }), async (req, res) => {
  const t = tasks.get(String(req.params.id));
  const supplied = Buffer.from(String(req.headers.authorization ?? "").replace(/^Bearer /, ""));
  const expected = Buffer.from(t?.proxySecret ?? "");
  if (!t || t.closed || supplied.length !== expected.length || !timingSafeEqual(supplied, expected)) return res.status(401).end();
  const forward = async (force: boolean) => {
    const headers: Record<string, string> = { Authorization: `Bearer ${await t.auth.token(force)}`, "X-ProofCMS-Agent": STUDIO_AGENT };
    for (const h of ["content-type", "accept", "mcp-session-id", "mcp-protocol-version", "last-event-id"])
      if (typeof req.headers[h] === "string") headers[h] = req.headers[h] as string;
    const hasBody = req.method !== "GET" && req.method !== "DELETE" && Buffer.isBuffer(req.body) && req.body.length > 0;
    return fetch(serverUrl(config.mcpUrl), { method: req.method, headers, body: hasBody ? new Uint8Array(req.body) : undefined });
  };
  try {
    let r = await forward(false);
    if (r.status === 401) r = await forward(true);
    res.status(r.status);
    for (const h of ["content-type", "mcp-session-id", "cache-control"]) { const v = r.headers.get(h); if (v) res.setHeader(h, v); }
    if (!r.body) return res.end();
    const body = Readable.fromWeb(r.body as any);
    req.on("close", () => body.destroy());
    body.pipe(res);
  } catch (e) {
    if (e instanceof SignInExpired) return res.status(401).json({ error: e.message });
    res.status(502).json({ error: e instanceof Error ? e.message : String(e) });
  }
});

// Bodies are small, except a media upload and an import package (files, base64), which have their own limits on their routes.
const smallJson = express.json({ limit: "256kb" });
app.use((req, res, next) => (req.path === "/api/media/upload" || (req.path === "/api/imports" && req.method === "POST") ? next() : smallJson(req, res, next)));
app.use(cookieParser());

const COOKIE = "proofcms_studio";
const BROWSER = "proofcms_studio_signin";

function session(req: Request): Session | null {
  const id = unsign(req.cookies?.[COOKIE]);
  const s = id ? sessions.get(id) : undefined;
  if (!s) return null;
  if (Date.now() - s.lastSeen > config.sessionIdleMs || (s.auth instanceof Credential && s.auth.expired)) { endSession(s); return null; }
  s.lastSeen = Date.now();
  return s;
}

function need(req: Request, res: Response, next: NextFunction) {
  const s = session(req);
  if (!s) return res.status(401).json({ error: "Not signed in.", signIn: "/api/oauth/start" });
  res.locals.session = s;
  next();
}

const S = (res: Response) => res.locals.session as Session;
const lc = (s: Session) => new ProofCms(s.auth);
const rolesOn = (s: Session, site: string) =>
  [...new Set([...(s.who.me.globalRoles ?? []), ...(s.who.me.sites.find((x) => x.site === site)?.roles ?? [])])];

function endSession(s: Session) {
  for (const t of s.tasks) { tasks.get(t)?.close(); tasks.delete(t); }
  sessions.delete(s.id);
}

const wrap = (fn: (req: Request, res: Response) => Promise<unknown>) => (req: Request, res: Response) =>
  fn(req, res).catch((e) => {
    if (e instanceof SignInExpired) return res.status(401).json({ error: e.message, signIn: "/api/oauth/start" });
    res.status(e instanceof ProofCmsError ? 400 : 500).json({ error: e instanceof Error ? e.message : String(e) });
  });

async function createSession(req: Request, res: Response, auth: TokenSource) {
  const client = new ProofCms(auth);
  const who = await client.call<WhoAmI>("whoami");
  await client.close();
  const s: Session = { id: newId("ses"), auth, who, lastSeen: Date.now(), tasks: new Set() };
  sessions.set(s.id, s);
  usage.seen(who.me.userId, who.me.email, who.me.name);
  res.cookie(COOKIE, sign(s.id), { httpOnly: true, sameSite: "lax", secure: req.secure, maxAge: config.sessionIdleMs });
  return s;
}

// ---------- Sign-in: OAuth through ProofCMS ----------
app.get("/api/oauth/start", wrap(async (req, res) => {
  const browser = newId("brw");
  res.cookie(BROWSER, sign(browser), { httpOnly: true, sameSite: "lax", secure: req.secure, maxAge: 10 * 60_000 });
  res.redirect(await startSignIn(browser));
}));

app.get("/api/oauth/callback", async (req, res) => {
  try {
    if (req.query.error) throw new Error(req.query.error === "access_denied" ? "Access was not allowed." : String(req.query.error));
    const browser = unsign(req.cookies?.[BROWSER]);
    if (!browser) throw new Error("This sign-in expired. Start again.");
    const cred = await finishSignIn(browser, String(req.query.state ?? ""), String(req.query.code ?? ""));
    await createSession(req, res, cred);
    res.clearCookie(BROWSER).redirect("/");
  } catch (e) {
    res.clearCookie(BROWSER).redirect(`/?signin_error=${encodeURIComponent(e instanceof Error ? e.message : String(e))}`);
  }
});

app.get("/api/auth-config", (_req, res) => res.json({ apiKeyLogin: config.allowApiKey, stepUpUrl: stepUpUrl() }));

// Development fallback only: paste a personal API key.
app.post("/api/login", wrap(async (req, res) => {
  if (!config.allowApiKey) return res.status(404).json({ error: "Sign in with ProofCMS instead." });
  const apiKey = String(req.body?.apiKey ?? "").trim();
  if (!apiKey.startsWith("lcms_")) return res.status(400).json({ error: "Paste your ProofCMS API key (it starts with lcms_)." });
  res.json(publicMe(await createSession(req, res, new ApiKeySource(apiKey))));
}));

app.post("/api/logout", wrap(async (req, res) => {
  const s = session(req);
  if (s) {
    endSession(s);
    if (s.auth instanceof Credential) await s.auth.revoke();
  }
  res.clearCookie(COOKIE).json({ ok: true });
}));

app.get("/api/me", need, (_req, res) => res.json(publicMe(S(res))));

function publicMe(s: Session) {
  return {
    user: { id: s.who.me.userId, email: s.who.me.email, name: s.who.me.name }, globalRoles: s.who.me.globalRoles, sites: s.who.me.sites,
    usage: usage.status(s.who.me.userId), aiReady: keys.appStatus().set || !!keys.resolve(s.who.me.userId, ""),
  };
}

const isStudioAdmin = (s: Session) => (s.who.me.globalRoles ?? []).includes("admin");

// ---------- Settings: the application key, usage and allowances ----------
app.get("/api/settings", need, (req, res) => {
  const site = String(req.query.site ?? "");
  const s = S(res);
  res.json({ appKey: keys.appStatus(), usage: usage.status(s.who.me.userId), model: config.model, maxTurns: config.maxTurns,
    taskBudgetUsd: config.taskBudgetUsd, isStudioAdmin: isStudioAdmin(s), isSiteAdmin: rolesOn(s, site).includes("admin"),
    note: "Studio runs on one Anthropic key for the whole application. It is encrypted on the Studio server and never sent to the browser." });
});

/** Admin: the application key, the default monthly allowance and per-user allowances with this month's usage. */
app.get("/api/admin", need, (_req, res) => {
  const s = S(res);
  if (!isStudioAdmin(s)) return res.status(403).json({ error: "Only a global Admin can manage Studio's key and allowances." });
  res.json({ appKey: keys.appStatus(), defaultAllowance: usage.defaultAllowance(), month: usage.month(), resetsOn: usage.resetsOn(), users: usage.report(), model: config.model });
});

app.put("/api/admin/app-key", need, (req, res) => {
  const s = S(res);
  if (!isStudioAdmin(s)) return res.status(403).json({ error: "Only a global Admin can set the application key." });
  const key = String(req.body?.apiKey ?? "").trim();
  if (!key) { keys.clearApp(); return res.json({ ok: true, cleared: true }); }
  if (!key.startsWith("sk-ant-")) return res.status(400).json({ error: "That doesn't look like an Anthropic API key (sk-ant-…)." });
  keys.setApp(key, s.who.me.email);
  res.json({ ok: true });
});

app.put("/api/admin/allowance", need, (req, res) => {
  const s = S(res);
  if (!isStudioAdmin(s)) return res.status(403).json({ error: "Only a global Admin can change allowances." });
  const raw = req.body?.tokens;
  const tokens = raw === null || raw === "" || raw === undefined ? null : Math.round(Number(raw));
  if (tokens !== null && (!Number.isFinite(tokens) || tokens < 0 || tokens > 1_000_000_000)) return res.status(400).json({ error: "Tokens must be a number between 0 and 1,000,000,000." });
  if (req.body?.default === true) {
    if (tokens === null) return res.status(400).json({ error: "Give the default allowance in tokens." });
    usage.setDefault(tokens, s.who.me.email);
  } else {
    const userId = String(req.body?.userId ?? "");
    if (!userId) return res.status(400).json({ error: "Which user?" });
    usage.setAllowance(userId, tokens, s.who.me.email);
  }
  res.json({ ok: true, users: usage.report(), defaultAllowance: usage.defaultAllowance() });
});

/** Admin: agent review settings for a site (dimensions, thresholds, manual-approval list, spot checks, brand guide, sources). */
app.get("/api/admin/review", need, wrap(async (req, res) => {
  res.json(await once(S(res), "get_review_policy", { site: String(req.query.site ?? "") }));
}));

app.put("/api/admin/review", need, wrap(async (req, res) => {
  const s = S(res);
  const site = String(req.body?.site ?? "");
  if (!rolesOn(s, site).includes("admin")) return res.status(403).json({ error: "Only an Admin of this site can change its review settings." });
  try {
    res.json(await once(s, "set_review_policy", { site, patch: req.body?.patch ?? {}, idempotency_key: newId("rp") }));
  } catch (e) {
    if (e instanceof ProofCmsError && /StepUpRequired/.test(e.message)) return res.status(428).json({ error: e.message, stepUp: stepUpUrl() });
    throw e;
  }
}));

// ---------- Admin console: reviews, rules, standards, insights (per site) ----------
// Reads and writes go straight to ProofCMS tools; ProofCMS enforces who may do what (two-Admin activation, step-up).
const REVIEW_READS: Record<string, "admin" | "approver"> = {
  review_list: "admin", review_insights: "admin", review_configs: "admin", review_record: "approver", get_review_policy: "admin", export_review_config: "admin",
  site_people: "admin", ai_agents: "admin", manage_packages: "admin",
};
const REVIEW_WRITES: Record<string, "admin" | "approver"> = {
  propose_review_config: "admin", dry_run_review_config: "admin", approve_review_config: "admin", reject_review_config: "admin",
  rollback_review_config: "admin", dismiss_review_alert: "admin", explain_review_check: "approver", spot_check: "approver",
  try_review_path: "admin", manage_groups: "admin", manage_users: "admin", manage_site: "admin",
};
/** The console's review-config operations are actions of ProofCMS's single review_config tool. */
const REVIEW_CONFIG_ACTIONS: Record<string, string> = {
  review_configs: "list", export_review_config: "export", propose_review_config: "propose", dry_run_review_config: "dry_run",
  approve_review_config: "approve", reject_review_config: "reject", rollback_review_config: "rollback", try_review_path: "try",
};
/** Maps a console operation to the ProofCMS tool call. */
const reviewCall = (op: string, args: Record<string, unknown>): [string, Record<string, unknown>] => {
  const action = REVIEW_CONFIG_ACTIONS[op];
  if (!action) return [op, args];
  const { reason, ...rest } = args;
  return ["review_config", { ...rest, action, ...(reason !== undefined ? { note: reason } : {}) }];
};
const mayReview = (s: Session, site: string, need: "admin" | "approver") => {
  const roles = [...rolesOn(s, site), ...(s.who.me.globalRoles ?? [])];
  return roles.includes("admin") || (need === "approver" && roles.includes("approver"));
};

app.get("/api/review-admin/:tool", need, wrap(async (req, res) => {
  const tool = String(req.params.tool);
  const site = String(req.query.site ?? "");
  const level = REVIEW_READS[tool];
  if (!level) return res.status(404).json({ error: `Unknown review tool "${tool}".` });
  if (!mayReview(S(res), site, level)) return res.status(403).json({ error: level === "admin" ? "Only an Admin of this site can open the review console." : "Only an Approver or Admin can read review records." });
  const args: Record<string, unknown> = {};
  for (const [k, v] of Object.entries(req.query)) if (typeof v === "string" && v !== "") args[k] = /^\d+$/.test(v) && k !== "site" ? Number(v) : v;
  if (tool === "review_record") delete args.site;
  if (tool === "manage_packages") args.action = "list"; // the Edition and packages screen only lists them
  res.json(await once(S(res), ...reviewCall(tool, args)));
}));

app.post("/api/review-admin/:tool", need, wrap(async (req, res) => {
  const tool = String(req.params.tool);
  const site = String(req.body?.site ?? "");
  const level = REVIEW_WRITES[tool];
  if (!level) return res.status(404).json({ error: `Unknown review tool "${tool}".` });
  if (!mayReview(S(res), site, level)) return res.status(403).json({ error: "You don't have permission for that on this site." });
  const args: Record<string, unknown> = { ...(req.body?.args ?? {}), idempotency_key: newId("rv") };
  if (["propose_review_config", "rollback_review_config", "dismiss_review_alert", "try_review_path"].includes(tool)) args.site = site;
  if (tool === "try_review_path") delete args.idempotency_key; // reads only
  // From the Users and roles screen: add or remove someone in a role group, and invite. Nothing else these tools do.
  if (tool === "manage_groups") {
    if (args.action !== "update" || typeof args.group_id !== "string") return res.status(400).json({ error: "Only adding or removing people in a group is allowed here." });
    for (const k of Object.keys(args)) if (!["action", "group_id", "add_members", "remove_members", "until", "idempotency_key"].includes(k)) delete args[k];
  }
  // From the Edition and packages screen: switch this site's edition. Nothing else manage_site does.
  if (tool === "manage_site") {
    if (args.action !== "edition" || (args.edition !== "lite" && args.edition !== "proof")) return res.status(400).json({ error: "Only switching the edition to lite or proof is allowed here." });
    for (const k of Object.keys(args)) if (!["action", "edition", "idempotency_key"].includes(k)) delete args[k];
    args.key = site;
  }
  if (tool === "manage_users") {
    if (args.action !== "invite" || typeof args.email !== "string") return res.status(400).json({ error: "Only invites are allowed here." });
    for (const k of Object.keys(args)) if (!["action", "email", "name", "idempotency_key"].includes(k)) delete args[k];
  }
  try {
    res.json(await once(S(res), ...reviewCall(tool, args)));
  } catch (e) {
    if (e instanceof ProofCmsError && /StepUpRequired/.test(e.message)) return res.status(428).json({ error: e.message, stepUp: stepUpUrl() });
    throw e;
  }
}));

// ---------- Saved chats: one per page ----------
app.get("/api/chats", need, (req, res) => {
  const s = S(res);
  const item = req.query.item ? String(req.query.item) : null;
  res.json(chats.get(s.who.me.userId, String(req.query.site ?? ""), item));
});

app.delete("/api/chats", need, (req, res) => {
  const s = S(res);
  chats.clear(s.who.me.userId, String(req.query.site ?? ""), req.query.item ? String(req.query.item) : null);
  res.json({ ok: true });
});

app.put("/api/settings/site-key", need, (req, res) => {
  const s = S(res);
  const site = String(req.body?.site ?? "");
  if (!rolesOn(s, site).includes("admin")) return res.status(403).json({ error: "Only an Admin of this site can set its key." });
  const key = String(req.body?.apiKey ?? "").trim();
  if (!key) { keys.clearSite(site); return res.json({ ok: true, cleared: true }); }
  if (!key.startsWith("sk-ant-")) return res.status(400).json({ error: "That doesn't look like an Anthropic API key (sk-ant-…)." });
  keys.setSite(site, key, s.who.me.email);
  res.json({ ok: true });
});

app.put("/api/settings/my-key", need, (req, res) => {
  const s = S(res);
  const key = String(req.body?.apiKey ?? "").trim();
  if (!key) { keys.clearUser(s.who.me.userId); return res.json({ ok: true, cleared: true }); }
  if (!key.startsWith("sk-ant-")) return res.status(400).json({ error: "That doesn't look like an Anthropic API key (sk-ant-…)." });
  keys.setUser(s.who.me.userId, key);
  res.json({ ok: true });
});

// ---------- Direct ProofCMS data (no model involved) ----------
app.get("/api/work", need, wrap(async (req, res) => {
  const s = S(res);
  const site = String(req.query.site ?? "");
  const c = lc(s);
  const roles = rolesOn(s, site);
  const approver = roles.includes("approver") || roles.includes("admin");
  const [work, queue, spots] = await Promise.all([
    roles.includes("author") ? c.call("my_work", { site }) : Promise.resolve(null),
    approver ? c.call("approval_queue", { site }) : Promise.resolve(null),
    approver ? c.call("spot_checks", { site }).catch(() => null) : Promise.resolve(null),
  ]);
  await c.close();
  res.json({ work, queue, spots });
}));

app.get("/api/prompts", need, wrap(async (req, res) => {
  const c = lc(S(res));
  // Prompt templates are MCP prompts: built-in ones plus this site's own, for the roles the user holds here.
  const site = String(req.query.site ?? "");
  const roles = [...rolesOn(S(res), site), ...(S(res).who.me.globalRoles ?? [])];
  try {
    const prompts = (await c.listPrompts()).filter((p) => p.kind === "template" && (p.site === null || p.site === site)
      && (p.roles.length === 0 || p.roles.some((r) => roles.includes(r))));
    res.json(prompts.map((p) => ({ id: p.name, key: p.key, title: p.title, body: p.body, starter: p.starter, scope: p.site ? "site" : "built-in", placeholders: p.placeholders })));
  } finally {
    await c.close();
  }
}));

// ---------- Navigator and canvas (direct, read-only MCP calls) ----------
/** Runs one ProofCMS call as the signed-in user and closes the connection. */
async function once<T = any>(s: Session, tool: string, args: Record<string, unknown>, opts?: { timeoutMs?: number }): Promise<T> {
  const c = lc(s);
  try { return await c.call<T>(tool, args, opts); } finally { await c.close(); }
}

app.get("/api/tree", need, wrap(async (req, res) => {
  const site = String(req.query.site ?? "");
  const path = String(req.query.path ?? "/web");
  const depth = Math.min(Math.max(Number(req.query.depth) || 1, 0), 4);
  res.json(await once(S(res), "browse_hierarchy", { site, path, depth, take: 200 }));
}));

app.get("/api/search", need, wrap(async (req, res) => {
  const q = String(req.query.q ?? "").trim();
  if (!q) return res.json([]);
  // kind and schema narrow the editor's pickers (a media picker, a page picker).
  const kind = ["page", "content", "media"].includes(String(req.query.kind)) ? String(req.query.kind) : undefined;
  const schema = typeof req.query.schema === "string" && req.query.schema ? req.query.schema : undefined;
  res.json(await once(S(res), "search_content", { query: q, site: String(req.query.site ?? ""), kind, schema, take: 20 }));
}));

/**
 * All content: every page on the site with where it stands (list_content). Search, filters, sort and paging run in ProofCMS,
 * so the list stays quick on big sites. No model is involved, so this works without an AI key.
 */
app.get("/api/content", need, wrap(async (req, res) => {
  const str = (k: string) => (typeof req.query[k] === "string" && (req.query[k] as string).trim() ? (req.query[k] as string).trim() : undefined);
  const num = (k: string, d: number, max: number) => Math.min(Math.max(Math.floor(Number(req.query[k])) || d, 0), max);
  res.json(await once(S(res), "list_content", {
    site: String(req.query.site ?? ""), query: str("q"), schema: str("schema"), status: str("status"), edited_by: str("edited_by"),
    section: str("section"), sort: str("sort") ?? "edited", skip: num("skip", 0, 100_000), take: num("take", 50, 200) || 50,
  }));
}));

/**
 * Proof records: the signed record of every version that went live (list_proofs, get_proof, verify_proof). Read-only; ProofCMS checks
 * who may read them (Authors, Approvers, Admins and Auditors). No model is involved.
 */
app.get("/api/proofs", need, wrap(async (req, res) => {
  const str = (k: string) => (typeof req.query[k] === "string" && (req.query[k] as string).trim() ? (req.query[k] as string).trim() : undefined);
  const kind = ["published", "rolled_back", "unpublished", "spot_check"].includes(String(req.query.kind)) ? String(req.query.kind) : undefined;
  const approval = ["auto", "people"].includes(String(req.query.approval)) ? String(req.query.approval) : undefined;
  const before = Number(req.query.before);
  res.json(await once(S(res), "list_proofs", {
    site: String(req.query.site ?? ""), kind, approval, item: str("item"), from: str("from"), to: str("to"),
    before: Number.isInteger(before) && before > 0 ? before : undefined, take: Math.min(Math.max(Number(req.query.take) || 50, 1), 200),
  }));
}));

app.get("/api/proof", need, wrap(async (req, res) => {
  res.json(await once(S(res), "get_proof", { site: String(req.query.site ?? ""), reference: String(req.query.ref ?? "") }));
}));

app.get("/api/proof/verify", need, wrap(async (req, res) => {
  const record = typeof req.query.record === "string" && req.query.record ? req.query.record : undefined;
  res.json(await once(S(res), "verify_proof", { site: String(req.query.site ?? ""), record }));
}));

app.get("/api/trust", need, wrap(async (req, res) => {
  const days = Number(req.query.days);
  res.json(await once(S(res), "proof_trust", { site: String(req.query.site ?? ""), days: [7, 30, 90].includes(days) ? days : 30 }));
}));

app.get("/api/audit", need, wrap(async (req, res) => {
  const str = (k: string) => (typeof req.query[k] === "string" && (req.query[k] as string).trim() ? (req.query[k] as string).trim() : undefined);
  res.json(await once(S(res), "audit_log", {
    site: String(req.query.site ?? ""), user_email: str("user"), item: str("item"), agent: str("agent"),
    take: Math.min(Math.max(Number(req.query.take) || 100, 1), 500),
  }));
}));

/** Media and Forms screens. */
app.get("/api/media", need, wrap(async (req, res) => {
  res.json(await once(S(res), "media_library", { site: String(req.query.site ?? "") }));
}));

app.post("/api/media/upload", express.json({ limit: "15mb" }), need, wrap(async (req, res) => {
  const b = req.body ?? {};
  const str = (v: unknown) => (typeof v === "string" && v.trim() ? v.trim() : undefined);
  if (typeof b.content !== "string" || !b.content) return res.status(400).json({ error: "Pick a file to upload." });
  try {
    res.json(await once(S(res), "upload_media", {
      site: String(b.site ?? ""), file_name: String(b.fileName ?? "upload"), content_base64: b.content, alt: str(b.alt), name: str(b.name),
      item: str(b.item), schema: str(b.schema), folder: str(b.folder), idempotency_key: newId("up"),
    }));
  } catch (e) {
    if (e instanceof ProofCmsError) return res.status(400).json({ error: errorText(e.message), problems: problemsOf(e.message) });
    throw e;
  }
}));

/**
 * Import screen (Developers who also write on the site): the .zip goes straight to import_package, never through a model.
 * validate checks it and writes nothing; import writes drafts, all or nothing; submit and undo take the batch id.
 */
const IMPORT_MAX_BYTES = 20 * 1024 * 1024;
const IMPORT_TIMEOUT_MS = 10 * 60_000;

app.get("/api/imports", need, wrap(async (req, res) => {
  res.json(await once(S(res), "import_package", { action: "list", site: String(req.query.site ?? "") }));
}));

app.get("/api/imports/:batch", need, wrap(async (req, res) => {
  res.json(await once(S(res), "import_package", { action: "status", batch: req.params.batch }));
}));

app.post("/api/imports", express.json({ limit: "30mb" }), need, wrap(async (req, res) => {
  const b = req.body ?? {};
  const action = b.action === "import" ? "import" : "validate";
  if (typeof b.zip !== "string" || !b.zip) return res.status(400).json({ error: "Pick the package's .zip file." });
  if (Buffer.byteLength(b.zip, "base64") > IMPORT_MAX_BYTES) return res.status(400).json({ error: "That package is over 20 MB. Split it into several packages." });
  try {
    res.json(await once(S(res), "import_package", {
      action, site: String(b.site ?? ""), zip_base64: b.zip,
    }, { timeoutMs: IMPORT_TIMEOUT_MS }));
  } catch (e) {
    if (e instanceof ProofCmsError) return res.status(400).json({ error: errorText(e.message), problems: problemsOf(e.message) });
    throw e;
  }
}));

app.post("/api/imports/:batch/:step", need, wrap(async (req, res) => {
  const step = req.params.step;
  if (step !== "submit" && step !== "undo") return res.status(404).json({ error: "Unknown step." });
  const b = req.body ?? {};
  try {
    res.json(await once(S(res), "import_package", step === "submit"
      ? { action: "submit", batch: req.params.batch, only_published_before: b.onlyPublishedBefore === true }
      : { action: "undo", batch: req.params.batch, dry_run: b.dryRun === true, force: b.force === true }, { timeoutMs: IMPORT_TIMEOUT_MS }));
  } catch (e) {
    if (e instanceof ProofCmsError) return res.status(400).json({ error: errorText(e.message), problems: problemsOf(e.message) });
    throw e;
  }
}));

app.get("/api/forms", need, wrap(async (req, res) => {
  res.json(await once(S(res), "forms_overview", { site: String(req.query.site ?? "") }));
}));

app.get("/api/form-entries", need, wrap(async (req, res) => {
  const str = (k: string) => (typeof req.query[k] === "string" && (req.query[k] as string).trim() ? (req.query[k] as string).trim() : undefined);
  res.json(await once(S(res), "list_form_submissions", { site: String(req.query.site ?? ""), form: str("form"), block_id: str("block"), take: 500 }));
}));

/** Change something everywhere: find the text, then send the places kept as one change set; decide a set as a whole. */
app.get("/api/change-sets", need, wrap(async (req, res) => {
  const status = ["pending", "published", "sent_back", "withdrawn", "all"].includes(String(req.query.status)) ? String(req.query.status) : "pending";
  res.json(await once(S(res), "change_set", { action: "list", site: String(req.query.site ?? ""), status }));
}));

app.get("/api/change-set", need, wrap(async (req, res) => {
  res.json(await once(S(res), "change_set", { action: "get", id: String(req.query.id ?? "") }));
}));

app.post("/api/find-everywhere", need, wrap(async (req, res) => {
  const b = req.body ?? {};
  res.json(await once(S(res), "find_everywhere", { site: String(b.site ?? ""), find: String(b.find ?? ""), replace: String(b.replace ?? ""), match_case: b.matchCase !== false }));
}));

/** Writes: errors come back with ProofCMS's own message, and a step-up link when it asks for a passkey. */
async function changeSetWrite(res: Response, args: Record<string, unknown>) {
  try {
    res.json(await once(S(res), "change_set", { ...args, idempotency_key: newId("cs") }));
  } catch (e) {
    if (e instanceof ProofCmsError && /StepUpRequired/.test(e.message)) return res.status(428).json({ error: e.message, stepUp: stepUpUrl() });
    if (e instanceof ProofCmsError) return res.status(400).json({ error: errorText(e.message), problems: problemsOf(e.message) });
    throw e;
  }
}

app.post("/api/change-sets", need, wrap(async (req, res) => {
  const b = req.body ?? {};
  const items = Array.isArray(b.items) ? b.items.filter((x: unknown) => typeof x === "string").slice(0, 500) : [];
  const leftOut: Record<string, string> = {};
  if (b.leftOut && typeof b.leftOut === "object") for (const [k, v] of Object.entries(b.leftOut)) if (typeof v === "string" && v.trim()) leftOut[k] = v.trim().slice(0, 300);
  await changeSetWrite(res, {
    action: "create", site: String(b.site ?? ""), find: String(b.find ?? ""), replace: String(b.replace ?? ""), items,
    title: typeof b.title === "string" && b.title.trim() ? b.title.trim() : undefined, note: typeof b.note === "string" && b.note.trim() ? b.note.trim() : undefined,
    left_out: Object.keys(leftOut).length ? leftOut : undefined, match_case: b.matchCase !== false,
  });
}));

app.post("/api/change-sets/:id/decide", need, wrap(async (req, res) => {
  const action = String(req.body?.action ?? "");
  if (!["approve", "send_back", "withdraw"].includes(action)) return res.status(400).json({ error: "approve, send_back or withdraw." });
  await changeSetWrite(res, { action, id: String(req.params.id), note: typeof req.body?.note === "string" && req.body.note.trim() ? req.body.note.trim() : undefined });
}));

/** Proof exports, audited by ProofCMS: one record as JSON, a period as a ZIP, or the print view of one record. */
type ExportFile = { name: string; content: string };
type ExportResult = { site: string; title: string; fileName: string; people: string; records: number; files: ExportFile[] };
const safeName = (n: string) => n.replace(/[^A-Za-z0-9._-]+/g, "-").slice(0, 120) || "proof-export";

app.get("/api/proof/export", need, wrap(async (req, res) => {
  const str = (k: string) => (typeof req.query[k] === "string" && (req.query[k] as string).trim() ? (req.query[k] as string).trim() : undefined);
  const record = str("record");
  const format = record ? (req.query.format === "zip" ? "zip" : "json") : "zip";
  const people = req.query.people === "ids" ? "ids" : "names";
  const out = await once<ExportResult>(S(res), "export_proofs", {
    site: String(req.query.site ?? ""), record, month: str("month"), from: str("from"), to: str("to"), section: str("section"), people, format,
  });
  res.setHeader("Content-Disposition", `attachment; filename="${safeName(out.fileName)}"`);
  res.setHeader("Cache-Control", "no-store");
  if (format === "json") return res.type("application/json").send(out.files[0]?.content ?? "{}");
  res.type("application/zip").send(zip(out.files));
}));

app.get("/api/proof/print", need, wrap(async (req, res) => {
  const site = String(req.query.site ?? ""), ref = String(req.query.ref ?? "");
  const people = req.query.people === "ids" ? "ids" : "names";
  // The export call writes "printed PR-0042" to the audit log (and refuses ids to anyone but an Admin); the view needs integrity too.
  const out = await once<ExportResult>(S(res), "export_proofs", { site, record: ref, people, format: "print" });
  const view = await once<any>(S(res), "get_proof", { site, reference: ref });
  if (people === "ids") view.record = JSON.parse(out.files[0].content).record_with_ids;
  res.setHeader("Cache-Control", "no-store");
  res.setHeader("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'");
  res.type("html").send(proofPrintHtml(view, people));
}));

/** Content types: every schema on the site (page, content, component, media), for the Content types screen and New item. */
app.get("/api/schemas", need, wrap(async (req, res) => {
  const kind = ["page", "content", "component", "media"].includes(String(req.query.kind)) ? String(req.query.kind) : undefined;
  res.json(await once(S(res), "list_schemas", { site: String(req.query.site ?? ""), kind }));
}));

/** Open requests from authors for a new field or type (developers resolve them on Content types). */
app.get("/api/schema-requests", need, wrap(async (req, res) => {
  res.json(await once(S(res), "schema_requests", { site: String(req.query.site ?? ""), include_closed: req.query.closed === "1" }));
}));

/** The page types an author can create (page schemas). */
app.get("/api/page-types", need, wrap(async (req, res) => {
  res.json(await once(S(res), "list_schemas", { site: String(req.query.site ?? ""), kind: "page" }));
}));

/** The block types a page type's zone allows, for the editor's block picker. */
app.get("/api/components", need, wrap(async (req, res) => {
  res.json(await once(S(res), "search_components", {
    site: String(req.query.site ?? ""), page_schema: String(req.query.page_schema ?? "") || undefined, zone: String(req.query.zone ?? "") || undefined,
  }));
}));

/** A schema's JSON (current version, nested components resolved) for the generated editor. */
app.get("/api/schema", need, wrap(async (req, res) => {
  res.json(await once(S(res), "get_schema", { site: String(req.query.site ?? ""), key: String(req.query.key ?? ""), include_json: true }));
}));

/**
 * The generated editor's Save: one ProofCMS tool, no model. A block saves its whole data (edit_blocks update); an item saves a
 * merge patch of its fields (update_draft). Validation problems come back with their paths so the form can show them on the field.
 */
app.post("/api/edit", need, wrap(async (req, res) => {
  const b = req.body ?? {};
  const site = String(b.site ?? "");
  const item = String(b.item ?? "");
  let tool: string, args: Record<string, unknown>;
  if (b.kind === "block") {
    tool = "edit_blocks";
    args = { item, site, action: "update", block_id: String(b.blockId ?? ""), inline: b.data ?? undefined, variant: typeof b.variant === "string" ? b.variant : undefined };
  } else if (b.kind === "item") {
    tool = "update_draft";
    args = { item, site, fields: b.patch ?? {} };
  } else return res.status(400).json({ error: "kind must be block or item." });
  try {
    const result = await once(S(res), tool, { ...args, idempotency_key: newId("edit") });
    res.json({ tool, result });
  } catch (e) {
    if (e instanceof ProofCmsError && /StepUpRequired/.test(e.message)) return res.status(428).json({ error: e.message, stepUp: stepUpUrl(), tool });
    if (e instanceof ProofCmsError) return res.status(400).json({ error: errorText(e.message), problems: problemsOf(e.message), tool });
    throw e;
  }
}));

/**
 * AI Jobs: read jobs, and plan, approve, publish, roll back or cancel one. Each maps to ProofCMS's ai_jobs tool, which checks who may do
 * what (on Proof another Approver approves; roll back asks for a passkey). No model runs here: ProofCMS's Worker writes the drafts.
 */
const JOB_ARGS: Record<string, string[]> = {
  plan: ["instruction", "target", "schema", "path", "only_empty", "max", "title"],
  approve: ["id"], publish: ["id"], roll_back: ["id"], cancel: ["id"],
};
/** Content health: counts of what needs attention, with the items and a way to fix each (content_health, read-only). */
app.get("/api/health", need, wrap(async (req, res) => {
  res.json(await once(S(res), "content_health", { site: String(req.query.site ?? "") }));
}));

app.get("/api/jobs", need, wrap(async (req, res) => {
  const site = String(req.query.site ?? "");
  const id = typeof req.query.id === "string" && req.query.id ? req.query.id : null;
  res.json(await once(S(res), "ai_jobs", id ? { action: "get", id } : { action: "list", site }));
}));
app.post("/api/jobs", need, wrap(async (req, res) => {
  const b = req.body ?? {};
  const action = String(b.action ?? "");
  const allowed = JOB_ARGS[action];
  if (!allowed) return res.status(400).json({ error: "action must be plan, approve, publish, roll_back or cancel." });
  const args: Record<string, unknown> = { action, idempotency_key: newId("job") };
  if (action === "plan") args.site = String(b.site ?? "");
  for (const k of allowed) if (b[k] !== undefined && b[k] !== null && b[k] !== "") args[k] = b[k];
  try {
    res.json(await once(S(res), "ai_jobs", args));
  } catch (e) {
    if (e instanceof ProofCmsError && /StepUpRequired/.test(e.message)) return res.status(428).json({ error: e.message, stepUp: stepUpUrl() });
    if (e instanceof ProofCmsError) return res.status(400).json({ error: errorText(e.message) });
    throw e;
  }
}));

/**
 * The AI writing panel: rewrites the text the author picked, or writes a title, search description or introduction from the whole
 * page. The prompt is the site's own writing-* template when the ai-writing package is installed (so a site can edit it), else the
 * same wording built in. Nothing is saved: the browser saves the result only when the author keeps it, through /api/edit.
 */
app.post("/api/write", need, wrap(async (req, res) => {
  const s = S(res);
  const b = req.body ?? {};
  const site = String(b.site ?? "");
  const action = b.action;
  if (!isWriteAction(action)) return res.status(400).json({ error: `Unknown writing action. Use one of: ${Object.keys(WRITE_ACTIONS).join(", ")}.` });
  const roles = [...rolesOn(s, site), ...(s.who.me.globalRoles ?? [])];
  if (!roles.includes("author") && !roles.includes("admin")) return res.status(403).json({ error: "Only an Author or Admin of this site can write with AI here." });
  const text = String(b.text ?? "");
  if (!text.trim()) return res.status(400).json({ error: "There's no text to work on." });
  if (text.length > MAX_TEXT) return res.status(400).json({ error: `That's ${text.length.toLocaleString("en")} characters; the panel works on up to ${MAX_TEXT.toLocaleString("en")}. Pick one block instead.` });
  const anthropic = keys.resolve(s.who.me.userId, site);
  if (!anthropic) return res.status(400).json({ error: "Studio has no AI key yet. A global Admin sets it in Settings → Admin." });
  if (!usage.canSpend(s.who.me.userId)) {
    const st = usage.status(s.who.me.userId);
    return res.status(402).json({ error: `You've used this month's AI allowance (${st.used.toLocaleString("en")} of ${st.allowance.toLocaleString("en")} tokens). It resets on ${st.resetsOn}, or an Admin can raise it.`, usage: st });
  }
  const args = { text, title: String(b.title ?? "").slice(0, 300) };
  const c = lc(s);
  let prompt: string, source: "site" | "built-in";
  try {
    const all = await c.listPrompts().catch(() => []);
    const mine = all.filter((p) => p.kind === "template" && p.key === promptKey(action) && (p.site === site || p.site === null))
      .sort((x, y) => (x.site === site ? 0 : 1) - (y.site === site ? 0 : 1))[0];
    if (mine) { prompt = await c.getPrompt(mine.name, { site, ...args }); source = "site"; }
    else { prompt = render(WRITE_ACTIONS[action].template, args); source = "built-in"; }
  } finally { await c.close(); }
  const out = await writeWithClaude({ key: anthropic.key, model: config.model, prompt });
  const st = usage.add(s.who.me.userId, out.usage);
  if (!out.text) return res.status(502).json({ error: "The AI sent back no text. Try again.", usage: st });
  res.json({ text: out.text, truncated: out.truncated, source, usage: st });
}));

/** "- $.zones.main[0].inline.title: is required." lines of a ProofCMS error, as { path, message }. */
/** A tool error for people: "InvalidArgument: The URL is taken.\nFix: Free alternatives: …" becomes "The URL is taken. Free alternatives: …" (field problems go separately). */
function errorText(message: string): string {
  return message.split("\n").map((l) => l.trim()).filter((l) => l && !l.startsWith("- "))
    .map((l, i) => (i === 0 ? l.replace(/^An error occurred invoking '[a-z_]+': /, "").replace(/^[A-Z][A-Za-z]+: /, "") : l.replace(/^Fix: /, ""))).join(" ");
}

function problemsOf(message: string): Array<{ path: string; message: string }> {
  return message.split("\n").map((l) => /^- (\$[^:]*): (.*)$/.exec(l.trim())).filter((m): m is RegExpExecArray => !!m).map((m) => ({ path: m[1], message: m[2] }));
}

/** Everything the canvas needs for one item: fields, versions, a pickable preview link and the checks. */
app.get("/api/item", need, wrap(async (req, res) => {
  const site = String(req.query.site ?? "");
  const item = String(req.query.item ?? "");
  const c = lc(S(res));
  try {
    const detail = await c.call<any>("get_item", { item, site, include_fields: true });
    const id = detail.item?.id ?? item;
    const [preview, checks, review] = await Promise.all([
      c.call("get_preview", { item: id, site }).catch(() => null),
      c.call("check_draft", { item: id, site }).catch(() => null),
      c.call("get_review", { item: id, site }).catch(() => null),
    ]);
    res.json({ ...detail, preview, checks, review });
  } finally { await c.close(); }
}));

app.get("/api/diff", need, wrap(async (req, res) => {
  res.json(await once(S(res), "diff_versions", { from_version: String(req.query.from ?? ""), to_version: String(req.query.to ?? "") }));
}));

app.get("/api/review", need, wrap(async (req, res) => {
  res.json(await once(S(res), "review_submission", { item: String(req.query.item ?? ""), site: String(req.query.site ?? "") }));
}));

/**
 * Canvas buttons: deterministic actions that skip the model (no tokens). Each maps to exactly one ProofCMS tool, so permissions, checks
 * and audit are the same as when the AI calls it. The browser has already asked the person to confirm.
 */
const ACTIONS: Record<string, (b: any, site: string) => [string, Record<string, unknown>]> = {
  submit: (b, site) => ["submit_for_approval", { item: b.item, site, note: b.note || undefined }],
  withdraw: (b, site) => ["withdraw_submission", { item: b.item, site }],
  rerun_review: (b, site) => ["rerun_review", { item: b.item, site }],
  rollback: (b, site) => ["rollback", { item: b.item, site, to_version: b.toVersion || undefined }],
  unpublish: (b, site) => ["unpublish", { item: b.item, site, reason: b.reason || undefined }],
  approve: (b) => ["approve", { version_id: b.version, comment: b.comment || undefined, publish_now: b.publishNow !== false }],
  reject: (b) => ["reject", { version_id: b.version, reason: String(b.reason ?? "").trim() || "Changes requested." }],
  comment: (b) => ["comment", { version_id: b.version, body: String(b.body ?? ""), field_path: b.fieldPath || undefined }],
  spot_check: (b) => ["spot_check", { review_id: b.review, verdict: b.verdict === "disagree" ? "disagree" : "agree", note: b.note || undefined }],
  // The page editor. Each changes only the draft (nothing reaches visitors until it's approved), so the editor saves without asking.
  create_page: (b, site) => ["create_page", { site, url: String(b.url ?? ""), title: String(b.title ?? ""), description: String(b.description ?? ""), schema: String(b.schema ?? "") }],
  add_block: (b, site) => ["edit_blocks", { item: b.item, site, action: "add", zone: String(b.zone ?? ""), type: String(b.type ?? ""), inline: b.inline ?? {}, position: num(b.position) }],
  move_block: (b, site) => ["edit_blocks", { item: b.item, site, action: "move", block_id: String(b.blockId ?? ""), position: num(b.position) }],
  remove_block: (b, site) => ["edit_blocks", { item: b.item, site, action: "remove", block_id: String(b.blockId ?? "") }],
  set_details: (b, site) => ["set_seo", { item: b.item, site, title: str(b.title), description: str(b.description) }],
  move_page: (b, site) => ["move_page", typeof b.folder === "string" ? { item: b.item, site, folder: b.folder } : { item: b.item, site, new_url: String(b.url ?? "") }],
  set_brief: (b, site) => ["set_brief", { item: b.item, site, brief: b.brief && typeof b.brief === "object" ? b.brief : {} }],
  // The navigator and Shared content: a folder for pages, a new shared item (a draft, like a new page).
  create_section: (b, site) => ["create_section", { site, parent: String(b.parent ?? "/web"), slug: String(b.slug ?? ""), name: String(b.name ?? "") }],
  create_item: (b, site) => ["create_item", { site, schema: String(b.schema ?? ""), name: String(b.name ?? ""), fields: b.fields && typeof b.fields === "object" ? b.fields : {}, folder: str(b.folder) }],
  // Content types: an author asks for a field; a developer saves a draft (with its impact), makes it live, or closes a request.
  request_schema: (b, site) => ["request_schema", { site, summary: String(b.summary ?? ""), detail: str(b.detail) }],
  save_schema_draft: (b, site) => ["save_schema_draft", { site, key: String(b.key ?? ""), name: String(b.name ?? ""), kind: String(b.kind ?? ""), json: b.json && typeof b.json === "object" ? b.json : {} }],
  promote_schema: (b, site) => ["promote_schema", { site, key: String(b.key ?? ""), accept_breaking: b.acceptBreaking === true }],
  resolve_schema_request: (b, site) => ["schema_requests", { site, request_id: String(b.request ?? ""), resolution: str(b.resolution), declined: b.declined === true }],
};
function num(v: unknown): number | undefined { return typeof v === "number" && Number.isInteger(v) && v >= 0 ? v : undefined; }
function str(v: unknown): string | undefined { return typeof v === "string" ? v : undefined; }

app.post("/api/actions", need, wrap(async (req, res) => {
  const action = String(req.body?.action ?? "");
  const make = ACTIONS[action];
  if (!make) return res.status(400).json({ error: `Unknown action "${action}".` });
  const site = String(req.body?.site ?? "");
  const [tool, args] = make(req.body ?? {}, site);
  try {
    const result = await once(S(res), tool, { ...args, idempotency_key: newId("act") });
    res.json({ tool, result });
  } catch (e) {
    if (e instanceof ProofCmsError && /StepUpRequired/.test(e.message)) return res.status(428).json({ error: e.message, stepUp: stepUpUrl(), tool });
    // ProofCMS said no (validation, a conflict, a permission): show its message, with any field problems for forms.
    if (e instanceof ProofCmsError) return res.status(400).json({ error: errorText(e.message), problems: problemsOf(e.message), tool });
    throw e;
  }
}));

// ---------- Tasks: one chat per task ----------
/** The saved-chat key for CoPilot (not an item id: item ids start with itm_). */
const COPILOT_CHAT = "@copilot";

app.post("/api/tasks", need, wrap(async (req, res) => {
  const s = S(res);
  const site = String(req.body?.site ?? "");
  if (!s.who.me.sites.some((x) => x.site === site) && (s.who.me.globalRoles ?? []).length === 0)
    return res.status(403).json({ error: `You have no role on site "${site}".` });
  const anthropic = keys.resolve(s.who.me.userId, site);
  if (!anthropic) return res.status(400).json({ error: "Studio has no AI key yet. A global Admin sets it in Settings → Admin." });
  const userId = s.who.me.userId;
  if (!usage.canSpend(userId)) {
    const st = usage.status(userId);
    return res.status(402).json({ error: `You've used this month's AI allowance (${st.used.toLocaleString("en")} of ${st.allowance.toLocaleString("en")} tokens). It resets on ${st.resetsOn}, or an Admin can raise it.`, usage: st });
  }
  // CoPilot is one site-wide chat per person, saved under its own key; it never binds to a page.
  const mode = req.body?.mode === "copilot" ? "copilot" : "studio";
  const item = mode === "copilot" ? COPILOT_CHAT : typeof req.body?.item === "string" && req.body.item ? String(req.body.item) : null;

  const client = lc(s);
  let text = String(req.body?.text ?? "").trim();
  if (req.body?.promptId) {
    const used = await client.getPrompt(String(req.body.promptId), { site, ...(req.body.args ?? {}) });
    text = used + (text ? `\n\n${text}` : "");
  }
  if (req.body?.resumeItem) text = (await brief(client, site, String(req.body.resumeItem))) + (text ? `\n\n${text}` : "");
  // Continuing a saved chat sends a short summary of it, never the whole transcript.
  if (req.body?.continue === true) {
    const saved = chats.get(userId, site, item);
    if (saved) text = `${summariseChat(saved.lines)}\n\n${text}`;
  }
  if (!text) return res.status(400).json({ error: "Say what you want to do, or pick a starter." });

  const task = new Task({
    userId, userName: s.who.me.name || s.who.me.email, site, roles: rolesOn(s, site),
    anthropicKey: anthropic.key, proofCms: client, auth: s.auth, item, mode,
    onUsage: (u) => usage.add(userId, u),
    canSpend: () => usage.canSpend(userId),
    onSave: (it, title, lines) => chats.save(userId, { site, item: it, title, updatedAt: new Date().toISOString(), lines }),
    onBind: (from, to) => chats.move(userId, site, from, to),
  });
  tasks.set(task.id, task);
  s.tasks.add(task.id);
  await task.start(text);
  res.json({ id: task.id, keySource: anthropic.source, item, usage: usage.status(userId) });
}));

function ownTask(req: Request, res: Response): Task | null {
  const t = tasks.get(String(req.params.id));
  if (!t || !S(res).tasks.has(t.id)) { res.status(404).json({ error: "Task not found (it may have ended)." }); return null; }
  return t;
}

app.get("/api/tasks/:id/events", need, (req, res) => {
  const t = ownTask(req, res);
  if (!t) return;
  res.writeHead(200, { "Content-Type": "text/event-stream", "Cache-Control": "no-cache, no-transform", Connection: "keep-alive" });
  const off = t.subscribe((e) => res.write(`data: ${JSON.stringify(e)}\n\n`));
  const ping = setInterval(() => res.write(": ping\n\n"), 20000);
  req.on("close", () => { off(); clearInterval(ping); });
});

app.post("/api/tasks/:id/messages", need, (req, res) => {
  const t = ownTask(req, res);
  if (!t) return;
  const text = String(req.body?.text ?? "").trim();
  if (!text) return res.status(400).json({ error: "Empty message." });
  try { t.send(text); } catch (e) { return res.status(402).json({ error: e instanceof Error ? e.message : String(e), usage: usage.status(t.userId) }); }
  res.json({ ok: true });
});

app.post("/api/tasks/:id/confirm", need, (req, res) => {
  const t = ownTask(req, res);
  if (!t) return;
  const ok = t.resolveConfirm(String(req.body?.id ?? ""), req.body?.allow === true, req.body?.note);
  res.status(ok ? 200 : 404).json({ ok });
});

app.post("/api/tasks/:id/interrupt", need, wrap(async (req, res) => {
  const t = ownTask(req, res);
  if (!t) return;
  await t.interrupt();
  res.json({ ok: true });
}));

app.delete("/api/tasks/:id", need, (req, res) => {
  const t = ownTask(req, res);
  if (!t) return;
  t.close();
  tasks.delete(t.id);
  S(res).tasks.delete(t.id);
  res.json({ ok: true });
});

// ---------- Screenshots (optional: needs `npx playwright install chromium`) ----------
let browserPromise: Promise<any> | null = null;
app.get("/api/screenshot", need, wrap(async (req, res) => {
  const url = String(req.query.url ?? "");
  const width = Math.min(Math.max(Number(req.query.width) || 1280, 320), 1920);
  const allowed = new URL(config.mcpUrl).origin;
  if (!url.startsWith(`${allowed}/preview/`)) return res.status(400).json({ error: "Only ProofCMS preview links can be captured." });
  try {
    browserPromise ??= import("playwright").then((p) => p.chromium.launch());
    const browser = await browserPromise;
    const page = await browser.newPage({ viewport: { width, height: 900 } });
    await page.goto(serverUrl(url), { waitUntil: "networkidle", timeout: 15000 });
    const png = await page.screenshot({ fullPage: true, type: "png" });
    await page.close();
    res.type("png").send(png);
  } catch (e) {
    browserPromise = null;
    res.status(501).json({ error: "Screenshots need Playwright: run `npx playwright install chromium` in the studio folder.", detail: String(e) });
  }
}));

/** At most ~3,000 characters: the last exchanges of a saved chat, for continuing it without resending it. */
function summariseChat(lines: ChatLine[]): string {
  const out: string[] = [];
  let size = 0;
  for (const l of [...lines].reverse()) {
    const t = l.kind === "user" ? `Me: ${l.text}` : l.kind === "assistant" ? `You: ${l.text}` : l.kind === "tool" ? `• ${l.text}` : "";
    if (!t) continue;
    const clipped = t.length > 400 ? `${t.slice(0, 397)}…` : t;
    if (size + clipped.length > 3000 || out.length >= 14) break;
    out.unshift(clipped);
    size += clipped.length;
  }
  return ["[Earlier chat]", "Summary of the last part of our earlier chat about this page (the content may have changed since; check before relying on it):", ...out, "[/Earlier chat]"].join("\n");
}

/** Resuming never replays old chat: build a short brief from CMS state and start fresh. */
async function brief(client: ProofCms, site: string, item: string): Promise<string> {
  const detail = await client.call<any>("get_item", { item, site });
  const work = await client.call<any>("my_work", { site }).catch(() => null);
  const mine = [...(work?.drafts ?? []), ...(work?.pending ?? []), ...(work?.rejected ?? [])].find((w: any) => w.item?.id === detail.item?.id);
  const lines = [
    `Resume work on ${detail.item?.url ?? detail.item?.path} ("${detail.item?.name}", ${detail.item?.kind}, schema ${detail.item?.schema}).`,
    `Latest version: v${detail.latest?.versionNo} (${detail.latest?.state})${detail.live ? `; live: v${detail.live.versionNo}` : "; not live yet"}.`,
  ];
  if (mine?.comments?.length) lines.push(`Approver comments to address: ${mine.comments.join(" | ")}`);
  lines.push("Load the item with get_item (include_fields) if you need its content, then ask me what to do next.");
  return lines.join("\n");
}

// ---------- Housekeeping & static web app ----------
setInterval(() => {
  for (const s of sessions.values()) if (Date.now() - s.lastSeen > config.sessionIdleMs) endSession(s);
  for (const t of tasks.values()) if (Date.now() - t.lastActivity > 2 * 60 * 60 * 1000) { t.close(); tasks.delete(t.id); }
}, 60_000).unref();

if (existsSync(config.webDist)) {
  app.use(express.static(config.webDist));
  app.get(/^(?!\/api\/).*/, (_req, res) => res.sendFile(join(config.webDist, "index.html")));
}

app.listen(config.port, () => {
  console.log(`ProofCMS Studio on http://localhost:${config.port} → ProofCMS at ${config.mcpUrl}`);
});
