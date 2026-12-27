import { useCallback, useEffect, useRef, useState } from "react";
import { api, type ItemDetail } from "./api";
import { answersCsv, MAX_UPLOAD, toBase64, type FormEntry, type Submission } from "./libraryHelpers";

// ------------------------------------------------------------------------------------------------------------------
// Media: every image and file with a thumbnail, where it's used and whether its alt text is written, with Upload (a draft until approved).
// Forms: every form and how many answers came in; Approvers and Admins can read the answers and download them as CSV.
// ------------------------------------------------------------------------------------------------------------------

type Media = { itemId: string; path: string; name: string; schema: string; state: string; alt?: string | null; altMissing: boolean; url?: string | null;
  /** A link Studio can show the file from: the public URL, or a short-lived signed link to the uploaded original. */
  previewUrl?: string | null;
  width?: number | null; height?: number | null; usedOnCount: number; usedOn: string[] };

const isImageFile = (m: { schema?: string; url?: string | null; previewUrl?: string | null; width?: number | null }) =>
  m.schema?.toLowerCase() === "image" || !!m.width || /\.(jpe?g|png|gif|webp|avif)(\?|$)/i.test(m.previewUrl ?? m.url ?? "");

/** A small picture of an image, or a file mark for anything else. */
function Thumb({ m, size = 56 }: { m: Media; size?: number }) {
  const [broken, setBroken] = useState(false);
  const src = m.previewUrl ?? m.url;
  if (!src || broken || !isImageFile(m)) return <span className="mthumb file" style={{ width: size, height: size }} aria-hidden>{/\.pdf/i.test(m.path + (src ?? "")) ? "PDF" : "File"}</span>;
  return <img className="mthumb" src={src} alt="" loading="lazy" width={size} height={size} onError={() => setBroken(true)} />;
}

export function MediaScreen({ site, onOpen }: { site: string; onOpen: (id: string, name: string) => void }) {
  const [v, setV] = useState<{ media: Media[]; summary: string } | null>(null);
  const [err, setErr] = useState("");
  const [up, setUp] = useState<{ file: File | null; alt: string; name: string }>({ file: null, alt: "", name: "" });
  const [busy, setBusy] = useState(false);
  const [msg, setMsg] = useState("");
  const [showUpload, setShowUpload] = useState(false);
  const load = useCallback(() => { api<{ media: Media[]; summary: string }>(`/api/media?site=${encodeURIComponent(site)}`).then(setV).catch((e) => setErr((e as Error).message)); }, [site]);
  useEffect(load, [load]);

  const upload = async () => {
    if (!up.file) return;
    if (up.file.size > MAX_UPLOAD) { setMsg("That file is over 10 MB."); return; }
    setBusy(true); setMsg("");
    try {
      const content = toBase64(new Uint8Array(await up.file.arrayBuffer()));
      const r = await api<{ summary: string; data: { itemId: string; name: string } }>("/api/media/upload",
        { method: "POST", body: { site, fileName: up.file.name, content, alt: up.alt, name: up.name } });
      setMsg(`${r.summary} It goes live once a page that uses it, or the image itself, is approved.`);
      setUp({ file: null, alt: "", name: "" });
      setShowUpload(false);
      load();
    } catch (e) { setMsg((e as Error).message); }
    setBusy(false);
  };

  return (
    <div className="home library">
      <div className="home-head"><h2 className="grow">Media</h2>
        <button className="btn pri" aria-expanded={showUpload} onClick={() => setShowUpload(!showUpload)}>{showUpload ? "Close" : "Upload"}</button></div>
      <div className="scrolly home-body">
        <p className="muted">Images and files. The review checks alt text on every page that uses them.</p>
        {showUpload && (
          <form className="invite upload" onSubmit={(e) => { e.preventDefault(); void upload(); }}>
            <b>Upload</b>
            <input aria-label="File" type="file" accept="image/jpeg,image/png,image/gif,image/webp,image/avif,application/pdf"
              onChange={(e) => setUp({ ...up, file: e.target.files?.[0] ?? null })} />
            <input aria-label="Alt text" placeholder="Alt text: what the image shows" value={up.alt} onChange={(e) => setUp({ ...up, alt: e.target.value })} />
            <input aria-label="Name" placeholder="Name (optional)" value={up.name} onChange={(e) => setUp({ ...up, name: e.target.value })} />
            <button className="btn pri" type="submit" disabled={busy || !up.file}>{busy ? "Uploading…" : "Upload"}</button>
            <span className="small muted">Images need alt text. A new file is a draft until it's approved.</span>
          </form>
        )}
        {msg && <p className="small" role="status">{msg}</p>}
        {err && <p className="error">{err}</p>}
        {v && <p>{v.summary}</p>}
        {!v && !err && <p className="muted">Loading…</p>}
        {v && (
          <table className="ac-table">
            <thead><tr><th aria-label="Picture" /><th>File</th><th>Used on</th><th>Alt text</th><th /></tr></thead>
            <tbody>
              {v.media.map((m) => (
                <tr key={m.itemId}>
                  <td className="mthumb-cell"><button className="linkish" aria-label={`Open ${m.name}`} onClick={() => onOpen(m.itemId, m.name)}><Thumb m={m} /></button></td>
                  <td><b>{m.name}</b><small>{m.path}{m.width && m.height ? ` · ${m.width}×${m.height}` : ""}{m.state !== "live" ? ` · ${m.state.replace(/_/g, " ")}` : ""}</small></td>
                  <td>{m.usedOnCount === 0 ? <span className="muted">Not used on a live page</span> : <>{m.usedOn.join(", ")}{m.usedOnCount > m.usedOn.length ? ` and ${m.usedOnCount - m.usedOn.length} more` : ""}</>}</td>
                  <td>{m.altMissing ? <span className="pill warn">Missing</span> : m.alt ? <span title={m.alt}>{m.alt.length > 60 ? m.alt.slice(0, 60) + "…" : m.alt}</span> : <span className="muted">Not an image</span>}</td>
                  <td><button className="btn ghost sm" onClick={() => onOpen(m.itemId, m.name)}>Open</button></td>
                </tr>
              ))}
              {v.media.length === 0 && <tr><td colSpan={5} className="muted">No images or files yet. Use Upload to add one.</td></tr>}
            </tbody>
          </table>
        )}
      </div>
    </div>
  );
}

