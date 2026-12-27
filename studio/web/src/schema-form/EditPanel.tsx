/**
 * The canvas Edit tab: the page's own fields and each block, as forms generated from their schemas. Save calls one
 * ProofCMS tool through /api/edit (update_draft for fields, edit_blocks update for a block), with no AI round-trip.
 * The form checks first; the server checks again and its errors land on the matching field.
 */
import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import type { ItemDetail } from "../api";
import { SchemaForm, type BrowseFn, type SearchFn, type SearchHit, type UploadFn } from "./SchemaForm";
import { MAX_UPLOAD, toBase64 } from "../libraryHelpers";
import { mergePatch } from "./mergePatch";
import { blockProblems } from "./problems";
import { blockPreview } from "./richText";
import { deepEqual, prune, validate, type JObj, type Problem } from "./validate";

/** Studio's picker search: search_content through Studio's server. */
export const studioSearch: SearchFn = async (q, { site, kind, schema }) => {
  const params = new URLSearchParams({ q, site, ...(kind ? { kind } : {}), ...(schema ? { schema } : {}) });
  const r = await fetch(`/api/search?${params}`, { credentials: "same-origin" });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(j.error ?? `${r.status} ${r.statusText}`);
  return Array.isArray(j) ? j : j?.hits ?? j?.results ?? [];
};

/** A schema key as its folder name under /data: "BlogSeries" → "blogseries", "Case Study" → "case-study" (as ProofCMS slugifies it). */
const typeSlug = (key: string) => key.toLowerCase().normalize("NFKD").replace(/[\u0300-\u036f]/g, "").replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "") || "item";

type MediaRow = { itemId: string; path: string; name: string; schema: string; alt?: string | null; url?: string | null; previewUrl?: string | null; width?: number | null; height?: number | null };
type Tree = { item: { id: string; kind: string; path: string; name: string; schema?: string | null; archived?: boolean }; children?: Tree[] | null };
const browseCache = new Map<string, Promise<SearchHit[] | null>>();

/**
 * Studio's picker lists: every image (media_library, with thumbnails) or every item of a content type (the /data/{type}
 * folder and the folders in it). Pages aren't listed (there can be thousands), so their picker searches. Kept for the session,
 * and forgotten after an upload.
 */
export const studioBrowse: BrowseFn = ({ site, kind, schema }) => {
  if (kind === "page" || (kind !== "media" && !schema)) return Promise.resolve(null);
  const key = `${site}|${kind ?? ""}|${schema ?? ""}`;
  let p = browseCache.get(key);
  if (!p) {
    const get = async <T,>(url: string): Promise<T> => {
      const r = await fetch(url, { credentials: "same-origin" });
      if (!r.ok) throw new Error(`${r.status}`);
      return r.json();
    };
    p = kind === "media"
      ? get<{ media: MediaRow[] }>(`/api/media?site=${encodeURIComponent(site)}`).then((v) => v.media
          .filter((m) => !schema || m.schema.toLowerCase() === schema.toLowerCase())
          .map((m) => ({ itemId: m.itemId, title: m.name, path: m.path, schema: m.schema, thumb: m.previewUrl ?? m.url ?? null,
            note: m.width && m.height ? `${m.width}×${m.height}` : null })))
      : get<Tree>(`/api/tree?site=${encodeURIComponent(site)}&path=${encodeURIComponent(`/data/${typeSlug(schema!)}`)}&depth=4`).then((t) => {
          const out: SearchHit[] = [];
          const walk = (n: Tree) => {
            if (n.item.kind !== "folder" && !n.item.archived) out.push({ itemId: n.item.id, title: n.item.name, path: n.item.path, schema: n.item.schema });
            (n.children ?? []).forEach(walk);
          };
          walk(t);
          return out;
        }, () => [] as SearchHit[]); // no folder yet: nothing of that type has been made
    p = p.catch(() => null);
    browseCache.set(key, p);
  }
  return p;
};

/** Upload from the image picker: the same upload as Media, then the picker's list is read again. */
export const studioUpload: UploadFn = async (file, { site, schema, alt }) => {
  if (file.size > MAX_UPLOAD) throw new Error("That file is over 10 MB.");
  const content = toBase64(new Uint8Array(await file.arrayBuffer()));
  const r = await fetch("/api/media/upload", {
    method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ site, fileName: file.name, content, alt, ...(schema ? { schema } : {}) }),
  });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(j.error ?? `${r.status} ${r.statusText}`);
  for (const k of [...browseCache.keys()]) if (k.startsWith(`${site}|media|`)) browseCache.delete(k);
  const d = j.data ?? j;
  return { itemId: d.itemId, title: d.name, path: d.path, schema, thumb: d.filePreviewUrl ?? null };
};

