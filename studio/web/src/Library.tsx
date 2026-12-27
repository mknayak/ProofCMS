import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { api, runAction, type ItemDetail, type TreeNode } from "./api";
import {
  answersCsv, childFolderPath, flattenFolders, folderArg, folderTree, MAX_UPLOAD, parentOf, toBase64, typeRoot, within,
  type Folder, type FormEntry, type Submission,
} from "./libraryHelpers";

// ------------------------------------------------------------------------------------------------------------------
// Media: every image and file with a thumbnail, where it's used and whether its alt text is written, with Upload (a draft until approved).
// Forms: every form and how many answers came in; Approvers and Admins can read the answers and download them as CSV.
// Both have folders on the left: shared items and media sit in folders under /data/{type}/ (pages use them by id, so moving
// one changes nothing on a page). A new folder is saved by the first file uploaded or moved into it.
// ------------------------------------------------------------------------------------------------------------------

/** The folders the server has under each type folder (empty ones too), plus folders made here and not saved yet. */
function useFolders(site: string, roots: string[]) {
  const key = roots.join("|");
  const [saved, setSaved] = useState<{ path: string; name: string }[]>([]);
  const storeKey = `studio.folders.${site}`;
  const [pending, setPending] = useState<string[]>(() => { try { return JSON.parse(localStorage.getItem(storeKey) ?? "[]"); } catch { return []; } });
  const reload = useCallback(() => {
    const walk = (n: TreeNode | null, out: { path: string; name: string }[]) => {
      if (!n) return;
      if (n.item.kind === "folder") out.push({ path: n.item.path, name: n.item.name });
      (n.children ?? []).forEach((c) => walk(c, out));
    };
    Promise.all(key.split("|").filter(Boolean).map((r) =>
      api<TreeNode>(`/api/tree?site=${encodeURIComponent(site)}&path=${encodeURIComponent(r)}&depth=4`).catch(() => null)))
      .then((trees) => { const out: { path: string; name: string }[] = []; trees.forEach((t) => walk(t, out)); setSaved(out); });
  }, [site, key]);
  useEffect(reload, [reload]);
  // A folder made here stays listed until the server has it (once something is filed in it).
  const unsaved = pending.filter((p) => !saved.some((f) => f.path === p));
  const add = (path: string) => {
    const next = [...pending.filter((p) => p !== path), path];
    setPending(next);
    try { localStorage.setItem(storeKey, JSON.stringify(next)); } catch { /* private mode */ }
  };
  return { folders: [...saved, ...unsaved.map((path) => ({ path, name: "" }))], unsaved, add, reload };
}

/** One folder and the folders inside it, indented; a drop on it moves the dragged item there. */
function FolderRows({ f, depth, selected, unsaved, onSelect, onDrop }: {
  f: Folder; depth: number; selected: string | null; unsaved: string[]; onSelect: (path: string) => void; onDrop?: (folder: string, item: string) => void;
}) {
  const [over, setOver] = useState(false);
  return (
    <>
      <button className={`frow ${selected === f.path ? "on" : ""} ${over ? "over" : ""}`} style={{ paddingLeft: 10 + depth * 14 }} aria-current={selected === f.path ? "true" : undefined}
        onClick={() => onSelect(f.path)}
        onDragOver={onDrop ? (e) => { e.preventDefault(); setOver(true); } : undefined}
        onDragLeave={() => setOver(false)}
        onDrop={onDrop ? (e) => { e.preventDefault(); setOver(false); const id = e.dataTransfer.getData("text/x-proofcms-item"); if (id) onDrop(f.path, id); } : undefined}>
        <span className="ficon" aria-hidden>{depth === 0 ? "▤" : "▸"}</span>
        <span className="fname">{f.name}</span>
        <span className="fcount">{unsaved.includes(f.path) ? "new" : f.count}</span>
      </button>
      {f.children.map((c) => <FolderRows key={c.path} f={c} depth={depth + 1} selected={selected} unsaved={unsaved} onSelect={onSelect} onDrop={onDrop} />)}
    </>
  );
}

/**
 * The folder list on the left of Media and Forms: "All", then each type's folders. On a narrow screen it's a drop-down instead.
 * New folder makes one inside the selected folder (or the first type's folder).
 */
