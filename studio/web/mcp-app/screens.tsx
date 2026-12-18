/**
 * The app's screens beyond the form editor: the content tree, one page (Studio's page editor and Publish), and the new page
 * form. Studio's components are reused as they are; their /api calls are answered with ProofCMS tools by studioFetch.ts. Every
 * button is one ProofCMS tool called as the signed-in person, so the server's permissions, checks and review rules apply. Publish
 * submits for review: whether a page goes live, comes back or waits for an approver is the site's workflow rules' decision.
 */
import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { api, runAction, type Checks, type DiffEntry, type ItemDetail, type TreeNode } from "../src/api";
import { ScoreBars } from "../src/Approval";
import { NewPageDialog, PageEditor, PathSteps, SubmitPanel } from "../src/PageEditor";
import { contextNote, opensAs, reviewRunning, stateChip, type Access, type TreeView } from "./appModel";

export type Nav = {
  openPage: (site: string, item: string, can: Access, title?: string) => void;
  newPage: (site: string, parent: string, can: Access) => void;
  openItem: (site: string, item: string) => void;
  openTool: (tool: string, args: Record<string, unknown>) => void;
  /** Replaces the current screen with a page (after creating it). */
  showPage: (site: string, item: string, can: Access, title?: string) => void;
  back?: () => void;
  tellModel: (text: string) => void;
  openLink: (url: string) => void;
  ask: (text: string) => void;
};

function StateChip({ item }: { item: Parameters<typeof stateChip>[0] }) {
  const c = stateChip(item);
  return c.label ? <span className={`chip ${c.tone}`}>{c.label}</span> : null;
}

// ------------------------------------------------------------------------------------------------------------------
// Content tree
// ------------------------------------------------------------------------------------------------------------------

/** Trees already shown once: coming back to one (Back from a page) loads it again, since the page may have moved on. */
const shownTrees = new WeakSet<TreeView>();

