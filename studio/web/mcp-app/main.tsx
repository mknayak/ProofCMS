/**
 * ProofCMS's editor as an MCP Apps view (ui://proofcms/editor). The host shows it when Claude calls open_block_editor or
 * open_item_editor; the tool result carries the schema, the current draft data and how to save. The form is Studio's
 * generated editor (schema-form). Save calls edit_blocks or update_draft through the host, as the signed-in author,
 * then tells the model what changed. Nothing is published from here.
 */
import { StrictMode, useEffect, useMemo, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import { SchemaForm, sentenceCase, type SearchFn } from "../src/schema-form/SchemaForm";
import { deepEqual, prune, type JObj, type Problem } from "../src/schema-form/validate";
import { applyHostContext, HostBridge, RpcError } from "./bridge";
import { isLocked, planSave, readView, saveErrors, savedNote, textOf, type EditorView } from "./editorModel";
import "./app.css";

const bridge = new HostBridge();
const newKey = () => (crypto.randomUUID ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(36).slice(2)}`);

type Phase = { kind: "waiting"; label?: string } | { kind: "error"; message: string } | { kind: "ready"; view: EditorView };

function App() {
  const [phase, setPhase] = useState<Phase>({ kind: "waiting" });
  useEffect(() => {
    bridge.handlers = {
      toolInput: (args) => setPhase((p) => p.kind === "ready" ? p : { kind: "waiting", label: typeof args.block_id === "string" ? `block ${args.block_id}` : undefined }),
      toolResult: (r) => { const v = readView(r); setPhase("view" in v ? { kind: "ready", view: v.view } : { kind: "error", message: v.error }); },
      toolCancelled: () => setPhase((p) => p.kind === "ready" ? p : { kind: "error", message: "Opening the editor was cancelled." }),
      hostContext: (ctx) => applyHostContext(ctx),
    };
    bridge.connect({ name: "ProofCMS editor", version: "1.0.0" }).then(applyHostContext).catch(() => { /* hosts without the handshake still send results */ });
    return bridge.autoResize();
  }, []);

  if (phase.kind === "waiting") return <p className="app-wait muted">Opening the ProofCMS editor{phase.label ? ` for ${phase.label}` : ""}…</p>;
  if (phase.kind === "error") return <p className="app-wait error" role="alert">{phase.message}</p>;
  return <Editor key={`${phase.view.item.id}/${phase.view.block?.id ?? ""}/${phase.view.version?.id ?? ""}`} initial={phase.view} />;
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
      bridge.request("ui/update-model-context", { content: [{ type: "text", text: note }] }).catch(() => {});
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
