import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StreamableHTTPClientTransport } from "@modelcontextprotocol/sdk/client/streamableHttp.js";
import { config, serverUrl } from "./config.js";
import type { TokenSource } from "./auth.js";

export const STUDIO_AGENT = "proofcms-studio/0.1";

export type ToolInfo = { name: string; readOnly: boolean; description?: string };

export class ProofCmsError extends Error {}

/** A ProofCMS MCP prompt: a prompt template (Studio's starter buttons) or a skill. */
export type PromptInfo = {
  name: string; title: string; body: string; kind: "template" | "skill"; key: string; site: string | null;
  starter: boolean; roles: string[]; placeholders: string[];
};

/**
 * Studio's own MCP connection to ProofCMS, as the signed-in user (fresh OAuth access token on every request). Used for direct calls that must not go
 * through the model (task list, previews, diffs, checks for the side panel), so they cost no tokens.
 */
export class ProofCms {
  private client?: Client;
  private tools?: ToolInfo[];

  constructor(private readonly auth: TokenSource) {}

  private async connect(): Promise<Client> {
    if (this.client) return this.client;
    const client = new Client({ name: "proofcms-studio", version: "0.1.0" });
    const auth = this.auth;
    const transport = new StreamableHTTPClientTransport(new URL(serverUrl(config.mcpUrl)), {
      fetch: async (url, init) => {
        const send = async (force: boolean) => {
          const headers = new Headers(init?.headers);
          headers.set("Authorization", `Bearer ${await auth.token(force)}`);
          headers.set("X-ProofCMS-Agent", STUDIO_AGENT);
          return fetch(url, { ...init, headers });
        };
        const r = await send(false);
        return r.status === 401 ? send(true) : r;
      },
    });
    try {
      await client.connect(transport);
    } catch (e) {
      throw new ProofCmsError(describe(e));
    }
    this.client = client;
    return client;
  }

  async listTools(): Promise<ToolInfo[]> {
    if (this.tools) return this.tools;
    let res;
    try { res = await (await this.connect()).listTools(); } catch (e) { throw new ProofCmsError(describe(e)); }
    this.tools = res.tools.map((t) => ({ name: t.name, readOnly: t.annotations?.readOnlyHint === true, description: t.description }));
    return this.tools;
  }

  /** Lists ProofCMS's MCP prompts (prompt templates and skills); _meta says which is which. */
  async listPrompts(): Promise<PromptInfo[]> {
    let res;
    try { res = await (await this.connect()).listPrompts(); } catch (e) { throw new ProofCmsError(describe(e)); }
    return res.prompts.map((p) => {
      const meta = (p._meta ?? {}) as Record<string, unknown>;
      return {
        name: p.name,
        title: p.title ?? p.name,
        body: p.description ?? "",
        kind: meta["proofcms/kind"] === "skill" ? "skill" : "template",
        key: String(meta["proofcms/key"] ?? p.name),
        site: typeof meta["proofcms/site"] === "string" ? (meta["proofcms/site"] as string) : null,
        starter: meta["proofcms/starter"] === true,
        roles: Array.isArray(meta["proofcms/roles"]) ? (meta["proofcms/roles"] as unknown[]).map(String) : [],
        placeholders: (p.arguments ?? []).map((a) => a.name),
      };
    });
  }

  /** Fills a prompt (template placeholders as arguments) and returns its text. Using a template counts the use. */
  async getPrompt(name: string, args: Record<string, unknown>): Promise<string> {
    const strings = Object.fromEntries(Object.entries(args).filter(([, v]) => v !== undefined && v !== null).map(([k, v]) => [k, String(v)]));
    let res;
    try { res = await (await this.connect()).getPrompt({ name, arguments: strings }); } catch (e) { throw new ProofCmsError(describe(e)); }
    return res.messages.map((m) => (m.content.type === "text" ? m.content.text : "")).join("\n\n");
  }

  /** Calls a tool and parses its JSON reply. ProofCMS errors (with their "Fix:" line) become ProofCmsError. A long call (an import) passes timeoutMs. */
  async call<T = unknown>(name: string, args: Record<string, unknown> = {}, opts?: { timeoutMs?: number }): Promise<T> {
    let res;
    try { res = await (await this.connect()).callTool({ name, arguments: args }, undefined, opts?.timeoutMs ? { timeout: opts.timeoutMs } : undefined); } catch (e) {
      if (e instanceof ProofCmsError) throw e;
      throw new ProofCmsError(describe(e));
    }
    const content = (res.content ?? []) as Array<{ type: string; text?: string }>;
    const text = content.filter((c) => c.type === "text").map((c) => c.text ?? "").join("\n");
    if (res.isError) throw new ProofCmsError(text || `${name} failed`);
    try {
      return JSON.parse(text) as T;
    } catch {
      return text as unknown as T;
    }
  }

  async close() {
    await this.client?.close().catch(() => {});
    this.client = undefined;
  }
}

function describe(e: unknown): string {
  const msg = e instanceof Error ? e.message : String(e);
  const code = (e as { code?: number })?.code;
  if (code === 401 || code === 403 || /401|Unauthorized/i.test(msg)) return "ProofCMS rejected the sign-in (expired or revoked). Sign in again.";
  if (/ECONNREFUSED|fetch failed/i.test(msg)) return `Can't reach ProofCMS at ${config.mcpUrl}. Is ProofCMS.MCP running?`;
  return msg;
}

/** Shapes returned by ProofCMS tools that Studio reads. */
export type WhoAmI = {
  me: { userId: string; email: string; name: string; globalRoles: string[]; sites: Array<{ site: string; name: string; roles: string[]; until?: string | null; edition?: "lite" | "proof" }> };
  tools: string[];
};
