/**
 * Content types: every type on the site (pages, shared content, blocks, media) and its fields, in an author's words. An author asks
 * for a field (request_schema), and the site's Developers see the requests here. A Developer adds a field: Save as draft
 * (save_schema_draft) shows what it changes and how many items use the type, then Make it live (promote_schema). ProofCMS checks
 * every step and decides who may do it; nothing here runs a model.
 */
import { useCallback, useEffect, useMemo, useState } from "react";
import { api, runAction } from "./api";
import { FIELD_KINDS, fieldKeyProblem, fieldRows, withField, zoneRows, type FieldKindKey, type NewField } from "./contentTypes";
import { loadSchemaFresh } from "./schema-form/EditPanel";
import type { JObj } from "./schema-form/validate";

type TypeRow = { key: string; name: string; kind: string; status: string; version?: number | null; extends?: string | null };
type Request = { id: string; summary: string; detail?: string | null; status: string; createdAt: string };
type Impact = { breaking: boolean; changes: string[]; itemsUsingSchema: number };

const KIND_ORDER = ["page", "content", "component", "media"];
const KIND_LABEL: Record<string, string> = { page: "Page types", content: "Shared content", component: "Blocks", media: "Media" };

export function ContentTypes({ site, canEdit }: { site: string; canEdit: boolean }) {
  const [types, setTypes] = useState<TypeRow[] | null>(null);
  const [err, setErr] = useState("");
  const [open, setOpen] = useState<string | null>(null);
  const [requests, setRequests] = useState<Request[] | null>(null);
  const [tick, setTick] = useState(0);

  useEffect(() => {
    setTypes(null); setErr("");
    api<TypeRow[]>(`/api/schemas?site=${encodeURIComponent(site)}`).then((all) => {
      const list = all.filter((t) => t.status !== "deprecated").sort((a, b) => KIND_ORDER.indexOf(a.kind) - KIND_ORDER.indexOf(b.kind) || a.name.localeCompare(b.name));
      setTypes(list);
      setOpen((o) => o ?? list[0]?.key ?? null);
    }, (e) => setErr((e as Error).message));
  }, [site, tick]);
  const loadRequests = useCallback(() => {
    if (!canEdit) return;
    api<Request[]>(`/api/schema-requests?site=${encodeURIComponent(site)}`).then((r) => setRequests(Array.isArray(r) ? r : []), () => setRequests(null));
  }, [site, canEdit]);
  useEffect(loadRequests, [loadRequests]);

  const groups = useMemo(() => KIND_ORDER.map((k) => [k, (types ?? []).filter((t) => t.kind === k)] as const).filter(([, l]) => l.length), [types]);
  const current = types?.find((t) => t.key === open) ?? null;

  return (
    <div className="home types">
      <div className="home-head"><h2 className="grow">Content types</h2></div>
      <div className="scrolly home-body">
        <p className="muted">{canEdit
          ? "Each type's fields. Add a field, check what it changes, then make it live. Authors' requests for fields wait here."
          : "Each type's fields, as the editor shows them. When a field you need is missing, ask for it and a Developer adds it."}</p>
        {err && <p className="error">{err}</p>}
        {canEdit && requests && requests.length > 0 && <Requests site={site} requests={requests} onChanged={loadRequests} />}
        {!types && !err && <p className="muted">Loading…</p>}
        {types && (
          <div className="types-grid">
            <nav className="types-list" aria-label="Content types">
              {groups.map(([kind, list]) => (
                <div key={kind}>
                  <div className="side-group">{KIND_LABEL[kind] ?? kind}</div>
                  {list.map((t) => (
                    <button key={t.key} className={t.key === open ? "on" : ""} aria-current={t.key === open ? "true" : undefined} onClick={() => setOpen(t.key)}>
                      <span className="grow">{t.name}</span>{t.status === "draft" && <em className="cnt warn">draft</em>}
                    </button>
                  ))}
                </div>
              ))}
            </nav>
            {current && <TypeDetail key={`${current.key}-${tick}`} site={site} type={current} canEdit={canEdit} onChanged={() => setTick((n) => n + 1)} />}
          </div>
        )}
      </div>
    </div>
  );
}