function FolderNav({ allLabel, allCount, trees, selected, unsaved, onSelect, onNew, onDrop }: {
  allLabel: string; allCount: number; trees: Folder[]; selected: string | null; unsaved: string[];
  onSelect: (path: string | null) => void; onNew?: (path: string) => void; onDrop?: (folder: string, item: string) => void;
}) {
  const [adding, setAdding] = useState(false);
  const [name, setName] = useState("");
  const parent = selected && trees.some((t) => within(selected, t.path)) ? selected : trees[0]?.path;
  const make = () => {
    const path = parent ? childFolderPath(parent, name) : null;
    if (!path || !onNew) return;
    onNew(path); setAdding(false); setName("");
  };
  const flat = trees.flatMap((t) => flattenFolders(t));
  return (
    <nav className="fnav" aria-label="Folders">
      <div className="fnav-head"><b>Folders</b>
        {onNew && parent && <button className="btn ghost sm" aria-expanded={adding} onClick={() => setAdding(!adding)}>+ Folder</button>}</div>
      {adding && (
        <form className="fnav-new" onSubmit={(e) => { e.preventDefault(); make(); }}>
          <input aria-label="Folder name" placeholder="Folder name" autoFocus value={name} onChange={(e) => setName(e.target.value)} />
          <span className="small muted">Inside {flat.find((x) => x.folder.path === parent)?.folder.name ?? parent}</span>
          <div className="row"><button className="btn pri sm" type="submit" disabled={!childFolderPath(parent ?? "", name)}>Add</button>
            <button className="btn ghost sm" type="button" onClick={() => setAdding(false)}>Cancel</button></div>
        </form>
      )}
      <div className="fnav-list">
        <button className={`frow ${selected === null ? "on" : ""}`} aria-current={selected === null ? "true" : undefined} onClick={() => onSelect(null)}>
          <span className="ficon" aria-hidden>◎</span><span className="fname">{allLabel}</span><span className="fcount">{allCount}</span></button>
        {trees.map((t) => <FolderRows key={t.path} f={t} depth={0} selected={selected} unsaved={unsaved} onSelect={onSelect} onDrop={onDrop} />)}
      </div>
      <select className="fnav-select" aria-label="Folder" value={selected ?? ""} onChange={(e) => onSelect(e.target.value || null)}>
        <option value="">{allLabel} ({allCount})</option>
        {flat.map(({ folder, depth }) => <option key={folder.path} value={folder.path}>{"\u00a0\u00a0".repeat(depth) + folder.name} ({folder.count})</option>)}
      </select>
    </nav>
  );
}

/** The folders under the type folder a path sits in, for a Move to picker: [path, label] with the type's name first. */
function moveTargets(trees: Folder[], root: string | null): [string, string][] {
  const t = trees.find((x) => x.path === root);
  return t ? flattenFolders(t).map(({ folder, depth }) => [folder.path, depth === 0 ? `${folder.name} (top)` : `${"\u00a0\u00a0".repeat(depth - 1)}${folder.name}`]) : [];
}