export function TreeScreen({ view, nav }: { view: TreeView; nav: Nav }) {
  const firstShow = useRef(!shownTrees.has(view));
  shownTrees.add(view);
  const [root, setRoot] = useState<{ path: string; node: TreeNode }>({ path: view.path, node: view.tree });
  const [kids, setKids] = useState<Record<string, TreeNode[]>>({});
  const [open, setOpen] = useState<Record<string, boolean>>({});
  const [busy, setBusy] = useState<string | null>(null);
  const [err, setErr] = useState("");
  const pages = root.path.startsWith("/web");

  const load = useCallback(async (path: string, depth: number) => {
    const q = new URLSearchParams({ site: view.site, path, depth: String(depth) });
    return api<TreeNode>(`/api/tree?${q}`);
  }, [view.site]);

  const switchRoot = async (path: string) => {
    setErr(""); setBusy(path);
    try { const node = await load(path, 2); setRoot({ path, node }); setKids({}); setOpen({}); }
    catch (e) { setErr((e as Error).message); }
    finally { setBusy(null); }
  };

  const toggle = async (n: TreeNode) => {
    const p = n.item.path;
    if (open[p]) { setOpen({ ...open, [p]: false }); return; }
    if (!n.children && !kids[p]) {
      setBusy(p); setErr("");
      try { const got = await load(p, 1); setKids((k) => ({ ...k, [p]: got.children ?? [] })); }
      catch (e) { setErr((e as Error).message); setBusy(null); return; }
      setBusy(null);
    }
    setOpen((o) => ({ ...o, [p]: true }));
  };

  useEffect(() => { if (!firstShow.current) void switchRoot(root.path); }, []); // eslint-disable-line react-hooks/exhaustive-deps

  const childrenOf = (n: TreeNode) => kids[n.item.path] ?? n.children ?? [];
  const top = childrenOf(root.node);

  const row = (n: TreeNode, depth: number): ReactNode => {
    const p = n.item.path;
    const as = opensAs(n.item);
    const expanded = !!open[p];
    const hasKids = n.childCount > 0;
    return (
      <li key={p}>
        <div className="trow" style={{ paddingLeft: depth * 16 }}>
          <button className="caret-btn" aria-label={expanded ? `Close ${n.item.name}` : `Open ${n.item.name}`} disabled={!hasKids || busy === p}
            onClick={() => void toggle(n)}>{hasKids ? (busy === p ? "…" : expanded ? "▾" : "▸") : ""}</button>
          <button className="tname" onClick={() => (as === "page" ? nav.openPage(view.site, n.item.id, view.can, n.item.name) : as === "item" ? nav.openItem(view.site, n.item.id) : void toggle(n))}>
            <span className="tlabel">{n.item.name}</span>
            <span className="meta">{n.item.url ?? (as === "folder" ? `${n.childCount} inside` : n.item.schema ?? "")}</span>
          </button>
          <StateChip item={n.item} />
          {pages && view.can.edit && as !== "item" && n.item.url !== "/" && (
            <button className="btn ghost sm" title={`New page under ${n.item.url ?? n.item.name}`} aria-label={`New page under ${n.item.name}`}
              onClick={() => nav.newPage(view.site, n.item.url ?? "/", view.can)}>+</button>
          )}
        </div>
        {expanded && childrenOf(n).length > 0 && <ul className="tree">{childrenOf(n).map((c) => row(c, depth + 1))}</ul>}
      </li>
    );
  };

  return (
    <main className="app">
      <header className="app-head">
        <div className="grow">
          <div className="app-title">{view.siteName || view.site} content</div>
          <div className="meta">{pages ? "Pages" : "Reusable content"} · {top.length} at the top{root.node.childCount > top.length ? ` of ${root.node.childCount}` : ""}</div>
        </div>
        {pages && view.can.edit && <button className="btn pri sm" onClick={() => nav.newPage(view.site, "/", view.can)}>New page</button>}
      </header>
      <div className="tbar">
        <div className="seg sm" role="radiogroup" aria-label="Show">
          <button role="radio" aria-checked={pages} className={pages ? "on" : ""} disabled={!!busy} onClick={() => !pages && void switchRoot("/web")}>Pages</button>
          <button role="radio" aria-checked={!pages} className={!pages ? "on" : ""} disabled={!!busy} onClick={() => pages && void switchRoot("/data")}>Reusable content</button>
        </div>
        {view.sites.length > 1 && (
          <select aria-label="Site" value={view.site} onChange={(e) => nav.openTool("open_content_tree", { site: e.target.value })}>
            {view.sites.map((s) => <option key={s.key} value={s.key}>{s.name}</option>)}
          </select>
        )}
        <button className="btn ghost sm" disabled={!!busy} onClick={() => void switchRoot(root.path)}>Refresh</button>
      </div>
      {err && <p className="error small" role="alert">{err}</p>}
      {!view.can.edit && <p className="app-note">You can look around. Editing needs the Author role on this site.</p>}
      {top.length === 0 ? <p className="app-note">{pages ? "No pages yet." : "No reusable content yet."}</p> : <ul className="tree top">{top.map((n) => row(n, 0))}</ul>}
    </main>
  );
}

// ------------------------------------------------------------------------------------------------------------------
// One page: edit, checks, changes, publish (submit for review) and the review's result
// ------------------------------------------------------------------------------------------------------------------

type Tab = "edit" | "checks" | "changes" | "publish" | "review";
const TABS: Array<[Tab, string]> = [["edit", "Edit"], ["checks", "Checks"], ["changes", "Changes"], ["publish", "Publish"], ["review", "Review"]];