/**
 * The top of an opened image or file: the picture itself, its size, and Replace, which uploads a new file into this item's draft
 * (upload_media with item). The address, width and height below are set by the file, so the form shows them without letting them change.
 */
export function MediaFile({ detail, canEdit, onChanged }: { detail: ItemDetail; canEdit: boolean; onChanged: () => void }) {
  const item = detail.item;
  const fields = (detail.fields ?? {}) as Record<string, any>;
  const [entry, setEntry] = useState<Media | null | undefined>(undefined);
  const [file, setFile] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [msg, setMsg] = useState<{ ok?: string; err?: string }>({});
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => {
    let live = true;
    api<{ media: Media[] }>(`/api/media?site=${encodeURIComponent(item.site)}`)
      .then((v) => { if (live) setEntry(v.media.find((m) => m.itemId === item.id) ?? null); }, () => { if (live) setEntry(null); });
    return () => { live = false; };
  }, [item.site, item.id, detail.latest?.id]);

  const m: Media = entry ?? { itemId: item.id, path: item.path, name: item.name, schema: item.schema ?? "", state: "", altMissing: false, usedOnCount: 0, usedOn: [],
    url: typeof fields.url === "string" && /^https:\/\//.test(fields.url) ? fields.url : null, width: fields.width ?? null, height: fields.height ?? null };
  const src = m.previewUrl ?? m.url;
  const readOnly = !canEdit || detail.latest?.state === "in_review";

  const replace = async () => {
    if (!file) return;
    if (file.size > MAX_UPLOAD) { setMsg({ err: "That file is over 10 MB." }); return; }
    setBusy(true); setMsg({});
    try {
      const content = toBase64(new Uint8Array(await file.arrayBuffer()));
      await api("/api/media/upload", { method: "POST", body: { site: item.site, fileName: file.name, content, item: item.id } });
      setMsg({ ok: "Replaced in the draft. Pages that use it show the new file once it's approved." });
      setFile(null); if (input.current) input.current.value = "";
      onChanged();
    } catch (e) { setMsg({ err: (e as Error).message }); }
    setBusy(false);
  };

  return (
    <section className="mfile">
      <div className="mfile-pic">
        {src && isImageFile(m) ? <a href={src} target="_blank" rel="noreferrer" title="Open the full size"><img src={src} alt={typeof fields.alt === "string" ? fields.alt : ""} /></a>
          : src ? <a className="btn ghost" href={src} target="_blank" rel="noreferrer">Open the file ↗</a>
          : <p className="note">{entry === undefined ? "Loading the picture…" : "No picture to show."}</p>}
      </div>
      <p className="small muted">{[m.width && m.height ? `${m.width} × ${m.height} px` : "", m.usedOnCount ? `Used on ${m.usedOn.join(", ")}${m.usedOnCount > m.usedOn.length ? ` and ${m.usedOnCount - m.usedOn.length} more` : ""}` : "Not used on a live page yet"].filter(Boolean).join(" · ")}</p>
      {!readOnly && (
        <div className="mfile-replace">
          <input ref={input} aria-label="New file" type="file" accept="image/jpeg,image/png,image/gif,image/webp,image/avif,application/pdf"
            onChange={(e) => { setFile(e.target.files?.[0] ?? null); setMsg({}); }} />
          <button className="btn ghost sm" disabled={!file || busy} onClick={() => void replace()}>{busy ? "Uploading…" : "Replace file"}</button>
        </div>
      )}
      {msg.ok && <p className="ok small" role="status">{msg.ok}</p>}
      {msg.err && <p className="error small" role="alert">{msg.err}</p>}
    </section>
  );
}