function Requests({ site, requests, onChanged }: { site: string; requests: Request[]; onChanged: () => void }) {
  const [busy, setBusy] = useState<string | null>(null);
  const [err, setErr] = useState("");
  const resolve = async (r: Request, declined: boolean) => {
    setBusy(r.id); setErr("");
    const out = await runAction(site, "resolve_schema_request", { request: r.id, declined, resolution: declined ? "Declined in Studio." : "Done in Studio." });
    setBusy(null);
    if (!out.ok) { setErr(out.error); return; }
    onChanged();
  };
  return (
    <section className="proof-sec">
      <h3>Requests from authors <span className="cnt">{requests.length}</span></h3>
      {err && <p className="error small">{err}</p>}
      <ul className="types-req">
        {requests.map((r) => (
          <li key={r.id}>
            <span className="grow"><b>{r.summary}</b>{r.detail && <small>{r.detail}</small>}<small className="muted">{new Date(r.createdAt).toLocaleDateString()}</small></span>
            <button className="btn ghost sm" disabled={busy === r.id} onClick={() => void resolve(r, false)}>Mark done</button>
            <button className="btn ghost sm" disabled={busy === r.id} onClick={() => void resolve(r, true)}>Decline</button>
          </li>
        ))}
      </ul>
    </section>
  );
}

function TypeDetail({ site, type, canEdit, onChanged }: { site: string; type: TypeRow; canEdit: boolean; onChanged: () => void }) {
  const [json, setJson] = useState<JObj | null>(null);
  const [err, setErr] = useState("");
  const [mode, setMode] = useState<"none" | "ask" | "add">("none");
  useEffect(() => {
    loadSchemaFresh(site, type.key).then((s) => setJson(s.json ?? {}), (e) => setErr((e as Error).message));
  }, [site, type.key]);
  const rows = useMemo(() => fieldRows(json), [json]);
  const zones = useMemo(() => zoneRows(json), [json]);
  const extendsPackage = !!json && typeof json["x-extends"] === "object";

  return (
    <section className="types-detail">
      <h3>{type.name} <span className="meta">{type.key} · {KIND_LABEL[type.kind] ?? type.kind}{type.version ? ` · v${type.version}` : ""}</span></h3>
      {extendsPackage && <p className="small muted">Built on a package's type. Fields the site added are marked “added”; the package's own fields come with the package.</p>}
      {err && <p className="error small">{err}</p>}
      {!json && !err && <p className="muted small">Loading the fields…</p>}
      {json && (
        <table className="ac-table compact">
          <thead><tr><th>Field</th><th>Kind</th><th>Required</th><th>Help shown to authors</th></tr></thead>
          <tbody>
            {rows.map((r) => (
              <tr key={r.key}>
                <td><b>{r.label}</b><small>{r.key}{extendsPackage && r.own ? " · added" : ""}</small></td>
                <td>{r.kind}</td>
                <td>{r.required ? "Yes" : ""}</td>
                <td className="small">{r.help}</td>
              </tr>
            ))}
            {rows.length === 0 && <tr><td colSpan={4} className="muted">No fields of its own{zones.length ? "; its content goes in the zones below." : "."}</td></tr>}
          </tbody>
        </table>
      )}
      {zones.length > 0 && (
        <div className="types-zones">
          <h4>Zones</h4>
          <ul>{zones.map((z) => <li key={z.zone}><b>{z.zone}</b> <span className="small muted">{z.allow.length ? z.allow.join(", ") : "any block"}{z.max ? ` · up to ${z.max}` : ""}</span></li>)}</ul>
        </div>
      )}
      <div className="actions flat">
        {canEdit && json && <button className={`btn ${mode === "add" ? "" : "pri"}`} onClick={() => setMode(mode === "add" ? "none" : "add")}>{mode === "add" ? "Close" : "+ Add a field"}</button>}
        <button className="btn ghost" onClick={() => setMode(mode === "ask" ? "none" : "ask")}>{mode === "ask" ? "Close" : "Ask for a field"}</button>
      </div>
      {mode === "ask" && <AskForField site={site} type={type} onDone={() => setMode("none")} />}
      {mode === "add" && json && <AddField site={site} type={type} json={json} onDone={() => { setMode("none"); onChanged(); }} />}
    </section>
  );
}