export function PageScreen({ site, item, can, nav }: { site: string; item: string; can: Access; nav: Nav }) {
  const [detail, setDetail] = useState<ItemDetail | null>(null);
  const [err, setErr] = useState("");
  const [tab, setTab] = useState<Tab>("edit");
  const [msg, setMsg] = useState<{ ok?: string; err?: string }>({});
  const polls = useRef(0);

  const reload = useCallback(async () => {
    try {
      const d = await api<ItemDetail>(`/api/item?${new URLSearchParams({ site, item })}`);
      setDetail(d); setErr("");
      return d;
    } catch (e) { setErr((e as Error).message); return null; }
  }, [site, item]);
  useEffect(() => { void reload(); }, [reload]);

  // While AI review runs, look again every few seconds (for about three minutes) so the result shows without a click.
  const running = !!detail && reviewRunning(detail.latest?.state, detail.review?.latest?.status);
  useEffect(() => {
    if (!running) { polls.current = 0; return; }
    if (polls.current >= 45) return;
    const t = setTimeout(() => { polls.current++; void reload(); }, 4000);
    return () => clearTimeout(t);
  }, [running, detail, reload]);

  if (err && !detail) return <main className="app"><p className="error" role="alert">Couldn't open the page: {err}</p></main>;
  if (!detail) return <p className="app-wait muted">Opening the page…</p>;

  const page = detail.item;
  const latest = detail.latest;
  const withReviewers = latest?.state === "in_review" || latest?.state === "pending_approval";
  const edited = () => { void reload(); nav.tellModel(contextNote("edited", page)); };

  const onAct = async (action: string, body: Record<string, unknown>, done: string) => {
    setMsg({});
    const r = await runAction(site, action, body);
    if (!r.ok) { setMsg({ err: r.error }); return false; }
    setMsg({ ok: done });
    if (action === "submit") nav.tellModel(contextNote("submitted", page, done));
    if (action === "withdraw") nav.tellModel(contextNote("withdrawn", page));
    await reload();
    return true;
  };

  return (
    <main className="app">
      <header className="app-head">
        <div className="grow">
          <div className="app-title">{page.name}</div>
          <div className="meta">{page.url ?? page.path}{page.schema ? ` · ${page.schema}` : ""}{latest ? ` · v${latest.versionNo}` : ""}</div>
        </div>
        <StateChip item={page} />
        {detail.preview?.url && <button className="btn ghost sm" onClick={() => nav.openLink(detail.preview!.url)}>Preview</button>}
      </header>
      <div className="seg sm tabs" role="tablist" aria-label="Page">
        {TABS.map(([t, label]) => (
          <button key={t} role="tab" aria-selected={tab === t} className={tab === t ? "on" : ""} onClick={() => { setTab(t); setMsg({}); }}>
            {label}{t === "checks" && detail.checks?.errors ? <em className="cnt err">{detail.checks.errors}</em> : null}
          </button>
        ))}
      </div>
      {msg.ok && <p className="ok small" role="status">{msg.ok}</p>}
      {msg.err && <p className="error small" role="alert">{msg.err}</p>}

      {tab === "edit" && <PageEditor detail={detail} canEdit={can.edit} preview={null} onChanged={edited} onOpen={(id) => nav.openItem(site, id)} />}
      {tab === "checks" && <ChecksList checks={detail.checks ?? null} />}
      {tab === "changes" && <Changes detail={detail} />}
      {tab === "publish" && (
        !can.submit ? <p className="app-note">Submitting needs the Author role on this site.</p>
          : withReviewers ? <WithReviewers detail={detail} onAct={onAct} onTab={setTab} />
          : <SubmitPanel detail={detail} onAct={onAct} onTab={setTab} onAsk={nav.ask} onChanged={() => void reload()} />
      )}
      {tab === "review" && <ReviewResult detail={detail} running={running} canWithdraw={can.submit && withReviewers} onAct={onAct} />}
    </main>
  );
}

function WithReviewers({ detail, onAct, onTab }: {
  detail: ItemDetail; onAct: (a: string, b: Record<string, unknown>, done: string) => Promise<boolean>; onTab: (t: Tab) => void;
}) {
  return (
    <section className="psubmit">
      <p className="small">Version {detail.latest?.versionNo} is {detail.latest?.state === "in_review" ? "in AI review" : "waiting for an approver"}, so it can't be submitted again.</p>
      <div className="actions">
        <button className="btn ghost sm" onClick={() => onTab("review")}>See the review</button>
        <WithdrawButton detail={detail} onAct={onAct} />
      </div>
    </section>
  );
}

function WithdrawButton({ detail, onAct }: { detail: ItemDetail; onAct: (a: string, b: Record<string, unknown>, done: string) => Promise<boolean> }) {
  const [sure, setSure] = useState(false);
  if (!sure) return <button className="btn ghost sm" onClick={() => setSure(true)}>Withdraw to draft</button>;
  return (
    <span className="actions">
      <span className="small">Take v{detail.latest?.versionNo} out of review?</span>
      <button className="btn danger sm" onClick={async () => { await onAct("withdraw", { item: detail.item.id }, "Withdrawn. It's a draft again."); setSure(false); }}>Withdraw</button>
      <button className="btn ghost sm" onClick={() => setSure(false)}>Keep it in review</button>
    </span>
  );
}

