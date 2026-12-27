/**
 * The page editor (canvas Edit tab for pages) and the new-page and submit screens. Every button calls one ProofCMS tool through
 * /api/actions (set_seo, move_page, edit_blocks, set_brief, create_page, submit_for_approval) or /api/edit (update_draft for the
 * page type's own fields), so it works with no AI and costs no tokens. Each change goes to the draft only; nothing reaches visitors until the page is approved.
 */
import { useEffect, useMemo, useState, type ReactNode } from "react";
import { api, runAction as act, type ActResult, type Brief, type ContentList, type ItemDetail, type ReviewPathView } from "./api";
import { addressFor, slugify } from "./pageAddress";
import { BlockEditor, ItemFields, loadSchema, SaveBar, studioBrowse, studioSearch, studioUpload } from "./schema-form/EditPanel";
import { SchemaForm } from "./schema-form/SchemaForm";
import { blockProblems } from "./schema-form/problems";
import { prune, validate, type JObj, type Problem } from "./schema-form/validate";
import { aiAssist, SuggestButton } from "./AiAssist";
import { AssistContext } from "./schema-form/assist";
import { pageText, textTargets } from "./writing";

type Status = { busy?: boolean; msg?: string; err?: string; stepUp?: string };
const failed = (r: Extract<ActResult, { ok: false }>): Status => ({ err: r.error, stepUp: r.stepUp });


// ------------------------------------------------------------------------------------------------------------------
// The editor: page details, then each zone with its blocks, beside the preview.
// ------------------------------------------------------------------------------------------------------------------

/** selectedBlock is the block clicked in the preview: its form opens and scrolls into view. */
export function PageEditor({ detail, canEdit, preview, selectedBlock, ai, onChanged, onOpen }: {
  detail: ItemDetail; canEdit: boolean; preview: ReactNode; selectedBlock?: string; ai?: boolean; onChanged: () => void; onOpen?: (item: string) => void;
}) {
  const item = detail.item;
  const fields = (detail.fields ?? {}) as JObj;
  const readOnly = !canEdit || detail.latest?.state === "in_review";
  // Zones come from the page type, so an empty zone still shows with its Add button. Zones only in the data (old types) show too.
  const outline = detail.schema?.zones ?? {};
  const data = (fields.zones ?? {}) as Record<string, JObj[]>;
  const zones = [...new Set([...Object.keys(outline), ...Object.keys(data)])];
  // AI writing sits on each long text field (and beside the title and description) when Studio has an AI key and you can edit.
  const aiCtx = useMemo(() => ({ site: item.site, item: item.id, title: String((detail.meta as JObj | null)?.title ?? item.name) }), [item.site, item.id, item.name, detail.meta]);
  const assist = useMemo(() => (ai && !readOnly ? aiAssist(aiCtx) : null), [ai, readOnly, aiCtx]);

  const [hidePreview, setHidePreview] = useState(false);

  return (
    <AssistContext.Provider value={assist}>
    <div className={`peditor ${hidePreview ? "no-preview" : ""}`}>
      <div className="peditor-form pad">
        <button type="button" className="btn ghost sm peditor-toggle" aria-pressed={!hidePreview} onClick={() => setHidePreview(!hidePreview)}>
          {hidePreview ? "Show the preview" : "Hide the preview"}</button>
        {!canEdit && <p className="note">You can look, but editing needs the author role on this site.</p>}
        {canEdit && detail.latest?.state === "in_review" && <p className="note">This version is with reviewers. Withdraw it to edit.</p>}
        {canEdit && detail.latest?.state === "pending_approval" && <p className="note">This version is waiting for an approver. A change starts a new draft and takes it out of their queue.</p>}
        <PageDetails detail={detail} readOnly={readOnly} onChanged={onChanged} ai={assist ? aiCtx : null} />
        {/* The page type's own fields (a post's summary, author, series, order, tags, hero image…), between the details and the body. */}
        {item.schema && <ItemFields key={`${item.id}-${detail.latest?.id}`} detail={detail} schemaKey={item.schema} readOnly={readOnly} onReload={onChanged}
          heading={`${item.schema.replace(/([a-z])([A-Z])/g, "$1 $2")} fields`} />}
        {zones.map((zone) => (
          <Zone key={zone} detail={detail} zone={zone} blocks={data[zone] ?? []} allow={outline[zone]?.allow ?? []} max={outline[zone]?.max ?? null}
            readOnly={readOnly} onChanged={onChanged} onOpen={onOpen} selectedBlock={selectedBlock} />
        ))}
        {zones.length === 0 && item.schema && <p className="note">The {item.schema} page type has no zones, so this page has no blocks.</p>}
      </div>
      <div className="peditor-preview">{preview}</div>
    </div>
    </AssistContext.Provider>
  );
}

