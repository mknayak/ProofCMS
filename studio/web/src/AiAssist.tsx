/**
 * AI writing inside the editor: under each long text field, and beside a page's title and search description. Pick what to do,
 * read the suggestion, change it if you like, then Use it, which puts it in the field. Nothing is saved until you press the form's
 * Save, and nothing reaches visitors until the page is submitted. One model call per suggestion through /api/write, on the Studio
 * key and the author's allowance, using the site's writing-* prompt when the ai-writing package is installed.
 */
import { useState } from "react";
import type { AssistField, AssistRender } from "./schema-form/assist";
import { PASSAGE_ACTIONS, type WriteActionKey } from "./writing";

type Suggestion = { text: string; truncated: boolean; source: string };

async function write(body: { site: string; item: string; action: WriteActionKey; text: string; title: string }): Promise<Suggestion> {
  const r = await fetch("/api/write", { method: "POST", headers: { "Content-Type": "application/json" }, credentials: "same-origin", body: JSON.stringify(body) });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(j.error ?? `${r.status} ${r.statusText}`);
  return { text: String(j.text ?? ""), truncated: !!j.truncated, source: String(j.source ?? "") };
}

type Ctx = { site: string; item: string; title: string };

/** The form's helper for long text fields: Improve, Shorten, Simplify, Expand, Fix spelling and grammar. */
export function aiAssist(ctx: Ctx): AssistRender {
  return (field) => <FieldAi ctx={ctx} field={field} />;
}

function FieldAi({ ctx, field }: { ctx: Ctx; field: AssistField }) {
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState<WriteActionKey | null>(null);
  const [err, setErr] = useState("");
  const [got, setGot] = useState<Suggestion | null>(null);
  const empty = field.value.trim().length < 20;

  const run = async (action: WriteActionKey) => {
    setBusy(action); setErr(""); setGot(null);
    try { setGot(await write({ ...ctx, action, text: field.value })); } catch (e) { setErr((e as Error).message); } finally { setBusy(null); }
  };

  if (!open) return (
    <div className="fai">
      <button type="button" className="fai-open" onClick={() => setOpen(true)} title={`Rewrite ${field.label.toLowerCase()} with AI`}>✦ AI writing</button>
    </div>
  );
  return (
    <div className="fai on" role="group" aria-label={`AI writing for ${field.label}`}>
      <div className="fai-acts">
        {PASSAGE_ACTIONS.map(([a, label]) => (
          <button key={a} type="button" className="chip" disabled={!!busy || empty} onClick={() => void run(a)}>{busy === a ? "Writing…" : label}</button>
        ))}
        <button type="button" className="linkish small" onClick={() => { setOpen(false); setGot(null); setErr(""); }}>Close</button>
      </div>
      {empty && <p className="small muted">Write a sentence or two first, then AI can work on it.</p>}
      {err && <p className="error small" role="alert">{err}</p>}
      {got && (
        <div className="fai-result">
          {got.truncated && <p className="small warn">The AI stopped early, so this may be cut short.</p>}
          <textarea aria-label="Suggestion" rows={Math.min(14, Math.max(3, got.text.split("\n").length + 1))} value={got.text} onChange={(e) => setGot({ ...got, text: e.target.value })} />
          <div className="fai-acts">
            <button type="button" className="btn pri sm" disabled={!got.text.trim()} onClick={() => { field.apply(got.text); setGot(null); setOpen(false); }}>Use it</button>
            <button type="button" className="btn ghost sm" onClick={() => setGot(null)}>Discard</button>
            <span className="small muted">Use it puts this in the field; Save keeps it in the draft.</span>
          </div>
        </div>
      )}
    </div>
  );
}

/** One button for a page's title or search description, written from the whole page. */
export function SuggestButton({ ctx, action, label, pageText, onUse }: {
  ctx: Ctx; action: "title" | "seo-description"; label: string; pageText: string; onUse: (text: string) => void;
}) {
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState("");
  const [got, setGot] = useState<Suggestion | null>(null);
  const run = async () => {
    setBusy(true); setErr(""); setGot(null);
    try { setGot(await write({ ...ctx, action, text: pageText })); } catch (e) { setErr((e as Error).message); } finally { setBusy(false); }
  };
  return (
    <span className="fai inline">
      <button type="button" className="fai-open" disabled={busy || !pageText.trim()} onClick={() => void run()}>{busy ? "Writing…" : `✦ ${label}`}</button>
      {err && <span className="error small" role="alert"> {err}</span>}
      {got && (
        <span className="fai-result">
          <textarea aria-label="Suggestion" rows={2} value={got.text} onChange={(e) => setGot({ ...got, text: e.target.value })} />
          <span className="fai-acts">
            <button type="button" className="btn pri sm" disabled={!got.text.trim()} onClick={() => { onUse(got.text.trim()); setGot(null); }}>Use it</button>
            <button type="button" className="btn ghost sm" onClick={() => setGot(null)}>Discard</button>
          </span>
        </span>
      )}
    </span>
  );
}
