import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { api, type ContentList, type ContentRow, type ContentStatus } from "./api";

// ------------------------------------------------------------------------------------------------------------------
// Author home: "My work" (only pages that need something from you) and "All content" (every page, with filters).
// Both read ProofCMS directly (my_work and list_content), so they work with no AI key.
// ------------------------------------------------------------------------------------------------------------------

type HomeTab = "mine" | "all";
type ListView = "list" | "sections";
type Filters = { q: string; schema: string; status: string; editedBy: string; section: string; sort: string };

const NO_FILTERS: Filters = { q: "", schema: "", status: "", editedBy: "", section: "", sort: "edited" };
const PAGE = 50;
const STATUS_OPTIONS: Array<[ContentStatus, string]> = [
  ["live", "Live"], ["edits", "Live, with edits"], ["draft", "Draft, not live"], ["pending", "Awaiting approval"], ["changes", "Changes requested"],
];
const SORTS: Array<[string, string]> = [["edited", "Last edited"], ["title", "Title, A to Z"], ["address", "Address"]];
/** Status chip colours, shared with the navigator's dots and badges. */
const CHIP: Record<string, string> = { live: "live", edits: "livedraft", draft: "draft", pending: "review", review: "review", changes: "returned", returned: "returned" };

type WorkRow = { id: string; title: string; url?: string | null; path: string; schema?: string | null; status: string; label: string; meta: string; note?: string };

export function ContentHome({ site, work, tick, aiReady, search, top, extra, onOpen, onChat, onNew }: {
  site: string; work: any; tick: number; aiReady: boolean; search?: { q: string; n: number } | null; top?: ReactNode; extra?: ReactNode;
  onOpen: (id: string, name: string) => void; onChat: () => void; onNew?: () => void;
}) {
  const [tab, setTab] = useState<HomeTab>(() => (readStore("studio.home") as HomeTab) || "mine");
  useEffect(() => { if (search) setTab("all"); }, [search]);
  const [overview, setOverview] = useState<ContentList | null>(null);
  useEffect(() => { writeStore("studio.home", tab); }, [tab]);
  // One small call for the tab count and the filter options (every page type, editor and section on the site).
  useEffect(() => {
    if (!site) return;
    api<ContentList>(`/api/content?site=${encodeURIComponent(site)}&take=1`).then(setOverview).catch(() => setOverview(null));
  }, [site, tick]);

  const groups = useMemo(() => workGroups(work?.work), [work]);
  const mineCount = groups.reduce((n, [, , rows]) => n + rows.length, 0);
  const others = overview ? Math.max(0, overview.total - new Set(groups.flatMap(([, , rows]) => rows.map((r) => r.id))).size) : null;

  return (
    <div className="home">
      {top}
      <div className="home-head">
        <div className="tabs3 home-tabs" role="tablist" aria-label="Pages">
          <button role="tab" aria-selected={tab === "mine"} className={tab === "mine" ? "on" : ""} onClick={() => setTab("mine")}>
            My work · {mineCount}
          </button>
          <button role="tab" aria-selected={tab === "all"} className={tab === "all" ? "on" : ""} onClick={() => setTab("all")}>
            All content{overview ? ` · ${overview.total}` : ""}
          </button>
        </div>
        <span className="sp" />
        {aiReady && <button className="btn ghost" onClick={onChat}>Chat with AI</button>}
        {onNew && <button className="btn pri" onClick={onNew}>New page</button>}
      </div>
      {tab === "mine"
        ? <MyWork groups={groups} others={others} extra={extra} onOpen={onOpen} onAll={() => setTab("all")} />
        : <AllContent site={site} tick={tick} overview={overview} search={search} onOpen={onOpen} />}
    </div>
  );
}

function MyWork({ groups, others, extra, onOpen, onAll }: {
  groups: Array<[string, string, WorkRow[]]>; others: number | null; extra?: ReactNode; onOpen: (id: string, name: string) => void; onAll: () => void;
}) {
  const any = groups.some(([, , rows]) => rows.length > 0);
  return (
    <div className="scrolly home-body">
      {!any && <p className="home-empty">Nothing needs you right now. All content has every page.</p>}
      {groups.map(([name, cls, rows]) => rows.length > 0 && (
        <section key={name} className="home-group">
          <h3 className={`g-${cls}`}>{name} <span className="muted">{rows.length}</span></h3>
          {rows.map((r) => <PageRow key={r.id + r.status} row={r} onOpen={onOpen} />)}
        </section>
      ))}
      {extra}
      {others !== null && others > 0 && (
        <div className="home-card">
          <span>Only pages that need something from you show here. The other {others} {others === 1 ? "is" : "are"} in All content.</span>
          <button className="btn ghost" onClick={onAll}>Open All content</button>
        </div>
      )}
    </div>
  );
}