export type SchemaInfo = { key: string; name: string; kind: string; version?: number | null; json?: JObj | null };
const schemaCache = new Map<string, Promise<SchemaInfo>>();

export function loadSchema(site: string, key: string): Promise<SchemaInfo> {
  const k = `${site}/${key}`;
  let p = schemaCache.get(k);
  if (!p) {
    p = fetch(`/api/schema?site=${encodeURIComponent(site)}&key=${encodeURIComponent(key)}`, { credentials: "same-origin" }).then(async (r) => {
      const j = await r.json().catch(() => ({}));
      if (!r.ok) throw new Error(j.error ?? `${r.status} ${r.statusText}`);
      return j as SchemaInfo;
    });
    p.catch(() => schemaCache.delete(k));
    schemaCache.set(k, p);
  }
  return p;
}

/** The schema as ProofCMS has it now, skipping the cache (Content types, right after a field was added). The editors then see it too. */
export function loadSchemaFresh(site: string, key: string): Promise<SchemaInfo> {
  schemaCache.delete(`${site}/${key}`);
  return loadSchema(site, key);
}

type SaveResult = { ok: true } | { ok: false; error: string; problems: Problem[]; stepUp?: string };

async function save(body: Record<string, unknown>): Promise<SaveResult> {
  const r = await fetch("/api/edit", { method: "POST", headers: { "Content-Type": "application/json" }, credentials: "same-origin", body: JSON.stringify(body) });
  const j = await r.json().catch(() => ({}));
  if (r.ok) return { ok: true };
  return { ok: false, error: j.error ?? `${r.status} ${r.statusText}`, problems: Array.isArray(j.problems) ? j.problems : [], stepUp: j.stepUp };
}

/** above goes before the fields (an image's picture). A media item's address, width and height come from its file, so they're locked. */
export function EditPanel({ detail, canEdit, onReload, onOpen, above }: {
  detail: ItemDetail; canEdit: boolean; onReload: () => void; onOpen?: (item: string) => void; above?: ReactNode;
}) {
  const item = detail.item;
  const media = item.kind === "media";
  const fields = (detail.fields ?? {}) as JObj;
  const zones = Object.entries((fields.zones ?? {}) as Record<string, any[]>);
  const readOnly = !canEdit || detail.latest?.state === "in_review";
  return (
    <div className="pad editpanel">
      {!canEdit && <p className="note">You can look, but editing needs the author role on this site.</p>}
      {canEdit && detail.latest?.state === "in_review" && <p className="note">This version is with reviewers. Withdraw it to edit.</p>}
      {above}
      {item.schema && <ItemFields detail={detail} schemaKey={item.schema} readOnly={readOnly} onReload={onReload}
        heading={media ? (item.schema.toLowerCase() === "image" ? "Image details" : "File details") : "Fields"} lock={media ? ["url", "width", "height"] : []} />}
      {zones.map(([zone, blocks]) => (
        <section key={zone} className="ezone">
          <h4>Zone: {zone}</h4>
          {(blocks ?? []).length === 0 && <p className="note">Empty. Ask in chat to add a block.</p>}
          {(blocks ?? []).map((b, i) => (
            <BlockEditor key={`${b.id}-${detail.latest?.id}`} site={item.site} itemId={item.id} zone={zone} index={i} block={b} readOnly={readOnly} onReload={onReload} onOpen={onOpen} />
          ))}
        </section>
      ))}
    </div>
  );
}