function PageDetails({ detail, readOnly, onChanged, ai }: {
  detail: ItemDetail; readOnly: boolean; onChanged: () => void; ai: { site: string; item: string; title: string } | null;
}) {
  const item = detail.item;
  const meta = (detail.meta ?? {}) as JObj;
  const original = useMemo(() => ({
    title: String(meta.title ?? item.name ?? ""), description: String(meta.description ?? ""), url: String(item.url ?? ""),
  }), [meta.title, meta.description, item.name, item.url]); // eslint-disable-line react-hooks/exhaustive-deps
  const [v, setV] = useState(original);
  const [status, setStatus] = useState<Status>({});
  useEffect(() => { setV(original); }, [original]);
  const dirty = v.title !== original.title || v.description !== original.description || v.url !== original.url;
  const isHome = original.url === "/";
  const text = useMemo(() => (ai ? pageText(v.title, textTargets(detail.fields)) : ""), [ai, v.title, detail.fields]);

  const onSave = async () => {
    if (!v.title.trim()) { setStatus({ err: "A page needs a title." }); return; }
    setStatus({ busy: true });
    if (v.title !== original.title || v.description !== original.description) {
      const r = await act(item.site, "set_details", { item: item.id, title: v.title.trim(), description: v.description.trim() });
      if (!r.ok) { setStatus(failed(r)); return; }
    }
    if (v.url !== original.url) {
      const r = await act(item.site, "move_page", { item: item.id, url: v.url.trim() });
      if (!r.ok) { setStatus(failed(r)); onChanged(); return; }
    }
    setStatus({ msg: v.url !== original.url ? `Saved. The old address ${original.url} now redirects to ${v.url}.` : "Saved to the draft." });
    onChanged();
  };

  return (
    <section className="pdetails">
      <h4>Page details <span className="meta">{item.schema}</span></h4>
      <label className="pfield">Title
        <input value={v.title} disabled={readOnly} onChange={(e) => { setV({ ...v, title: e.target.value }); setStatus({}); }} />
        <span className="phint">Shown in search results and the browser tab.</span>
        {ai && !readOnly && <SuggestButton ctx={ai} action="title" label="Suggest a title" pageText={text} onUse={(t) => { setV({ ...v, title: t }); setStatus({}); }} />}
      </label>
      <label className="pfield">Description
        <textarea rows={2} value={v.description} disabled={readOnly} onChange={(e) => { setV({ ...v, description: e.target.value }); setStatus({}); }} />
        <span className={`phint ${v.description.length > 160 ? "warn" : ""}`}>{v.description.length} of 160 characters. Shown under the title in search results.</span>
        {ai && !readOnly && <SuggestButton ctx={ai} action="seo-description" label="Write a search description" pageText={text} onUse={(t) => { setV({ ...v, description: t }); setStatus({}); }} />}
      </label>
      <label className="pfield">Address
        <input value={v.url} disabled={readOnly || isHome} onChange={(e) => { setV({ ...v, url: e.target.value }); setStatus({}); }} />
        <span className="phint">{isHome ? "The home page always lives at /." : v.url !== original.url ? `The old address ${original.url} will redirect here, and pages under it move too.` : "Changing it moves the page and adds a redirect from the old address."}</span>
      </label>
      {!readOnly && <SaveBar dirty={dirty} status={status} onSave={onSave} onReset={() => { setV(original); setStatus({}); }} />}
    </section>
  );
}