function AllContent({ site, tick, overview, search, onOpen }: {
  site: string; tick: number; overview: ContentList | null; search?: { q: string; n: number } | null; onOpen: (id: string, name: string) => void;
}) {
  const [f, setF] = useState<Filters>(NO_FILTERS);
  const [q, setQ] = useState("");
  const [view, setView] = useState<ListView>(() => (readStore("studio.allView") as ListView) || "list");
  const [list, setList] = useState<ContentList | null>(null);
  const [rows, setRows] = useState<ContentRow[]>([]);
  const [error, setError] = useState("");
  const [loading, setLoading] = useState(false);
  const [closed, setClosed] = useState<Record<string, boolean>>({});
  const seq = useRef(0);
  useEffect(() => { writeStore("studio.allView", view); }, [view]);
  useEffect(() => { setF(NO_FILTERS); setQ(""); }, [site]);
  useEffect(() => { if (search) setQ(search.q); }, [search]);
  // The search box waits for a pause in typing; the other filters apply at once.
  useEffect(() => { const t = setTimeout(() => setF((x) => (x.q === q.trim() ? x : { ...x, q: q.trim() })), 250); return () => clearTimeout(t); }, [q]);

  const load = async (skip: number) => {
    if (!site) return;
    const n = ++seq.current;
    setLoading(true);
    setError("");
    const qs = new URLSearchParams({ site, sort: f.sort, skip: String(skip), take: String(PAGE) });
    if (f.q) qs.set("q", f.q);
    if (f.schema) qs.set("schema", f.schema);
    if (f.status) qs.set("status", f.status);
    if (f.editedBy) qs.set("edited_by", f.editedBy);
    if (f.section) qs.set("section", f.section);
    try {
      const res = await api<ContentList>(`/api/content?${qs}`);
      if (n !== seq.current) return;
      setList(res);
      setRows((old) => (skip === 0 ? res.rows : [...old, ...res.rows]));
    } catch (e) {
      if (n === seq.current) setError((e as Error).message);
    } finally {
      if (n === seq.current) setLoading(false);
    }
  };
  useEffect(() => { void load(0); }, [site, tick, f]); // eslint-disable-line react-hooks/exhaustive-deps

  const set = (k: keyof Filters) => (e: { target: { value: string } }) => setF((x) => ({ ...x, [k]: e.target.value }));
  const filtered = !!(f.q || f.schema || f.status || f.editedBy || f.section);
  const clear = () => { setQ(""); setF((x) => ({ ...NO_FILTERS, sort: x.sort })); };
  const bySection = useMemo(() => {
    const m = new Map<string, ContentRow[]>();
    for (const r of rows) m.set(r.section, [...(m.get(r.section) ?? []), r]);
    return (list?.sections ?? []).filter((s) => m.has(s.key)).map((s) => ({ ...s, rows: m.get(s.key)! }));
  }, [rows, list]);
  const o = overview ?? list;

  return (
    <div className="all">
      <div className="all-bar">
        <input type="search" className="all-search" placeholder="Search by title or address" aria-label="Search by title or address"
          value={q} onChange={(e) => setQ(e.target.value)} />
        <div className="seg sm" role="group" aria-label="View">
          <button className={view === "list" ? "on" : ""} onClick={() => setView("list")}>List</button>
          <button className={view === "sections" ? "on" : ""} onClick={() => setView("sections")}>By section</button>
        </div>
      </div>
      <div className="all-filters">
        <label>Page type
          <select value={f.schema} onChange={set("schema")}>
            <option value="">Any type</option>
            {(o?.schemas ?? []).map((s) => <option key={s.value} value={s.value}>{s.label}</option>)}
          </select>
        </label>
        <label>Status
          <select value={f.status} onChange={set("status")}>
            <option value="">Any status</option>
            {STATUS_OPTIONS.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
          </select>
        </label>
        <label>Last edited by
          <select value={f.editedBy} onChange={set("editedBy")}>
            <option value="">Anyone</option>
            {(o?.editors ?? []).map((s) => <option key={s.value} value={s.value}>{s.label}</option>)}
          </select>
        </label>
        <label>Section
          <select value={f.section} onChange={set("section")}>
            <option value="">Any section</option>
            {(o?.sections ?? []).map((s) => <option key={s.key || "/"} value={s.key || "/"}>{s.name}</option>)}
          </select>
        </label>
        <label>Sort by
          <select value={f.sort} onChange={set("sort")}>
            {SORTS.map(([v, l]) => <option key={v} value={v}>{l}</option>)}
          </select>
        </label>
        {filtered && <button className="chip" onClick={clear}>Clear filters</button>}
      </div>
      <div className="scrolly home-body">
        {error && <p className="note error">{error}</p>}
        {list && (
          <p className="note all-count" aria-live="polite">
            Showing {rows.length} of {list.matched} page{list.matched === 1 ? "" : "s"}{filtered && list.matched !== list.total ? ` (${list.total} in all)` : ""}
          </p>
        )}
        {list && list.matched === 0 && <p className="home-empty">No pages match. Try fewer filters.</p>}
        {view === "list"
          ? rows.map((r) => <PageRow key={r.itemId} row={contentRow(r)} onOpen={onOpen} />)
          : bySection.map((s) => {
              const isClosed = closed[s.key];
              return (
                <section key={s.key || "/"} className="home-group">
                  <button className="sec-head" aria-expanded={!isClosed} onClick={() => setClosed((c) => ({ ...c, [s.key]: !isClosed }))}>
                    <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true"><path d={isClosed ? "M3 1l4 4-4 4" : "M1 3l4 4 4-4"} fill="none" stroke="currentColor" strokeWidth="1.6" /></svg>
                    <b>{s.name}</b><span className="muted">{s.url}</span><span className="sp" /><span className="muted">{s.count}</span>
                  </button>
                  {!isClosed && s.rows.map((r) => <PageRow key={r.itemId} row={contentRow(r)} onOpen={onOpen} />)}
                </section>
              );
            })}
        {list && rows.length < list.matched && (
          <div className="more">
            <button className="btn ghost" disabled={loading} onClick={() => void load(rows.length)}>
              {loading ? "Loading…" : `Show ${Math.min(PAGE, list.matched - rows.length)} more`}
            </button>
          </div>
        )}
        {!list && !error && <p className="note">Loading pages…</p>}
      </div>
    </div>
  );
}

function PageRow({ row, onOpen }: { row: WorkRow; onOpen: (id: string, name: string) => void }) {
  return (
    <button className="prow" onClick={() => onOpen(row.id, row.title)}>
      <span className="prow-main">
        <b>{row.title}</b>
        <span className="muted">{row.url ?? row.path}</span>
        {row.note && <span className="prow-note">{row.note}</span>}
      </span>
      {row.schema && <span className="tag">{row.schema}</span>}
      <span className={`badge b-${CHIP[row.status] ?? "draft"}`}>{row.label}</span>
      <span className="prow-meta muted">{row.meta}</span>
    </button>
  );
}

function contentRow(r: ContentRow): WorkRow {
  return {
    id: r.itemId, title: r.title, url: r.url, path: r.path, schema: r.schemaName ?? r.schema, status: r.status, label: r.statusLabel,
    meta: [r.editedByName, day(r.editedAt)].filter(Boolean).join(", "),
  };
}

/** my_work's lists, in the order the author should look at them. */
function workGroups(w: any): Array<[string, string, WorkRow[]]> {
  const rows = (list: any[] | undefined, status: string | ((e: any) => string), label: (e: any) => string, note?: (e: any) => string | undefined): WorkRow[] =>
    (list ?? []).map((e) => ({
      id: e.item.id, title: e.version?.title || e.item.name, url: e.item.url, path: e.item.path, schema: e.item.schema,
      status: typeof status === "string" ? status : status(e), label: label(e), meta: day(e.version?.updatedAt), note: note?.(e),
    }));
  const comments = (e: any) => (e.comments?.length ? e.comments[0] + (e.comments.length > 1 ? ` (and ${e.comments.length - 1} more)` : "") : undefined);
  return [
    ["Sent back to you", "returned", [
      ...rows(w?.rejected, "changes", () => "Changes requested", comments),
      ...rows(w?.returnedByAgent, "returned", () => "Returned by AI review", () => "The AI review found something to fix. Open it to see the checks."),
    ]],
    ["Your drafts and edits", "draft", rows(w?.drafts, (e) => (e.item.liveVersionId ? "edits" : "draft"),
      (e) => (e.item.liveVersionId ? "Live, with edits" : "Draft, not live"))],
    ["Waiting for approval", "review", [
      ...rows(w?.inReview, "review", () => "In AI review"),
      ...rows(w?.pending, "pending", () => "Awaiting approval"),
    ]],
  ];
}

/** "today", "yesterday", or a short date in the reader's own time zone. */
function day(iso?: string | null): string {
  if (!iso) return "";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "";
  const start = (x: Date) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
  const diff = Math.round((start(new Date()) - start(d)) / 86_400_000);
  if (diff === 0) return "today";
  if (diff === 1) return "yesterday";
  return d.toLocaleDateString(undefined, { day: "numeric", month: "short", ...(d.getFullYear() !== new Date().getFullYear() ? { year: "numeric" } : {}) });
}

function readStore(k: string): string | null { try { return localStorage.getItem(k); } catch { return null; } }
function writeStore(k: string, v: string) { try { localStorage.setItem(k, v); } catch { /* storage may be unavailable */ } }