export function FormsScreen({ site, onOpen, onAsk }: { site: string; onOpen: (id: string, name: string) => void; onAsk?: (text: string) => void }) {
  const [v, setV] = useState<{ forms: FormEntry[]; canReadEntries: boolean; summary: string } | null>(null);
  const [err, setErr] = useState("");
  const [open, setOpen] = useState<FormEntry | null>(null);
  const [rows, setRows] = useState<Submission[] | null>(null);
  useEffect(() => { setV(null); api(`/api/forms?site=${encodeURIComponent(site)}`).then(setV).catch((e) => setErr((e as Error).message)); }, [site]);
  const show = async (f: FormEntry) => {
    setOpen(f); setRows(null);
    const q = new URLSearchParams({ site, form: f.itemId, ...(f.blockId ? { block: f.blockId } : {}) });
    try { setRows(await api<Submission[]>(`/api/form-entries?${q}`)); } catch (e) { setErr((e as Error).message); }
  };
  const download = () => {
    if (!rows || !open) return;
    const url = URL.createObjectURL(new Blob([answersCsv(rows)], { type: "text/csv" }));
    const a = Object.assign(document.createElement("a"), { href: url, download: `${open.title.replace(/[^A-Za-z0-9]+/g, "-").toLowerCase() || "form"}-answers.csv` });
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  };

  return (
    <div className="home library">
      <div className="home-head"><h2 className="grow">Forms</h2>
        {onAsk && v?.canReadEntries && <button className="btn ghost" onClick={() => onAsk("Summarise this week's form answers on this site: what people ask for most, anything that needs a reply, and anything that points to a problem on a page.")}>Summarise this week's answers</button>}
      </div>
      <div className="scrolly home-body">
        <p className="muted">What readers send you. Answers are personal data: only Approvers and Admins read them, and every read is in the audit log.</p>
        {err && <p className="error">{err}</p>}
        {v && <p>{v.summary}</p>}
        {!v && !err && <p className="muted">Loading…</p>}
        {v && (
          <table className="ac-table">
            <thead><tr><th>Form</th><th className="num">Last 7 days</th><th>State</th><th /></tr></thead>
            <tbody>
              {v.forms.map((f) => (
                <tr key={f.itemId + (f.blockId ?? "")}>
                  <td><b>{f.title}</b><small>{f.where} · {f.path}</small></td>
                  <td className="num">{f.thisWeek == null ? "–" : `${f.thisWeek} of ${f.total}`}</td>
                  <td>{f.live ? <span className="pill ok">Live</span> : <span className="pill">Not live</span>}</td>
                  <td>{v.canReadEntries && <button className="btn ghost sm" onClick={() => show(f)}>Answers</button>}
                    <button className="btn ghost sm" onClick={() => onOpen(f.itemId, f.title)}>Open</button></td>
                </tr>
              ))}
              {v.forms.length === 0 && <tr><td colSpan={4} className="muted">No forms yet. Add a Form block to a page, or make a shared Form.</td></tr>}
            </tbody>
          </table>
        )}
        {open && (
          <section className="proof-sec">
            <h3>{open.title}: answers</h3>
            {!rows ? <p className="muted">Loading…</p> : rows.length === 0 ? <p className="muted">No answers yet.</p> : (
              <>
                <button className="btn ghost sm" onClick={download}>Download as CSV</button>
                <table className="ac-table compact">
                  <thead><tr><th>Sent</th>{Object.keys(rows[0].answers).map((k) => <th key={k}>{k}</th>)}</tr></thead>
                  <tbody>{rows.slice(0, 100).map((r) => (
                    <tr key={r.id}><td>{new Date(r.createdAt).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })}</td>
                      {Object.keys(rows[0].answers).map((k) => <td key={k}>{String(r.answers[k] ?? "")}</td>)}</tr>
                  ))}</tbody>
                </table>
                {rows.length > 100 && <p className="small muted">Showing the newest 100 of {rows.length}. The CSV has them all.</p>}
              </>
            )}
          </section>
        )}
      </div>
    </div>
  );
}
