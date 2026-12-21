import { useEffect, useMemo, useState } from "react";
import { runAction, type ItemDetail } from "./api";
import { editBody, introTarget, PAGE_ACTIONS, pageText, PASSAGE_ACTIONS, textTargets, withIntro, type TextTarget, type WriteActionKey } from "./writing";

/**
 * AI writing: pick the whole page or one passage, pick what to do, read the result, then keep it or not. Keeping saves the draft
 * through the editor's own tools; Undo puts the text back. Nothing reaches visitors until the page is submitted.
 */
type Result = { action: WriteActionKey; text: string; source: string; truncated: boolean };
type Kept = { label: string; undo: () => Promise<void> };

async function post(path: string, body: unknown) {
  const r = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, credentials: "same-origin", body: JSON.stringify(body) });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(j.error ?? `${r.status} ${r.statusText}`);
  return j;
}

export function WritingPanel({ detail, canEdit, selectedBlock, onChanged }: {
  detail: ItemDetail; canEdit: boolean; selectedBlock?: string | null; onChanged: () => void;
}) {
  const item = detail.item;
  const site = item.site;
  const title = (detail.meta?.title as string | undefined) ?? item.name;
  const targets = useMemo(() => textTargets(detail.fields), [detail.fields]);
  const [on, setOn] = useState<string>("page");
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState("");
  const [result, setResult] = useState<Result | null>(null);
  const [kept, setKept] = useState<Kept | null>(null);

  useEffect(() => { setResult(null); setKept(null); setErr(""); setOn("page"); }, [item.id]);
  useEffect(() => {
    const t = selectedBlock ? targets.find((x) => x.blockId === selectedBlock) : null;
    if (t) setOn(t.id);
  }, [selectedBlock]); // eslint-disable-line react-hooks/exhaustive-deps

  const target: TextTarget | null = targets.find((t) => t.id === on) ?? null;
  const readOnly = !canEdit || detail.latest?.state === "in_review";

  const run = async (action: WriteActionKey) => {
    setBusy(true); setErr(""); setResult(null); setKept(null);
    try {
      const text = target ? target.text : pageText(title, targets);
      const r = await post("/api/write", { site, item: item.id, action, text, title });
      setResult({ action, text: r.text, source: r.source, truncated: !!r.truncated });
    } catch (e) { setErr((e as Error).message); } finally { setBusy(false); }
  };

  const saveText = async (t: TextTarget, text: string) => { await post("/api/edit", editBody(site, item.id, t, text)); };
  const saveDetails = async (patch: { title?: string; description?: string }) => {
    const r = await runAction(site, "set_details", { item: item.id, ...patch });
    if (!r.ok) throw new Error(r.error);
  };

  const keep = async () => {
    if (!result) return;
    setBusy(true); setErr("");
    try {
      if (result.action === "title") {
        const before = title;
        await saveDetails({ title: result.text });
        setKept({ label: "the title", undo: () => saveDetails({ title: before }) });
      } else if (result.action === "seo-description") {
        const before = (detail.meta?.description as string | undefined) ?? "";
        await saveDetails({ description: result.text });
        setKept({ label: "the search description", undo: () => saveDetails({ description: before }) });
      } else {
        const t = result.action === "intro" ? introTarget(targets) : target;
        if (!t) throw new Error("There's no text block to put this in. Add a rich text block first.");
        const before = t.text;
        await saveText(t, result.action === "intro" ? withIntro(result.text, before) : result.text);
        setKept({ label: t.label, undo: () => saveText(t, before) });
      }
      setResult(null);
      onChanged();
    } catch (e) { setErr((e as Error).message); } finally { setBusy(false); }
  };

  const undo = async () => {
    if (!kept) return;
    setBusy(true); setErr("");
    try { await kept.undo(); setKept(null); onChanged(); } catch (e) { setErr((e as Error).message); } finally { setBusy(false); }
  };

  // A title and search description belong to pages; shared content gets the introduction only.
  const actions = target ? PASSAGE_ACTIONS : PAGE_ACTIONS.filter(([a]) => item.kind === "page" || a === "intro");
  return (
    <div className="pad writing">
      {readOnly && <p className="note">{canEdit ? "This version is with reviewers. Withdraw it to write." : "Writing needs the author role on this site."}</p>}
      <label className="small">Work on{" "}
        <select value={on} onChange={(e) => { setOn(e.target.value); setResult(null); }} disabled={busy}>
          <option value="page">The whole page</option>
          {targets.map((t) => <option key={t.id} value={t.id}>{t.label}</option>)}
        </select>
      </label>
      {target && <blockquote className="wsource">{target.text.length > 400 ? target.text.slice(0, 400) + "…" : target.text}</blockquote>}
      <div className="wactions">
        {actions.map(([a, label]) => <button key={a} className="btn" disabled={busy || readOnly} onClick={() => void run(a)}>{label}</button>)}
      </div>
      {busy && <p className="muted small">Working…</p>}
      {err && <p className="error small">{err}</p>}
      {result && (
        <section className="wresult">
          <h4>Suggestion <span className="muted small">{result.source === "site" ? "from this site's prompt" : "from Studio's built-in prompt"}</span></h4>
          {result.truncated && <p className="small warn">The AI stopped early, so this may be cut short.</p>}
          <textarea rows={Math.min(16, Math.max(3, result.text.split("\n").length + 1))} value={result.text}
            onChange={(e) => setResult({ ...result, text: e.target.value })} />
          <div className="esave">
            <button className="btn pri" disabled={busy || readOnly || !result.text.trim()} onClick={() => void keep()}>Keep</button>
            <button className="btn ghost" disabled={busy} onClick={() => setResult(null)}>Discard</button>
          </div>
        </section>
      )}
      {kept && (
        <p className="small ok">Kept in {kept.label}. It's in the draft only. <button className="btn ghost sm" disabled={busy} onClick={() => void undo()}>Undo</button></p>
      )}
    </div>
  );
}