function Zone({ detail, zone, blocks, allow, max, readOnly, onChanged, onOpen, selectedBlock }: {
  detail: ItemDetail; zone: string; blocks: JObj[]; allow: string[]; max: number | null; readOnly: boolean; onChanged: () => void; onOpen?: (item: string) => void;
  selectedBlock?: string;
}) {
  const item = detail.item;
  const [adding, setAdding] = useState(false);
  const [removing, setRemoving] = useState<string | null>(null);
  const [status, setStatus] = useState<Status>({});
  const full = max != null && max > 0 && blocks.length >= max;

  const run = async (action: string, body: Record<string, unknown>, msg: string) => {
    setStatus({ busy: true });
    const r = await act(item.site, action, { item: item.id, ...body });
    setStatus(r.ok ? { msg } : failed(r));
    setRemoving(null);
    if (r.ok) onChanged();
  };

  return (
    <section className="ezone pzone">
      <h4>{zoneLabel(zone)} <span className="meta">{blocks.length}{max ? ` of ${max}` : ""} {blocks.length === 1 ? "block" : "blocks"}</span></h4>
      {blocks.length === 0 && <p className="note">No blocks yet.</p>}
      {blocks.map((b, i) => (
        <div key={`${b.id}-${detail.latest?.id}`} className="pblock">
          <BlockEditor site={item.site} itemId={item.id} zone={zone} index={i} block={b} readOnly={readOnly} onReload={onChanged} onOpen={onOpen}
            focus={!!selectedBlock && b.id === selectedBlock} />
          {!readOnly && (
            <div className="pblock-tools">
              {removing === b.id ? (
                <>
                  <span className="small">Remove this {b.type} block?</span>
                  <button className="btn danger sm" disabled={status.busy} onClick={() => run("remove_block", { blockId: b.id }, `Removed the ${b.type} block.`)}>Remove</button>
                  <button className="btn ghost sm" onClick={() => setRemoving(null)}>Keep it</button>
                </>
              ) : (
                <>
                  <button className="btn ghost sm" aria-label={`Move ${b.type} up`} title="Move up" disabled={i === 0 || status.busy}
                    onClick={() => run("move_block", { blockId: b.id, position: i - 1 }, `Moved the ${b.type} block up.`)}>↑</button>
                  <button className="btn ghost sm" aria-label={`Move ${b.type} down`} title="Move down" disabled={i === blocks.length - 1 || status.busy}
                    onClick={() => run("move_block", { blockId: b.id, position: i + 1 }, `Moved the ${b.type} block down.`)}>↓</button>
                  <button className="btn ghost sm" aria-label={`Remove ${b.type}`} title="Remove" disabled={status.busy} onClick={() => setRemoving(String(b.id))}>Remove</button>
                </>
              )}
            </div>
          )}
        </div>
      ))}
      {!readOnly && (
        <div className="pzone-foot">
          <button className="btn ghost sm" disabled={full || status.busy} onClick={() => setAdding(true)}>+ Add a block</button>
          {full && <span className="small muted">This zone holds {max} at most.</span>}
          {status.msg && <span className="ok small" role="status">{status.msg}</span>}
          {status.err && <span className="error small" role="alert">{status.err}{status.stepUp && <> <a href={status.stepUp} target="_blank" rel="noreferrer">Confirm it's you</a>, then try again.</>}</span>}
        </div>
      )}
      {adding && <AddBlock detail={detail} zone={zone} index={blocks.length} allow={allow} onClose={() => setAdding(false)}
        onAdded={(type) => { setAdding(false); setStatus({ msg: `Added a ${type} block.` }); onChanged(); }} />}
    </section>
  );
}

const zoneLabel = (z: string) => z.charAt(0).toUpperCase() + z.slice(1).replace(/[_-]/g, " ");

type Component = { key: string; name: string; status: string; allowedIn: string[] };

/** Pick a block type the zone allows, fill it in, then add it. Nothing is added until the form is valid, so no empty blocks land on the page. */
function AddBlock({ detail, zone, index, allow, onClose, onAdded }: {
  detail: ItemDetail; zone: string; index: number; allow: string[]; onClose: () => void; onAdded: (type: string) => void;
}) {
  const site = detail.item.site;
  const [list, setList] = useState<Component[] | null>(null);
  const [loadErr, setLoadErr] = useState("");
  const [type, setType] = useState<Component | null>(null);
  const [schema, setSchema] = useState<JObj | null>(null);
  const [value, setValue] = useState<JObj>({});
  const [problems, setProblems] = useState<Problem[]>([]);
  const [status, setStatus] = useState<Status>({});

  useEffect(() => {
    const q = new URLSearchParams({ site, zone, ...(detail.item.schema ? { page_schema: detail.item.schema } : {}) });
    api<Component[]>(`/api/components?${q}`).then((all) => {
      const open = allow.length === 0 || allow.includes("*");
      setList(all.filter((c) => c.status !== "deprecated" && (open || allow.includes(c.key))));
    }, (e) => setLoadErr((e as Error).message));
  }, [site, zone, detail.item.schema, allow.join(",")]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    if (!type) return;
    setSchema(null); setValue({}); setProblems([]); setStatus({});
    loadSchema(site, type.key).then((s) => setSchema(s.json ?? {}), (e) => setStatus({ err: `Couldn't load the ${type.name} form: ${(e as Error).message}` }));
  }, [site, type]);

  const onAdd = async () => {
    if (!type || !schema) return;
    const inline = prune(schema, value) as JObj ?? {};
    const found = validate(schema, inline);
    setProblems(found);
    if (found.length) { setStatus({ err: `Fix ${found.length === 1 ? "the field" : `${found.length} fields`} marked below first.` }); return; }
    setStatus({ busy: true });
    const r = await act(site, "add_block", { item: detail.item.id, zone, type: type.key, inline });
    if (r.ok) { onAdded(type.name); return; }
    const mapped = blockProblems(r.problems, zone, index);
    setProblems(mapped.fields);
    setStatus({ err: mapped.other.length ? `${r.error} ${mapped.other.join(" ")}` : r.error, stepUp: r.stepUp });
  };

  return (
    <div className="modal" onClick={onClose}>
      <div className="card wide" role="dialog" aria-label={`Add a block to ${zoneLabel(zone)}`} onClick={(e) => e.stopPropagation()}>
        <h2>{type ? `New ${type.name} block` : `Add a block to ${zoneLabel(zone)}`}</h2>
        <div className="scrolly">
          {loadErr && <p className="error">Couldn't load the block types: {loadErr}</p>}
          {!type && !list && !loadErr && <p className="muted small">Loading block types…</p>}
          {!type && list && list.length === 0 && <p className="note">This zone doesn't allow any block types yet. An Admin sets them on the {detail.item.schema} page type.</p>}
          {!type && list && list.length > 0 && (
            <div className="cards">
              {list.map((c) => (
                <button key={c.key} className="card-btn" onClick={() => setType(c)}><b>{c.name}</b><span className="small muted">{c.key}</span></button>
              ))}
            </div>
          )}
          {type && !schema && !status.err && <p className="muted small">Loading the {type.name} form…</p>}
          {type && schema && <SchemaForm schema={schema} value={value} onChange={(v) => { setValue(v); setStatus({}); }} site={site} errors={problems} search={studioSearch} browse={studioBrowse} upload={studioUpload} />}
        </div>
        <div className="actions">
          {type && <button className="btn pri" disabled={!schema || status.busy} onClick={onAdd}>{status.busy ? "Adding…" : "Add block"}</button>}
          {type && <button className="btn ghost" onClick={() => setType(null)}>Pick another type</button>}
          <button className="btn ghost" onClick={onClose}>Cancel</button>
          {status.err && <span className="error small" role="alert">{status.err}{status.stepUp && <> <a href={status.stepUp} target="_blank" rel="noreferrer">Confirm it's you</a>, then try again.</>}</span>}
        </div>
      </div>
    </div>
  );
}

// ------------------------------------------------------------------------------------------------------------------
// Review and submit: the path the page will take, the checks, the brief, a note, then Submit.
// ------------------------------------------------------------------------------------------------------------------

export function SubmitPanel({ detail, onAct, onTab, onAsk, onChanged }: {
  detail: ItemDetail; onAct: (action: string, body: Record<string, unknown>, done: string) => Promise<boolean>;
  onTab: (tab: "checks" | "changes" | "review") => void; onAsk?: (text: string) => void; onChanged: () => void;
}) {
  const item = detail.item;
  const review = detail.review ?? null;
  const path = review?.path ?? null;
  const checks = detail.checks ?? null;
  const missing = review?.briefMissing ?? [];
  const [note, setNote] = useState("");
  const errors = checks?.errors ?? 0;
  const live = detail.live;
  const ready = errors === 0 && missing.length === 0;
  const lite = path?.publish === "lite"; // Lite edition: goes live on submit, AI review is advice

  return (
    <div className="pad psubmit">
      <section>
        <h4>{lite ? "What happens when you publish" : "What happens when you submit"}</h4>
        {path ? <PathSteps path={path} /> : <p className="note">The review path isn't available for this page.</p>}
      </section>
      <section>
        <h4>Checks</h4>
        {!checks ? <p className="note">The checks didn't load. Open Checks to run them again.</p>
          : errors ? <p className="small"><span className="error">{errors} {errors === 1 ? "error stops" : "errors stop"} the submit.</span> <button className="btn ghost sm" onClick={() => onTab("checks")}>See the checks</button></p>
          : <p className="small ok">No errors{checks.warnings ? `, ${checks.warnings} ${checks.warnings === 1 ? "warning" : "warnings"}` : ""}. {checks.warnings ? <button className="btn ghost sm" onClick={() => onTab("checks")}>See the warnings</button> : null}</p>}
        <p className="small">{live ? <>Changes since the live version (v{live.versionNo}). <button className="btn ghost sm" onClick={() => onTab("changes")}>See what changed</button></> : "This page isn't live yet, so all of it is new."}</p>
      </section>
      <section>
        <h4>The brief {missing.length ? <em className="cnt warn">needs {missing.join(" and ").replace(/_/g, " ")}</em> : null}</h4>
        <p className="note">{lite ? "AI advice scores the page against the brief. Without the purpose and key points the page still publishes, with no advice."
          : path?.aiReview === false ? "This page skips AI review, so the brief only helps the approver." : "AI review checks the page against the brief, so it needs at least the purpose and the key points."}</p>
        <BriefForm detail={detail} onChanged={onChanged} />
        {onAsk && missing.length > 0 && (
          <button className="btn ghost sm" onClick={() => onAsk(`Help me write the brief for ${item.url ?? item.name}: ask me only what you can't tell from the page, then save it with set_brief.`)}>Write it with AI</button>
        )}
      </section>
      <section>
        <h4>{lite ? "Note for the history" : "Note for the reviewer"} <span className="meta">optional</span></h4>
        <textarea className="pnote" rows={3} value={note} onChange={(e) => setNote(e.target.value)} placeholder={lite ? "What changed and why." : "What changed and why, or anything they should look at first."} />
        <div className="esave">
          <button className="btn pri" disabled={!ready} onClick={async () => {
            const ok = await onAct("submit", { item: item.id, note: note.trim() || undefined },
              lite ? (path?.aiReview ? "Submitted. It goes live once the AI advice is in." : "Published.")
                : path?.aiReview === false ? "Submitted. It's waiting for an approver." : "Submitted. AI agents are reviewing it now.");
            if (ok) { setNote(""); onTab("review"); }
          }}>{lite ? "Publish" : "Submit"} v{detail.latest?.versionNo}</button>
          {!ready && <span className="small muted">{errors ? "Fix the errors first." : "Add the brief first."}</span>}
        </div>
      </section>
    </div>
  );
}

export function PathSteps({ path }: { path: ReviewPathView }) {
  return (
    <div className="ppath">
      <p className="small"><b>{path.name}</b>. {path.reason}</p>
      <ol>
        {path.steps.map((s, i) => <li key={i}><b>{s.label}</b> <span className="muted">{s.detail}</span></li>)}
      </ol>
    </div>
  );
}

function BriefForm({ detail, onChanged }: { detail: ItemDetail; onChanged: () => void }) {
  const brief: Brief = detail.review?.brief ?? {};
  const original = useMemo(() => ({
    purpose: brief.purpose ?? "", key_points: (brief.key_points ?? []).join("\n"), audience: brief.audience ?? "", call_to_action: brief.call_to_action ?? "",
  }), [brief.purpose, brief.key_points, brief.audience, brief.call_to_action]); // eslint-disable-line react-hooks/exhaustive-deps
  const [v, setV] = useState(original);
  const [status, setStatus] = useState<Status>({});
  useEffect(() => { setV(original); }, [original]);
  const dirty = (Object.keys(v) as Array<keyof typeof v>).some((k) => v[k] !== original[k]);
  const set = (k: keyof typeof v) => (e: { target: { value: string } }) => { setV({ ...v, [k]: e.target.value }); setStatus({}); };
  const readOnly = detail.latest?.state === "in_review";

  const onSave = async () => {
    // Merge patch: an emptied field is removed (null), key points replace the whole list.
    const text = (s: string) => (s.trim() ? s.trim() : null);
    const points = v.key_points.split("\n").map((x) => x.trim()).filter(Boolean);
    setStatus({ busy: true });
    const r = await act(detail.item.site, "set_brief", {
      item: detail.item.id,
      brief: { purpose: text(v.purpose), key_points: points.length ? points : null, audience: text(v.audience), call_to_action: text(v.call_to_action) },
    });
    if (!r.ok) { setStatus(failed(r)); return; }
    setStatus({ msg: "Brief saved." });
    onChanged();
  };

  return (
    <div className="pbrief">
      <label className="pfield">Purpose
        <textarea rows={2} value={v.purpose} disabled={readOnly} onChange={set("purpose")} placeholder="What should a reader do or know after this page?" />
      </label>
      <label className="pfield">Key points
        <textarea rows={3} value={v.key_points} disabled={readOnly} onChange={set("key_points")} placeholder="One per line" />
      </label>
      <label className="pfield">Audience <input value={v.audience} disabled={readOnly} onChange={set("audience")} /></label>
      <label className="pfield">Call to action <input value={v.call_to_action} disabled={readOnly} onChange={set("call_to_action")} /></label>
      {!readOnly && <SaveBar dirty={dirty} status={status} onSave={onSave} onReset={() => { setV(original); setStatus({}); }} />}
    </div>
  );
}

// ------------------------------------------------------------------------------------------------------------------
// New page: page type, title, where it lives and its address. Creates a draft and opens it.
// ------------------------------------------------------------------------------------------------------------------

type PageType = { key: string; name: string; status: string };

/** parent starts the page under that address (the MCP app's tree passes the page it was opened from); inline draws it in place, not over the screen. */
export function NewPageDialog({ site, parent: startParent = "/", inline = false, onCreated, onClose }: {
  site: string; parent?: string; inline?: boolean; onCreated: (id: string, title: string) => void; onClose: () => void;
}) {
  const [types, setTypes] = useState<PageType[] | null>(null);
  const [sections, setSections] = useState<Array<{ url: string; name: string }>>([]);
  const [loadErr, setLoadErr] = useState("");
  const [schema, setSchema] = useState("");
  const [title, setTitle] = useState("");
  const [parent, setParent] = useState(startParent);
  const [slug, setSlug] = useState("");
  const [slugEdited, setSlugEdited] = useState(false);
  const [description, setDescription] = useState("");
  const [status, setStatus] = useState<Status>({});

  useEffect(() => {
    const s = encodeURIComponent(site);
    api<PageType[]>(`/api/page-types?site=${s}`).then((all) => {
      const active = all.filter((t) => t.status === "active");
      setTypes(active);
      if (active.length === 1) setSchema(active[0].key);
    }, (e) => setLoadErr((e as Error).message));
    api<ContentList>(`/api/content?site=${s}&take=1`).then((c) => setSections(c.sections.filter((x) => x.url && x.url !== "/").map((x) => ({ url: x.url, name: x.name }))), () => setSections([]));
  }, [site]);

  const finalSlug = slugify(slugEdited ? slug : title);
  const url = addressFor(parent, finalSlug);
  const canCreate = !!schema && !!title.trim() && !!finalSlug && !status.busy;

  const onCreate = async () => {
    setStatus({ busy: true });
    const r = await act(site, "create_page", { schema, title: title.trim(), url, description: description.trim() });
    if (!r.ok) { setStatus(failed(r)); return; }
    const id = r.result?.data?.item?.id;
    if (!id) { setStatus({ err: "The page was created, but Studio couldn't open it. Find it in All content." }); return; }
    onCreated(id, title.trim());
  };

  const form = (
      <form className={inline ? "card inline" : "card"} role={inline ? undefined : "dialog"} aria-label="New page" onClick={(e) => e.stopPropagation()} onSubmit={(e) => { e.preventDefault(); if (canCreate) void onCreate(); }}>
        <h2>New page</h2>
        {loadErr && <p className="error small">Couldn't load the page types: {loadErr}</p>}
        <label>Page type
          <select value={schema} onChange={(e) => setSchema(e.target.value)} required>
            <option value="" disabled>{types ? "Pick a page type" : "Loading…"}</option>
            {(types ?? []).map((t) => <option key={t.key} value={t.key}>{t.name}</option>)}
          </select>
        </label>
        <label>Title
          <input value={title} onChange={(e) => { setTitle(e.target.value); setStatus({}); }} required autoFocus />
        </label>
        <label>Lives under
          <select value={parent} onChange={(e) => { setParent(e.target.value); setStatus({}); }}>
            <option value="/">The top level (/)</option>
            {startParent !== "/" && !sections.some((s) => s.url === startParent) && <option value={startParent}>{startParent}</option>}
            {sections.map((s) => <option key={s.url} value={s.url}>{s.name} ({s.url})</option>)}
          </select>
        </label>
        <label>Address
          <input value={slugEdited ? slug : finalSlug} onChange={(e) => { setSlug(e.target.value.toLowerCase().replace(/[^a-z0-9-]+/g, "-")); setSlugEdited(true); setStatus({}); }} required />
          <span className="phint">The page will be at {url}</span>
        </label>
        <label>Description <span className="meta">optional</span>
          <textarea rows={2} value={description} onChange={(e) => setDescription(e.target.value)} />
          <span className={`phint ${description.length > 160 ? "warn" : ""}`}>{description.length} of 160 characters.</span>
        </label>
        {status.err && <p className="error small" role="alert">{status.err}{status.stepUp && <> <a href={status.stepUp} target="_blank" rel="noreferrer">Confirm it's you</a>, then try again.</>}</p>}
        <p className="note">It starts as a draft. Nobody sees it until it's approved.</p>
        <div className="actions">
          <button className="btn pri" disabled={!canCreate}>{status.busy ? "Creating…" : "Create draft"}</button>
          <button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
        </div>
      </form>
  );
  return inline ? form : <div className="modal" onClick={onClose}>{form}</div>;
}

// ------------------------------------------------------------------------------------------------------------------
// New folder: a section pages can live under (create_section), at the top level or under a page or folder.
// ------------------------------------------------------------------------------------------------------------------

export function NewFolderDialog({ site, parent: startParent = "/", onCreated, onClose }: {
  site: string; parent?: string; onCreated: (url: string) => void; onClose: () => void;
}) {
  const [sections, setSections] = useState<Array<{ url: string; name: string }>>([]);
  const [name, setName] = useState("");
  const [parent, setParent] = useState(startParent);
  const [slug, setSlug] = useState("");
  const [slugEdited, setSlugEdited] = useState(false);
  const [status, setStatus] = useState<Status>({});
  useEffect(() => {
    api<ContentList>(`/api/content?site=${encodeURIComponent(site)}&take=1`)
      .then((c) => setSections(c.sections.filter((x) => x.url && x.url !== "/").map((x) => ({ url: x.url, name: x.name }))), () => setSections([]));
  }, [site]);
  const finalSlug = slugify(slugEdited ? slug : name);
  const url = addressFor(parent, finalSlug);
  const canCreate = !!name.trim() && !!finalSlug && !status.busy;

  const onCreate = async () => {
    setStatus({ busy: true });
    const r = await act(site, "create_section", { parent: parent === "/" ? "/web" : parent, slug: finalSlug, name: name.trim() });
    if (!r.ok) { setStatus(failed(r)); return; }
    onCreated(url);
  };

  return (
    <div className="modal" onClick={onClose}>
      <form className="card" role="dialog" aria-label="New folder" onClick={(e) => e.stopPropagation()} onSubmit={(e) => { e.preventDefault(); if (canCreate) void onCreate(); }}>
        <h2>New folder</h2>
        <p className="note">A folder groups pages under one address, like /guides. It has no page of its own until you add one.</p>
        <label>Name
          <input value={name} onChange={(e) => { setName(e.target.value); setStatus({}); }} required autoFocus />
        </label>
        <label>Lives under
          <select value={parent} onChange={(e) => { setParent(e.target.value); setStatus({}); }}>
            <option value="/">The top level (/)</option>
            {startParent !== "/" && !sections.some((s) => s.url === startParent) && <option value={startParent}>{startParent}</option>}
            {sections.map((s) => <option key={s.url} value={s.url}>{s.name} ({s.url})</option>)}
          </select>
        </label>
        <label>Address
          <input value={slugEdited ? slug : finalSlug} onChange={(e) => { setSlug(e.target.value.toLowerCase().replace(/[^a-z0-9-]+/g, "-")); setSlugEdited(true); setStatus({}); }} required />
          <span className="phint">The folder will be at {url}</span>
        </label>
        {status.err && <p className="error small" role="alert">{status.err}{status.stepUp && <> <a href={status.stepUp} target="_blank" rel="noreferrer">Confirm it's you</a>, then try again.</>}</p>}
        <div className="actions">
          <button className="btn pri" disabled={!canCreate}>{status.busy ? "Creating…" : "Create folder"}</button>
          <button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
        </div>
      </form>
    </div>
  );
}

// ------------------------------------------------------------------------------------------------------------------
// New shared item: pick a content type, name it, fill its fields, then create_item makes a draft under /data/{type}/.
// ------------------------------------------------------------------------------------------------------------------

type SchemaRow = { key: string; name: string; kind: string; status: string };

export function NewItemDialog({ site, onCreated, onClose }: { site: string; onCreated: (id: string, name: string) => void; onClose: () => void }) {
  const [types, setTypes] = useState<SchemaRow[] | null>(null);
  const [loadErr, setLoadErr] = useState("");
  const [type, setType] = useState<SchemaRow | null>(null);
  const [schema, setSchema] = useState<JObj | null>(null);
  const [name, setName] = useState("");
  const [value, setValue] = useState<JObj>({});
  const [problems, setProblems] = useState<Problem[]>([]);
  const [status, setStatus] = useState<Status>({});

  useEffect(() => {
    api<SchemaRow[]>(`/api/schemas?site=${encodeURIComponent(site)}`).then(
      (all) => setTypes(all.filter((t) => (t.kind === "content" || t.kind === "component") && t.status !== "deprecated").sort((a, b) => a.name.localeCompare(b.name))),
      (e) => setLoadErr((e as Error).message));
  }, [site]);
  useEffect(() => {
    if (!type) return;
    setSchema(null); setValue({}); setProblems([]); setStatus({});
    loadSchema(site, type.key).then((s) => setSchema(s.json ?? {}), (e) => setStatus({ err: `Couldn't load the ${type.name} form: ${(e as Error).message}` }));
  }, [site, type]);

  const onCreate = async () => {
    if (!type || !schema) return;
    if (!name.trim()) { setStatus({ err: "Give it a name, so you can find it later." }); return; }
    const fields = (prune(schema, value) as JObj) ?? {};
    const found = validate(schema, fields);
    setProblems(found);
    if (found.length) { setStatus({ err: `Fix ${found.length === 1 ? "the field" : `${found.length} fields`} marked below first.` }); return; }
    setStatus({ busy: true });
    const r = await act(site, "create_item", { schema: type.key, name: name.trim(), fields });
    if (!r.ok) { setProblems(r.problems ?? []); setStatus(failed(r)); return; }
    const id = r.result?.data?.item?.id ?? r.result?.data?.id;
    if (!id) { setStatus({ err: "The item was created, but Studio couldn't open it. Find it under Shared content." }); return; }
    onCreated(id, name.trim());
  };

  return (
    <div className="modal" onClick={onClose}>
      <div className="card wide" role="dialog" aria-label="New shared item" onClick={(e) => e.stopPropagation()}>
        <h2>{type ? `New ${type.name}` : "New shared item"}</h2>
        <div className="scrolly">
          {loadErr && <p className="error">Couldn't load the content types: {loadErr}</p>}
          {!type && !types && !loadErr && <p className="muted small">Loading content types…</p>}
          {!type && types && types.length === 0 && <p className="note">This site has no shared content types yet. A Developer adds them on Content types.</p>}
          {!type && types && types.length > 0 && (
            <>
              <p className="note">Shared content is written once and used on many pages, like an author, a series or a call to action.</p>
              <div className="cards">
                {types.map((t) => <button key={t.key} className="card-btn" onClick={() => setType(t)}><b>{t.name}</b><span className="small muted">{t.kind === "component" ? "Block" : "Content"} · {t.key}</span></button>)}
              </div>
            </>
          )}
          {type && (
            <label className="pfield">Name
              <input value={name} onChange={(e) => { setName(e.target.value); setStatus({}); }} autoFocus placeholder={`e.g. the ${type.name.toLowerCase()}'s title`} />
              <span className="phint">How it's listed in Shared content and in pickers.</span>
            </label>
          )}
          {type && !schema && !status.err && <p className="muted small">Loading the {type.name} form…</p>}
          {type && schema && <SchemaForm schema={schema} value={value} onChange={(v) => { setValue(v); setStatus({}); }} site={site} errors={problems} search={studioSearch} browse={studioBrowse} upload={studioUpload} />}
        </div>
        <div className="actions">
          {type && <button className="btn pri" disabled={!schema || status.busy} onClick={() => void onCreate()}>{status.busy ? "Creating…" : "Create draft"}</button>}
          {type && <button className="btn ghost" onClick={() => setType(null)}>Pick another type</button>}
          <button className="btn ghost" onClick={onClose}>Cancel</button>
          {status.err && <span className="error small" role="alert">{status.err}{status.stepUp && <> <a href={status.stepUp} target="_blank" rel="noreferrer">Confirm it's you</a>, then try again.</>}</span>}
        </div>
      </div>
    </div>
  );
}