/** The item's own fields (not its zones). heading names the section; lock keeps fields visible but not editable. */
export function ItemFields({ detail, schemaKey, readOnly, onReload, heading = "Fields", lock = [] }: {
  detail: ItemDetail; schemaKey: string; readOnly: boolean; onReload: () => void; heading?: string; lock?: string[];
}) {
  const site = detail.item.site;
  const [schema, setSchema] = useState<JObj | null>(null);
  const [loadErr, setLoadErr] = useState("");
  const original = useMemo(() => { const { zones: _z, ...rest } = (detail.fields ?? {}) as JObj; return rest; }, [detail.fields]);
  const [value, setValue] = useState<JObj>(original);
  const [problems, setProblems] = useState<Problem[]>([]);
  const [status, setStatus] = useState<{ busy?: boolean; msg?: string; err?: string; stepUp?: string }>({});
  useEffect(() => { setValue(original); setProblems([]); }, [original]);
  useEffect(() => { loadSchema(site, schemaKey).then((s) => setSchema(s.json ?? null), (e) => setLoadErr((e as Error).message)); }, [site, schemaKey]);

  if (loadErr) return <p className="pad error">Couldn't load the {schemaKey} schema: {loadErr}</p>;
  if (!schema) return <p className="muted small">Loading the {schemaKey} form…</p>;
  const props = Object.keys((schema.properties ?? {}) as JObj).filter((k) => k !== "zones");
  if (props.length === 0) return null;
  const dirty = !deepEqual(prune(schema, value), prune(schema, original));

  const onSave = async () => {
    const after = prune(schema, value) as JObj;
    const found = validate(schema, after, "zones");
    setProblems(found);
    if (found.length) { setStatus({ err: `Fix ${found.length === 1 ? "the field" : `${found.length} fields`} marked below first.` }); return; }
    const patch = mergePatch(original, after);
    if (!patch) { setStatus({ msg: "No changes to save." }); return; }
    setStatus({ busy: true });
    const r = await save({ kind: "item", item: detail.item.id, site, patch });
    if (r.ok) { setStatus({ msg: "Saved to the draft." }); onReload(); }
    else { setProblems(r.problems); setStatus({ err: r.error, stepUp: r.stepUp }); }
  };

  return (
    <section className="eitem">
      <h4>{heading} <span className="meta">{schemaKey}</span></h4>
      <SchemaForm schema={schema} value={value} onChange={(v) => { setValue(v); setStatus({}); }} site={site} errors={problems} search={studioSearch} browse={studioBrowse} upload={studioUpload} hide={["zones"]} lock={lock} readOnly={readOnly} />
      {!readOnly && <SaveBar dirty={dirty} status={status} onSave={onSave} onReset={() => { setValue(original); setProblems([]); setStatus({}); }} />}
    </section>
  );
}

