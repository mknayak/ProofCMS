/**
 * A small MCP Apps view bridge (SEP-1865, io.modelcontextprotocol/ui): JSON-RPC 2.0 over postMessage with the host that
 * shows this view in an iframe. It covers what the ProofCMS editor uses: the ui/initialize handshake, the tool input and
 * result notifications, host context (theme, CSS variables), tools/call, ui/update-model-context, size changes and teardown.
 */
export const PROTOCOL_VERSION = "2026-01-26";

export type HostContext = {
  theme?: "light" | "dark";
  styles?: { variables?: Record<string, string | undefined>; css?: { fonts?: string } };
  displayMode?: string;
  [key: string]: unknown;
};
export type ToolResult = { content?: Array<{ type: string; text?: string }>; structuredContent?: unknown; isError?: boolean; [key: string]: unknown };

type Handlers = {
  toolInput?: (args: Record<string, unknown>) => void;
  toolResult?: (result: ToolResult) => void;
  toolCancelled?: (reason?: string) => void;
  hostContext?: (ctx: HostContext) => void;
  teardown?: () => void;
};

export class RpcError extends Error {
  constructor(public code: number, message: string, public data?: unknown) { super(message); }
}

export class HostBridge {
  private next = 1;
  private pending = new Map<number | string, { resolve: (v: any) => void; reject: (e: Error) => void }>();
  handlers: Handlers = {};

  constructor(private host: Window = window.parent) {
    window.addEventListener("message", this.onMessage);
  }

  /** ui/initialize, then ui/notifications/initialized. Returns the host's context. */
  async connect(appInfo: { name: string; version: string }): Promise<HostContext> {
    const r = await this.request("ui/initialize", { appInfo, appCapabilities: {}, protocolVersion: PROTOCOL_VERSION });
    this.notify("ui/notifications/initialized", {});
    return (r?.hostContext ?? {}) as HostContext;
  }

  request(method: string, params: unknown): Promise<any> {
    const id = this.next++;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.post({ jsonrpc: "2.0", id, method, params });
    });
  }

  notify(method: string, params: unknown) { this.post({ jsonrpc: "2.0", method, params }); }

  callTool(name: string, args: Record<string, unknown>): Promise<ToolResult> { return this.request("tools/call", { name, arguments: args }); }

  /** Sends the view's height (and width) to the host whenever the page changes size. */
  autoResize(el: HTMLElement = document.documentElement) {
    let last = "";
    let frame = 0;
    const send = () => {
      frame = 0;
      const size = { width: Math.ceil(el.scrollWidth), height: Math.ceil(el.scrollHeight) };
      const key = `${size.width}x${size.height}`;
      if (key !== last) { last = key; this.notify("ui/notifications/size-changed", size); }
    };
    const ro = new ResizeObserver(() => { if (!frame) frame = requestAnimationFrame(send); });
    ro.observe(el);
    if (document.body) ro.observe(document.body);
    send();
    return () => ro.disconnect();
  }

  private post(msg: unknown) { this.host.postMessage(msg, "*"); }

  private onMessage = (ev: MessageEvent) => {
    if (ev.source !== this.host) return;
    const m = ev.data;
    if (!m || typeof m !== "object" || m.jsonrpc !== "2.0") return;
    if ("id" in m && m.id != null && !("method" in m)) {
      const p = this.pending.get(m.id);
      if (!p) return;
      this.pending.delete(m.id);
      if (m.error) p.reject(new RpcError(m.error.code, m.error.message ?? "Request failed.", m.error.data));
      else p.resolve(m.result);
      return;
    }
    if (typeof m.method !== "string") return;
    if ("id" in m && m.id != null) { this.answer(m.id, m.method); return; }
    const params = m.params ?? {};
    switch (m.method) {
      case "ui/notifications/tool-input": this.handlers.toolInput?.(params.arguments ?? {}); break;
      case "ui/notifications/tool-result": this.handlers.toolResult?.(params as ToolResult); break;
      case "ui/notifications/tool-cancelled": this.handlers.toolCancelled?.(params.reason); break;
      case "ui/notifications/host-context-changed": this.handlers.hostContext?.(params as HostContext); break;
    }
  };

  /** Requests from the host: teardown and ping get {}; anything else is not supported. */
  private answer(id: number | string, method: string) {
    if (method === "ui/resource-teardown") { this.handlers.teardown?.(); this.post({ jsonrpc: "2.0", id, result: {} }); return; }
    if (method === "ping") { this.post({ jsonrpc: "2.0", id, result: {} }); return; }
    this.post({ jsonrpc: "2.0", id, error: { code: -32601, message: `Method not found: ${method}` } });
  }
}

/** Puts the host's theme and CSS variables on the page. Unknown variables are ignored by the stylesheet's fallbacks. */
export function applyHostContext(ctx: HostContext, root: HTMLElement = document.documentElement) {
  if (ctx.theme) { root.dataset.theme = ctx.theme; root.style.colorScheme = ctx.theme; }
  for (const [k, v] of Object.entries(ctx.styles?.variables ?? {})) if (k.startsWith("--") && typeof v === "string") root.style.setProperty(k, v);
  const fonts = ctx.styles?.css?.fonts;
  if (typeof fonts === "string" && fonts && !document.getElementById("host-fonts")) {
    const style = document.createElement("style");
    style.id = "host-fonts";
    style.textContent = fonts;
    document.head.appendChild(style);
  }
}