function ChecksList({ checks }: { checks: Checks | null }) {
  if (!checks) return <p className="app-note">The checks didn't load. Open the page again to run them.</p>;
  if (checks.findings.length === 0) return <p className="ok small">No errors or warnings.</p>;
  return (
    <ul className="findings">
      {checks.findings.map((f, i) => (
        <li key={i} className={f.severity === "error" ? "error" : f.severity === "warning" ? "warn" : ""}>
          <b>{f.severity === "error" ? "Error" : f.severity === "warning" ? "Warning" : "Note"}</b> {f.message}{f.path ? <span className="meta"> {f.path}</span> : null}
        </li>
      ))}
    </ul>
  );
}

function Changes({ detail }: { detail: ItemDetail }) {
  const live = detail.live;
  const latest = detail.latest;
  const [entries, setEntries] = useState<DiffEntry[] | null>(null);
  const [err, setErr] = useState("");
  const same = !live || !latest || live.id === latest.id;
  useEffect(() => {
    if (same) return;
    api<{ changes?: DiffEntry[] } | DiffEntry[]>(`/api/diff?${new URLSearchParams({ from: live!.id, to: latest!.id })}`)
      .then((d) => setEntries(Array.isArray(d) ? d : d.changes ?? []), (e) => setErr((e as Error).message));
  }, [same, live?.id, latest?.id]); // eslint-disable-line react-hooks/exhaustive-deps
  if (!live) return <p className="app-note">This page isn't live yet, so all of it is new.</p>;
  if (same) return <p className="app-note">The draft is the live version. Nothing has changed.</p>;
  if (err) return <p className="error small">Couldn't compare the versions: {err}</p>;
  if (!entries) return <p className="muted small">Comparing v{latest!.versionNo} with the live v{live.versionNo}…</p>;
  if (entries.length === 0) return <p className="app-note">No differences from the live version.</p>;
  return (
    <>
      <p className="small muted">v{latest!.versionNo} against the live v{live.versionNo}: {entries.length} {entries.length === 1 ? "change" : "changes"}.</p>
      <ul className="findings">
        {entries.map((e, i) => <li key={i}><b>{e.op === "add" ? "Added" : e.op === "remove" ? "Removed" : "Changed"}</b> <code>{e.path}</code></li>)}
      </ul>
    </>
  );
}

function ReviewResult({ detail, running, canWithdraw, onAct }: {
  detail: ItemDetail; running: boolean; canWithdraw: boolean; onAct: (a: string, b: Record<string, unknown>, done: string) => Promise<boolean>;
}) {
  const review = detail.review;
  if (!review) return <p className="app-note">The review status didn't load.</p>;
  const last = review.latest;
  return (
    <section className="psubmit">
      <p className="small"><b>{review.stateLabel}</b>. {review.nextStep}</p>
      {running && <p className="muted small" role="status">AI review is running. This updates by itself.</p>}
      {last && last.dimensions.length > 0 && <ScoreBars review={last} />}
      {last?.reason && <p className="small">{last.reason}</p>}
      {review.path && <PathSteps path={review.path} />}
      {canWithdraw && <div className="actions"><WithdrawButton detail={detail} onAct={onAct} /></div>}
    </section>
  );
}

// ------------------------------------------------------------------------------------------------------------------
// New page
// ------------------------------------------------------------------------------------------------------------------

export function NewPageScreen({ site, parent, can, nav }: { site: string; parent: string; can: Access; nav: Nav }) {
  const [closed, setClosed] = useState(false);
  if (!can.edit) return <main className="app"><p className="app-note">Creating pages needs the Author role on this site.</p></main>;
  if (closed) return <main className="app"><p className="app-note">No page was created.</p></main>;
  return (
    <main className="app">
      <NewPageDialog site={site} parent={parent} inline
        onCreated={(id, title) => {
          nav.tellModel(contextNote("created", { name: title, url: null, path: id }));
          nav.showPage(site, id, can, title);
        }}
        onClose={() => (nav.back ? nav.back() : setClosed(true))} />
    </main>
  );
}
