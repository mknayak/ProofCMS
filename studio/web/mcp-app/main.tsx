/**
 * ProofCMS's screens as an MCP Apps view (ui://proofcms/editor). The host shows it when Claude calls one of the open_* tools,
 * and the tool's result says which screen: the content tree (open_content_tree), a page with its blocks and Publish (open_page),
 * the new page form (open_content_tree with new_page_under), or the form editor for one block or item (open_block_editor, open_item_editor). From there
 * the author moves between screens inside the app. Every save, create and submit is one ProofCMS tool called through the host as
 * the signed-in author (studioFetch.ts answers Studio's /api calls that way), then the model gets a one-line note of what changed.
 * Publish submits for review; the site's review and approval rules decide what goes live.
 */
import { StrictMode, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import { SchemaForm, sentenceCase, type SearchFn } from "../src/schema-form/SchemaForm";
import { deepEqual, prune, type JObj, type Problem } from "../src/schema-form/validate";
import { readScreen, screenKey, type Access, type Screen } from "./appModel";
import { applyHostContext, HostBridge, RpcError } from "./bridge";
import { isLocked, planSave, saveErrors, savedNote, textOf, type EditorView } from "./editorModel";
import { NewPageScreen, PageScreen, TreeScreen, type Nav } from "./screens";
import { installStudioFetch } from "./studioFetch";
import "./app.css";

const bridge = new HostBridge();
installStudioFetch((name, args) => bridge.callTool(name, args));
const newKey = () => (crypto.randomUUID ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(36).slice(2)}`);
const tellModel = (text: string) => { bridge.request("ui/update-model-context", { content: [{ type: "text", text }] }).catch(() => {}); };

type Phase = { kind: "waiting"; label?: string } | { kind: "error"; message: string } | { kind: "ready"; stack: Screen[] };

function waitingLabel(args: Record<string, unknown>): string | undefined {
  if (typeof args.block_id === "string") return `block ${args.block_id}`;
  if (typeof args.item === "string") return args.item;
  if (typeof args.parent === "string") return `a new page under ${args.parent}`;
  return undefined;
}

function App() {
  const [phase, setPhase] = useState<Phase>({ kind: "waiting" });
  const [busy, setBusy] = useState("");
  useEffect(() => {
    bridge.handlers = {
      toolInput: (args) => setPhase((p) => p.kind === "ready" ? p : { kind: "waiting", label: waitingLabel(args) }),
      toolResult: (r) => { const v = readScreen(r); setPhase("screen" in v ? { kind: "ready", stack: [v.screen] } : { kind: "error", message: v.error }); },
      toolCancelled: () => setPhase((p) => p.kind === "ready" ? p : { kind: "error", message: "Opening ProofCMS was cancelled." }),
      hostContext: (ctx) => applyHostContext(ctx),
    };
    bridge.connect({ name: "ProofCMS", version: "1.1.0" }).then(applyHostContext).catch(() => { /* hosts without the handshake still send results */ });
    return bridge.autoResize();
  }, []);

  const push = useCallback((s: Screen) => setPhase((p) => p.kind === "ready" ? { kind: "ready", stack: [...p.stack, s] } : { kind: "ready", stack: [s] }), []);
  const replace = useCallback((s: Screen) => setPhase((p) => p.kind === "ready" ? { kind: "ready", stack: [...p.stack.slice(0, -1), s] } : { kind: "ready", stack: [s] }), []);
  const back = useCallback(() => setPhase((p) => p.kind === "ready" && p.stack.length > 1 ? { kind: "ready", stack: p.stack.slice(0, -1) } : p), []);

  /** Opens a screen through its own ProofCMS tool (the item editor, another site's tree), as when Claude calls it. */
  const openTool = useCallback(async (tool: string, args: Record<string, unknown>, how: "push" | "replace" = "push") => {
    setBusy("Opening…");
    try {
      const v = readScreen(await bridge.callTool(tool, args));
      if ("screen" in v) (how === "push" ? push : replace)(v.screen); else setBusy(v.error);
      if ("screen" in v) setBusy("");
    } catch (e) { setBusy(e instanceof Error ? e.message : String(e)); }
  }, [push, replace]);

  const depth = phase.kind === "ready" ? phase.stack.length : 0;
  const nav = useMemo<Nav>(() => ({
    openPage: (site, item, can, title) => push({ kind: "page", site, item, can, title }),
    newPage: (site, parent, can) => push({ kind: "new_page", site, parent, can }),
    openItem: (site, item) => void openTool("open_item_editor", { item, site }),
    openTool: (tool, args) => void openTool(tool, args, "replace"),
    showPage: (site, item, can: Access, title) => replace({ kind: "page", site, item, can, title }),
    back: depth > 1 ? back : undefined,
    tellModel,
    openLink: (url) => { bridge.request("ui/open-link", { url }).catch(() => {}); },
    ask: (text) => { bridge.request("ui/message", { role: "user", content: [{ type: "text", text }] }).catch(() => {}); },
  }), [push, replace, back, openTool, depth]);

  if (phase.kind === "waiting") return <p className="app-wait muted">Opening ProofCMS{phase.label ? ` for ${phase.label}` : ""}…</p>;
  if (phase.kind === "error") return <p className="app-wait error" role="alert">{phase.message}</p>;
  const screen = phase.stack[phase.stack.length - 1];
  return (
    <>
      {(depth > 1 || busy) && (
        <nav className="app-nav">
          {depth > 1 && <button className="btn ghost sm" onClick={back}>← Back</button>}
          {busy && <span className={busy === "Opening…" ? "muted small" : "error small"} role="status">{busy}</span>}
        </nav>
      )}
      <ScreenView key={screenKey(screen)} screen={screen} nav={nav} />
    </>
  );
}

function ScreenView({ screen, nav }: { screen: Screen; nav: Nav }) {
  switch (screen.kind) {
    case "editor": return <Editor initial={screen.view} />;
    case "tree": return <TreeScreen view={screen.view} nav={nav} />;
    case "page": return <PageScreen site={screen.site} item={screen.item} can={screen.can} nav={nav} />;
    case "new_page": return <NewPageScreen site={screen.site} parent={screen.parent} can={screen.can} nav={nav} />;
  }
}

function Editor({ initial }: { initial: EditorView }) {
  const [view, setView] = useState(initial);
  const [value, setValue] = useState<JObj>(initial.data);
  const [variant, setVariant] = useState(initial.block?.variant ?? "");
  const [problems, setProblems] = useState<Problem[]>([]);
  const [variantErrors, setVariantErrors] = useState<string[]>([]);
  const [status, setStatus] = useState<{ busy?: boolean; ok?: string; err?: string }>({});
  const key = useRef(newKey());
  const locked = isLocked(view);
  const search = useMemo<SearchFn>(() => async (query, { site, kind, schema }) => {
    const r = await bridge.callTool("search_content", { query, site, kind, schema, take: 20 });
    if (r.isError) throw new Error(textOf(r).split("\n")[0] || "Search failed.");
    const hits = r.structuredContent ?? JSON.parse(textOf(r) || "[]");
    return Array.isArray(hits) ? hits : (hits as any)?.result ?? [];
  }, []);

  const dirty = !deepEqual(prune(view.schema, value), prune(view.schema, view.data)) || variant !== (view.block?.variant ?? "");
  const edited = () => { setStatus({}); key.current = newKey(); };

  const onSave = async () => {
    const plan = planSave(view, { value, variant }, key.current);
    if (plan.kind === "invalid") {
      setProblems(plan.problems); setVariantErrors(plan.variantErrors);
      const n = plan.problems.length + plan.variantErrors.length;
      setStatus({ err: `Fix ${n === 1 ? "the field" : `${n} fields`} marked below first.` });
      return;
    }
    setProblems([]); setVariantErrors([]);
    if (plan.kind === "unchanged") { setStatus({ ok: "No changes to save." }); return; }
    setStatus({ busy: true });
    try {
      const r = await bridge.callTool(plan.tool, plan.args);
      if (r.isError) {
        const e = saveErrors(view, textOf(r));
        setProblems(e.problems); setVariantErrors(e.variantErrors); setStatus({ err: e.status });
        return;
      }
      const note = savedNote(view, plan);
      setView({ ...view, data: plan.saved.value, block: view.block ? { ...view.block, variant: plan.saved.variant || null } : view.block });
      setValue(plan.saved.value);
      key.current = newKey();
      setStatus({ ok: "Saved to the draft." });
      tellModel(note);
    } catch (e) {
      const msg = e instanceof RpcError || e instanceof Error ? e.message : String(e);
      const m = saveErrors(view, msg);
      setProblems(m.problems); setVariantErrors(m.variantErrors); setStatus({ err: m.status });
    }
  };

  const onUndo = () => { setValue(view.data); setVariant(view.block?.variant ?? ""); setProblems([]); setVariantErrors([]); setStatus({}); };
  const where = view.item.url ?? view.item.path;
  const variants = view.variants;
  const shown = variant || variants[0];

  return (
    <main className="app">
      <header className="app-head">
        <div className="grow">
          <div className="app-title">{view.block ? <>{sentenceCase(view.block.type)} <span className="muted">block {view.block.id}</span></> : view.item.name}</div>
          <div className="meta">{where}{view.block ? ` · zone ${view.block.zone}` : view.item.schema ? ` · ${view.item.schema}` : ""}{view.version ? ` · v${view.version.versionNo} ${view.version.state.replace(/_/g, " ")}` : ""}</div>
        </div>
      </header>
      {locked && <p className="app-note">This version is with reviewers, so it can't be edited. Withdraw it to draft first, then open the editor again.</p>}
      {view.version && view.version.state !== "draft" && !locked && <p className="app-note">Saving starts a new draft. The live page doesn't change until the draft is approved and published.</p>}
      {variants.length > 0 && (
        <div className={`ffield ${variantErrors.length ? "invalid" : ""}`}>
          <div className="flabel">Look</div>
          <div className="seg sm" role="radiogroup" aria-label="Look">
            {variants.map((v) => (
              <button key={v} type="button" role="radio" aria-checked={shown === v} className={shown === v ? "on" : ""} disabled={locked}
                onClick={() => { setVariant(v === variants[0] && !view.block?.variant ? "" : v); edited(); }}>{v.charAt(0).toUpperCase() + v.slice(1)}</button>
            ))}
          </div>
          {variantErrors.map((m, i) => <div key={i} className="ferr">{m.charAt(0).toUpperCase() + m.slice(1)}</div>)}
        </div>
      )}
      <SchemaForm schema={view.schema} value={value} onChange={(v) => { setValue(v); edited(); }} site={view.site} errors={problems} search={search}
        hide={view.editor === "item" ? ["zones"] : []} readOnly={locked} />
      {!locked && (
        <div className="esave">
          <button className="btn pri" disabled={!dirty || status.busy} onClick={onSave}>{status.busy ? "Saving…" : "Save"}</button>
          <button className="btn ghost" disabled={!dirty || status.busy} onClick={onUndo}>Undo changes</button>
          {status.ok && <span className="ok small" role="status">{status.ok}</span>}
          {status.err && <span className="error small" role="alert">{status.err}</span>}
        </div>
      )}
    </main>
  );
}

createRoot(document.getElementById("root")!).render(<StrictMode><App /></StrictMode>);