function AskForField({ site, type, onDone }: { site: string; type: TypeRow; onDone: () => void }) {
  const [summary, setSummary] = useState("");
  const [detail, setDetail] = useState("");
  const [status, setStatus] = useState<{ busy?: boolean; ok?: string; err?: string }>({});
  const send = async () => {
    setStatus({ busy: true });
    const r = await runAction(site, "request_schema", { summary: `${type.name}: ${summary.trim()}`, detail: detail.trim() || undefined });
    if (!r.ok) { setStatus({ err: r.error }); return; }
    setStatus({ ok: "Sent to the site's Developers. They'll see it on this screen." });
    setSummary(""); setDetail("");
    setTimeout(onDone, 2500);
  };
  return (
    <form className="types-form" onSubmit={(e) => { e.preventDefault(); if (summary.trim()) void send(); }}>
      <label className="pfield">What's missing, in one line
        <input value={summary} onChange={(e) => { setSummary(e.target.value); setStatus({}); }} placeholder="e.g. a difficulty level on each post" autoFocus />
      </label>
      <label className="pfield">Example and detail <span className="meta">optional</span>
        <textarea rows={3} value={detail} onChange={(e) => setDetail(e.target.value)} placeholder="What you'd put in it, and where it should show" />
      </label>
      <div className="esave">
        <button className="btn pri" disabled={!summary.trim() || status.busy}>{status.busy ? "Sending…" : "Send request"}</button>
        {status.ok && <span className="ok small" role="status">{status.ok}</span>}
        {status.err && <span className="error small" role="alert">{status.err}</span>}
      </div>
    </form>
  );
}