/** Moves items into a folder of their own type; anything of another type stays put. Returns a line for the screen. */
async function moveInto(site: string, folder: string, items: { itemId: string; path: string; name: string }[]): Promise<string> {
  const done: string[] = [], skipped: string[] = [], failed: string[] = [];
  for (const it of items) {
    const root = typeRoot(it.path);
    const arg = root ? folderArg(folder, root) : null;
    if (!arg) { skipped.push(it.name); continue; }
    if (parentOf(it.path) === folder) continue;
    const r = await runAction(site, "move_page", { item: it.itemId, folder: arg });
    if (r.ok) done.push(it.name); else failed.push(`${it.name}: ${r.error}`);
  }
  return [done.length ? `Moved ${done.length === 1 ? done[0] : `${done.length} items`}.` : "",
    skipped.length ? `${skipped.join(", ")} ${skipped.length === 1 ? "is" : "are"} a different kind, so ${skipped.length === 1 ? "it stays" : "they stay"} where ${skipped.length === 1 ? "it is" : "they are"}.` : "",
    failed.join(" ")].filter(Boolean).join(" ") || "Nothing to move.";
}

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
  const [folder, setFolder] = useState<string | null>(null);
  const [picked, setPicked] = useState<string[]>([]);
  const [moveTo, setMoveTo] = useState("");
  const load = useCallback(() => { api<{ media: Media[]; summary: string }>(`/api/media?site=${encodeURIComponent(site)}`).then(setV).catch((e) => setErr((e as Error).message)); }, [site]);
  useEffect(load, [load]);

  // Each kind of media has its own folder (/data/image); uploads go to Image unless a folder of another kind is open.
  const roots = useMemo(() => [...new Set(["/data/image", ...(v?.media ?? []).map((m) => typeRoot(m.path)).filter((r): r is string => !!r)])].sort(), [v]);
  const f = useFolders(site, roots);
  const trees = useMemo(() => roots.map((r) => folderTree(r, f.folders.find((x) => x.path === r)?.name || (r === "/data/image" ? "Images" : r.slice(6)),
    (v?.media ?? []).map((m) => m.path), f.folders)), [roots, f.folders, v]);
  const root = folder ? roots.find((r) => within(folder, r)) ?? null : null;
  const shown = (v?.media ?? []).filter((m) => folder === null || parentOf(m.path) === folder);
  const inside = folder ? trees.flatMap((t) => flattenFolders(t)).find((x) => x.folder.path === folder)?.folder.children ?? [] : [];
  const reloadAll = () => { load(); f.reload(); };

  const upload = async () => {
    if (!up.file) return;
    if (up.file.size > MAX_UPLOAD) { setMsg("That file is over 10 MB."); return; }
    setBusy(true); setMsg("");
    try {
      const content = toBase64(new Uint8Array(await up.file.arrayBuffer()));
      // Into the open folder: its kind's schema (from a file already there), and the folder below the kind's own folder.
      const schema = root ? (root === "/data/image" ? "Image" : v?.media.find((m) => typeRoot(m.path) === root)?.schema) : undefined;
      const into = folder && root && schema ? folderArg(folder, root) : null;
      const r = await api<{ summary: string; data: { itemId: string; name: string } }>("/api/media/upload",
        { method: "POST", body: { site, fileName: up.file.name, content, alt: up.alt, name: up.name, ...(into && into !== "/" ? { schema, folder: into } : schema ? { schema } : {}) } });
      setMsg(`${r.summary} It goes live once a page that uses it, or the image itself, is approved.`);
      setUp({ file: null, alt: "", name: "" });
      setShowUpload(false);
      reloadAll();
    } catch (e) { setMsg((e as Error).message); }
    setBusy(false);
  };

  const move = async (dest: string, ids: string[]) => {
    const items = (v?.media ?? []).filter((m) => ids.includes(m.itemId));
    if (!items.length) return;
    setBusy(true); setMsg("");
    setMsg(await moveInto(site, dest, items));
    setPicked([]); setMoveTo("");
    reloadAll();
    setBusy(false);
  };
  const pickedRoot = picked.length ? typeRoot((v?.media ?? []).find((m) => m.itemId === picked[0])?.path ?? "") : null;
  const folderName = (p: string) => trees.flatMap((t) => flattenFolders(t)).find((x) => x.folder.path === p)?.folder.name ?? p;

  return (
    <div className="home library">
      <div className="home-head"><h2 className="grow">Media</h2>
        <button className="btn pri" aria-expanded={showUpload} onClick={() => setShowUpload(!showUpload)}>{showUpload ? "Close" : "Upload"}</button></div>
      <div className="lib-split">
        <FolderNav allLabel="All media" allCount={v?.media.length ?? 0} trees={trees} selected={folder} unsaved={f.unsaved}
          onSelect={(p) => { setFolder(p); setPicked([]); }}
          onNew={(p) => { f.add(p); setFolder(p); setMsg("Folder ready. Upload a file into it, or move files in: it's saved once something is in it."); }}
          onDrop={(dest, id) => void move(dest, picked.includes(id) ? picked : [id])} />
        <div className="scrolly home-body">
          <p className="muted">Images and files. The review checks alt text on every page that uses them. Folders are only for finding things: pages keep working when a file moves.</p>
          {showUpload && (
            <form className="invite upload" onSubmit={(e) => { e.preventDefault(); void upload(); }}>
              <b>Upload{folder && root ? ` into ${folderName(folder)}` : ""}</b>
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
          {v && folder === null && <p>{v.summary}</p>}
          {!v && !err && <p className="muted">Loading…</p>}
          {inside.length > 0 && (
            <div className="fchips" aria-label="Folders inside">
              {inside.map((c) => <button key={c.path} className="btn ghost sm" onClick={() => setFolder(c.path)}>▸ {c.name} <span className="muted">{c.count}</span></button>)}
            </div>
          )}
          {picked.length > 0 && (
            <form className="fmove" onSubmit={(e) => { e.preventDefault(); if (moveTo) void move(moveTo, picked); }}>
              <b>{picked.length} selected</b>
              <select aria-label="Move to folder" value={moveTo} onChange={(e) => setMoveTo(e.target.value)}>
                <option value="">Move to…</option>
                {moveTargets(trees, pickedRoot).map(([p, label]) => <option key={p} value={p}>{label}</option>)}
              </select>
              <button className="btn pri sm" type="submit" disabled={!moveTo || busy}>{busy ? "Moving…" : "Move"}</button>
              <button className="btn ghost sm" type="button" onClick={() => setPicked([])}>Clear</button>
              <span className="small muted">Or drag a row onto a folder.</span>
            </form>
          )}
          {v && (
            <table className="ac-table media-table">
              <thead><tr><th aria-label="Select" /><th aria-label="Picture" /><th>File</th><th>Used on</th><th>Alt text</th><th /></tr></thead>
              <tbody>
                {shown.map((m) => (
                  <tr key={m.itemId} draggable onDragStart={(e) => { e.dataTransfer.setData("text/x-proofcms-item", m.itemId); e.dataTransfer.effectAllowed = "move"; }}
                    className={picked.includes(m.itemId) ? "picked" : ""}>
                    <td className="pick-cell"><input type="checkbox" aria-label={`Select ${m.name}`} checked={picked.includes(m.itemId)}
                      onChange={(e) => setPicked(e.target.checked ? [...picked, m.itemId] : picked.filter((x) => x !== m.itemId))} /></td>
                    <td className="mthumb-cell"><button className="linkish" aria-label={`Open ${m.name}`} onClick={() => onOpen(m.itemId, m.name)}><Thumb m={m} /></button></td>
                    <td><b>{m.name}</b><small>{folder === null && parentOf(m.path) !== typeRoot(m.path) ? `${folderName(parentOf(m.path))} · ` : ""}{m.width && m.height ? `${m.width}×${m.height}` : ""}{m.state !== "live" ? `${m.width && m.height ? " · " : ""}${m.state.replace(/_/g, " ")}` : ""}</small></td>
                    <td>{m.usedOnCount === 0 ? <span className="muted">Not used on a live page</span> : <>{m.usedOn.join(", ")}{m.usedOnCount > m.usedOn.length ? ` and ${m.usedOnCount - m.usedOn.length} more` : ""}</>}</td>
                    <td>{m.altMissing ? <span className="pill warn">Missing</span> : m.alt ? <span title={m.alt}>{m.alt.length > 60 ? m.alt.slice(0, 60) + "…" : m.alt}</span> : <span className="muted">Not an image</span>}</td>
                    <td><button className="btn ghost sm" onClick={() => onOpen(m.itemId, m.name)}>Open</button></td>
                  </tr>
                ))}
                {shown.length === 0 && <tr><td colSpan={6} className="muted">{folder === null ? "No images or files yet. Use Upload to add one." : "Nothing in this folder yet. Upload into it, or move files here."}</td></tr>}
              </tbody>
            </table>
          )}
        </div>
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
  const [folder, setFolder] = useState<string | null>(null);
  const [note, setNote] = useState("");
  const [moving, setMoving] = useState<string | null>(null);
  const load = useCallback(() => { api<{ forms: FormEntry[]; canReadEntries: boolean; summary: string }>(`/api/forms?site=${encodeURIComponent(site)}`).then(setV).catch((e) => setErr((e as Error).message)); }, [site]);
  useEffect(() => { setV(null); load(); }, [load]);

  // Shared forms sit in folders under their type (/data/form); forms on pages are listed by the section their page is in.
  const shared = (v?.forms ?? []).filter((x) => !x.blockId && typeRoot(x.path));
  const onPages = (v?.forms ?? []).filter((x) => !shared.includes(x));
  const roots = useMemo(() => [...new Set(["/data/form", ...shared.map((x) => typeRoot(x.path)!)])].sort(), [v]); // eslint-disable-line react-hooks/exhaustive-deps
  const fs = useFolders(site, roots);
  const trees = useMemo(() => [
    ...roots.map((r) => folderTree(r, fs.folders.find((x) => x.path === r)?.name ? `Shared: ${fs.folders.find((x) => x.path === r)!.name}` : "Shared forms", shared.map((x) => x.path), fs.folders)),
    ...(onPages.length ? [folderTree("/web", "On pages", onPages.map((x) => x.path))] : []),
  ], [roots, fs.folders, v]); // eslint-disable-line react-hooks/exhaustive-deps
  const shownForms = (v?.forms ?? []).filter((x) => folder === null || parentOf(x.path) === folder);
  const insideForms = folder ? trees.flatMap((t) => flattenFolders(t)).find((x) => x.folder.path === folder)?.folder.children ?? [] : [];
  const moveForm = async (dest: string, id: string) => {
    const it = shared.find((x) => x.itemId === id);
    if (!it) { setNote("Forms on a page move with their page. Open the page to move it."); return; }
    setNote(await moveInto(site, dest, [{ itemId: it.itemId, path: it.path, name: it.title }]));
    setMoving(null); load(); fs.reload();
  };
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
      <div className="lib-split">
      <FolderNav allLabel="All forms" allCount={v?.forms.length ?? 0} trees={trees} selected={folder} unsaved={fs.unsaved}
        onSelect={(p) => { setFolder(p); setMoving(null); }}
        onNew={(p) => { if (!within(p, "/web")) { fs.add(p); setFolder(p); setNote("Folder ready. Move shared forms into it: it's saved once something is in it."); } }}
        onDrop={(dest, id) => void moveForm(dest, id)} />
      <div className="scrolly home-body">
        <p className="muted">What readers send you. Answers are personal data: only Approvers and Admins read them, and every read is in the audit log.</p>
        {note && <p className="small" role="status">{note}</p>}
        {err && <p className="error">{err}</p>}
        {v && folder === null && <p>{v.summary}</p>}
        {!v && !err && <p className="muted">Loading…</p>}
        {insideForms.length > 0 && (
          <div className="fchips" aria-label="Folders inside">
            {insideForms.map((c) => <button key={c.path} className="btn ghost sm" onClick={() => setFolder(c.path)}>▸ {c.name} <span className="muted">{c.count}</span></button>)}
          </div>
        )}
        {v && (
          <table className="ac-table">
            <thead><tr><th>Form</th><th className="num">Last 7 days</th><th>State</th><th /></tr></thead>
            <tbody>
              {shownForms.map((x) => {
                const isShared = shared.includes(x);
                return (
                  <tr key={x.itemId + (x.blockId ?? "")} draggable={isShared}
                    onDragStart={isShared ? (e) => { e.dataTransfer.setData("text/x-proofcms-item", x.itemId); e.dataTransfer.effectAllowed = "move"; } : undefined}>
                    <td><b>{x.title}</b><small>{x.where} · {x.path}</small>
                      {moving === x.itemId && (
                        <select className="fmove-inline" aria-label={`Move ${x.title} to folder`} autoFocus defaultValue=""
                          onChange={(e) => { if (e.target.value) void moveForm(e.target.value, x.itemId); }}>
                          <option value="">Move to…</option>
                          {moveTargets(trees, typeRoot(x.path)).map(([p, label]) => <option key={p} value={p}>{label}</option>)}
                        </select>
                      )}</td>
                    <td className="num">{x.thisWeek == null ? "–" : `${x.thisWeek} of ${x.total}`}</td>
                    <td>{x.live ? <span className="pill ok">Live</span> : <span className="pill">Not live</span>}</td>
                    <td>{v.canReadEntries && <button className="btn ghost sm" onClick={() => show(x)}>Answers</button>}
                      <button className="btn ghost sm" onClick={() => onOpen(x.itemId, x.title)}>Open</button>
                      {isShared && <button className="btn ghost sm" aria-expanded={moving === x.itemId} onClick={() => setMoving(moving === x.itemId ? null : x.itemId)}>Move</button>}</td>
                  </tr>
                );
              })}
              {shownForms.length === 0 && <tr><td colSpan={4} className="muted">{folder === null ? "No forms yet. Add a Form block to a page, or make a shared Form." : "No forms in this folder yet."}</td></tr>}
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
    </div>
  );
}