/** focus opens the block and scrolls it into view (it was clicked in the preview). */
export function BlockEditor({ site, itemId, zone, index, block, readOnly, onReload, onOpen, startOpen, focus }: {
  site: string; itemId: string; zone: string; index: number; block: JObj; readOnly: boolean; onReload: () => void; onOpen?: (item: string) => void; startOpen?: boolean;
  focus?: boolean;
}) {
  const [open, setOpen] = useState(!!startOpen || !!focus);
  const root = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!focus) return;
    setOpen(true);
    requestAnimationFrame(() => root.current?.scrollIntoView({ block: "start", behavior: "smooth" }));
  }, [focus]);
  const [schema, setSchema] = useState<JObj | null>(null);
  const [loadErr, setLoadErr] = useState("");
  const original: JObj = block.inline ?? {};
  const [value, setValue] = useState<JObj>(original);
  const [variant, setVariant] = useState<string>(block.variant ?? "");
  const [problems, setProblems] = useState<Problem[]>([]);
  const [variantErr, setVariantErr] = useState<string[]>([]);
  const [status, setStatus] = useState<{ busy?: boolean; msg?: string; err?: string; stepUp?: string }>({});
  useEffect(() => {
    if (!open || schema || block.ref) return;
    loadSchema(site, block.type).then((s) => setSchema(s.json ?? null), (e) => setLoadErr((e as Error).message));
  }, [open, schema, site, block.type, block.ref]);

  const variants: string[] = Array.isArray(schema?.["x-variants"]) ? schema!["x-variants"] : [];
  const title = blockPreview(original);

  if (block.ref) return (
    <div ref={root} className={`eblock shared ${focus ? "picked" : ""}`}>
      <div className="eblock-head">
        <span className="grow"><b>{block.type}</b> <span className="meta">shared item</span></span>
        {onOpen && <button className="btn ghost sm" onClick={() => onOpen(block.ref)}>Open shared item</button>}
      </div>
      <p className="note">This block shows a shared item. Editing that item changes every page that uses it; to change it only here, ask in chat to detach it.</p>
    </div>
  );

  const dirty = schema ? !deepEqual(prune(schema, value), prune(schema, original)) || variant !== (block.variant ?? "") : false;

  const onSave = async () => {
    if (!schema) return;
    const data = prune(schema, value) as JObj;
    const found = validate(schema, data);
    const vErr = variant && variants.length && !variants.includes(variant) ? [`must be one of ${variants.join(", ")}.`] : [];
    setProblems(found); setVariantErr(vErr);
    if (found.length || vErr.length) { setStatus({ err: `Fix ${found.length + vErr.length === 1 ? "the field" : `${found.length + vErr.length} fields`} marked below first.` }); return; }
    const contentChanged = !deepEqual(data, prune(schema, original));
    const variantChanged = variant !== (block.variant ?? "");
    if (!contentChanged && !variantChanged) { setStatus({ msg: "No changes to save." }); return; }
    setStatus({ busy: true });
    const r = await save({ kind: "block", item: itemId, site, blockId: block.id, data: contentChanged ? data : undefined, variant: variantChanged ? variant : undefined });
    if (r.ok) { setStatus({ msg: "Saved to the draft." }); onReload(); return; }
    const mapped = blockProblems(r.problems, zone, index);
    setProblems(mapped.fields); setVariantErr(mapped.variant);
    setStatus({ err: mapped.other.length ? `${r.error} ${mapped.other.join(" ")}` : r.error, stepUp: r.stepUp });
  };

  return (
    <div ref={root} className={`eblock ${open ? "open" : ""} ${focus ? "picked" : ""}`}>
      <button type="button" className="eblock-head" aria-expanded={open} onClick={() => setOpen(!open)}>
        <span className="caret">{open ? "▾" : "▸"}</span>
        <span className="grow eblock-title"><b>{block.type}</b> <span className="muted">{title}</span></span>
        {block.variant && <span className="meta">{block.variant}</span>}
        {dirty && <span className="meta warn">unsaved</span>}
      </button>
      {open && (
        <div className="eblock-body">
          {loadErr && <p className="error">Couldn't load the {block.type} schema: {loadErr}</p>}
          {!schema && !loadErr && <p className="muted small">Loading the {block.type} form…</p>}
          {schema && variants.length > 0 && (
            <div className={`ffield ${variantErr.length ? "invalid" : ""}`}>
              <div className="flabel">Look</div>
              <div className="seg sm" role="radiogroup" aria-label="Look">
                {variants.map((v) => <button key={v} type="button" role="radio" aria-checked={(variant || variants[0]) === v} className={(variant || variants[0]) === v ? "on" : ""}
                  disabled={readOnly} onClick={() => { setVariant(v === variants[0] && !block.variant ? "" : v); setStatus({}); }}>{v.charAt(0).toUpperCase() + v.slice(1)}</button>)}
              </div>
              {variantErr.map((m, i) => <div key={i} className="ferr">{m.charAt(0).toUpperCase() + m.slice(1)}</div>)}
            </div>
          )}
          {schema && <SchemaForm schema={schema} value={value} onChange={(v) => { setValue(v); setStatus({}); }} site={site} errors={problems} search={studioSearch} browse={studioBrowse} upload={studioUpload} readOnly={readOnly} />}
          {schema && !readOnly && <SaveBar dirty={dirty} status={status} onSave={onSave}
            onReset={() => { setValue(original); setVariant(block.variant ?? ""); setProblems([]); setVariantErr([]); setStatus({}); }} />}
        </div>
      )}
    </div>
  );
}

export function SaveBar({ dirty, status, onSave, onReset }: {
  dirty: boolean; status: { busy?: boolean; msg?: string; err?: string; stepUp?: string }; onSave: () => void; onReset: () => void;
}) {
  return (
    <div className="esave">
      <button className="btn pri" disabled={!dirty || status.busy} onClick={onSave}>{status.busy ? "Saving…" : "Save"}</button>
      <button className="btn ghost" disabled={!dirty || status.busy} onClick={onReset}>Undo changes</button>
      {status.msg && <span className="ok small" role="status">{status.msg}</span>}
      {status.err && <span className="error small" role="alert">{status.err}{status.stepUp && <> <a href={status.stepUp} target="_blank" rel="noreferrer">Confirm it's you</a>, then Save again.</>}</span>}
    </div>
  );
}