function AddField({ site, type, json, onDone }: { site: string; type: TypeRow; json: JObj; onDone: () => void }) {
  const [f, setF] = useState<NewField>({ key: "", label: "", kind: "text", required: false, help: "", choices: "", itemType: "" });
  const [keyEdited, setKeyEdited] = useState(false);
  const [contentTypes, setContentTypes] = useState<TypeRow[]>([]);
  const [saved, setSaved] = useState<{ impact: Impact; version: number } | null>(null);
  const [acceptBreaking, setAcceptBreaking] = useState(false);
  const [status, setStatus] = useState<{ busy?: boolean; ok?: string; err?: string; stepUp?: string }>({});
  useEffect(() => {
    if (f.kind !== "item" || contentTypes.length) return;
    api<TypeRow[]>(`/api/schemas?site=${encodeURIComponent(site)}&kind=content`).then(setContentTypes, () => setContentTypes([]));
  }, [f.kind, site, contentTypes.length]);
  const key = keyEdited ? f.key : f.label.trim().toLowerCase().replace(/[^a-z0-9]+/g, "_").replace(/^_+|_+$/g, "").replace(/^(\d)/, "f_$1");
  const keyProblem = fieldKeyProblem(key, json);
  const set = (patch: Partial<NewField>) => { setF({ ...f, ...patch }); setStatus({}); setSaved(null); };

  const save = async () => {
    if (keyProblem) { setStatus({ err: keyProblem }); return; }
    if (f.kind === "choice" && !(f.choices ?? "").split(/[\n,]/).some((s) => s.trim())) { setStatus({ err: "List at least one choice." }); return; }
    setStatus({ busy: true });
    const r = await runAction(site, "save_schema_draft", { key: type.key, name: type.name, kind: type.kind, json: withField(json, { ...f, key }) });
    if (!r.ok) { setStatus({ err: r.error, stepUp: r.stepUp }); return; }
    const d = r.result?.data ?? {};
    setSaved({ impact: d.impact ?? { breaking: false, changes: [], itemsUsingSchema: 0 }, version: d.versionNo ?? 0 });
    setStatus({ ok: "Saved as a draft. Nothing changes for authors until it's live." });
  };
  const promote = async () => {
    setStatus({ busy: true });
    const r = await runAction(site, "promote_schema", { key: type.key, acceptBreaking });
    if (!r.ok) { setStatus({ err: r.error, stepUp: r.stepUp }); return; }
    setStatus({ ok: `${f.label || key} is live on ${type.name}. Authors see it in the editor now.` });
    setTimeout(onDone, 1500);
  };

  return (
    <div className="types-form">
      <div className="types-row">
        <label className="pfield">Label
          <input value={f.label} onChange={(e) => set({ label: e.target.value })} placeholder="e.g. Reading time" autoFocus />
        </label>
        <label className="pfield">Key
          <input value={key} onChange={(e) => { setKeyEdited(true); set({ key: e.target.value }); }} />
          <span className={`phint ${keyProblem && key ? "warn" : ""}`}>{key ? keyProblem ?? "Stored under this name; it can't change once items use it." : "Made from the label."}</span>
        </label>
      </div>
      <label className="pfield">Kind
        <select value={f.kind} onChange={(e) => set({ kind: e.target.value as FieldKindKey })}>
          {FIELD_KINDS.map(([k, l]) => <option key={k} value={k}>{l}</option>)}
        </select>
      </label>
      {f.kind === "choice" && (
        <label className="pfield">Choices <span className="meta">one per line, or separated by commas</span>
          <textarea rows={3} value={f.choices} onChange={(e) => set({ choices: e.target.value })} />
        </label>
      )}
      {f.kind === "item" && (
        <label className="pfield">Which shared content
          <select value={f.itemType} onChange={(e) => set({ itemType: e.target.value })}>
            <option value="">Any shared content</option>
            {contentTypes.map((t) => <option key={t.key} value={t.key}>{t.name}</option>)}
          </select>
        </label>
      )}
      <label className="pfield">Help for authors <span className="meta">optional</span>
        <input value={f.help} onChange={(e) => set({ help: e.target.value })} placeholder="Shown beside the field in the editor" />
      </label>
      <label className="ftoggle"><input type="checkbox" checked={f.required} onChange={(e) => set({ required: e.target.checked })} /> Required</label>
      {f.required && <p className="small warn">A required field makes every existing {type.name} need it before its next save; ProofCMS counts this as a breaking change.</p>}
      {saved && (
        <div className={`types-impact ${saved.impact.breaking ? "warn" : ""}`} role="status">
          <b>{saved.impact.breaking ? "Breaking change" : "Safe to make live"}</b>
          <span className="small">{saved.impact.itemsUsingSchema} {saved.impact.itemsUsingSchema === 1 ? "item uses" : "items use"} {type.name}.</span>
          {saved.impact.changes.length > 0 && <ul className="small">{saved.impact.changes.map((c, i) => <li key={i}>{c}</li>)}</ul>}
          {saved.impact.breaking && <label className="ftoggle small"><input type="checkbox" checked={acceptBreaking} onChange={(e) => setAcceptBreaking(e.target.checked)} /> I understand existing items will need updating</label>}
        </div>
      )}
      <div className="esave">
        {!saved
          ? <button className="btn pri" disabled={status.busy || !!keyProblem} onClick={() => void save()}>{status.busy ? "Saving…" : "Save as draft"}</button>
          : <button className="btn pri" disabled={status.busy || (saved.impact.breaking && !acceptBreaking)} onClick={() => void promote()}>{status.busy ? "Working…" : "Make it live"}</button>}
        {status.ok && <span className="ok small" role="status">{status.ok}</span>}
        {status.err && <span className="error small" role="alert">{status.err}{status.stepUp && <> <a href={status.stepUp} target="_blank" rel="noreferrer">Confirm it's you</a>, then try again.</>}</span>}
      </div>
    </div>
  );
}
