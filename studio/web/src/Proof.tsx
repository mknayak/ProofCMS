import { useCallback, useEffect, useMemo, useState } from "react";
import { api, runAction } from "./api";
import {
  backedBy, confirmedWith, DIMENSION_LABELS, howApproved, PROOF_FILTERS, readOnlyUntil, shortHash, recentMonths,
  type ProofList, type ProofSummary, type ProofVerification, type ProofView,
} from "./proofs";

// ------------------------------------------------------------------------------------------------------------------
// Proof: every version that went live has a signed record of what went live, what it was asked to do, the review, the sources,
// and who or what approved it. Each record carries the previous record's fingerprint, so a gap or a later edit shows when verified.
// ------------------------------------------------------------------------------------------------------------------

const when = (iso?: string | null) => (iso ? new Date(iso).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" }) : "");
const q = (o: Record<string, string | number | undefined>) =>
  Object.entries(o).filter(([, v]) => v !== undefined && v !== "").map(([k, v]) => `${k}=${encodeURIComponent(String(v))}`).join("&");

export function ProofRecords({ site, auditor, until, canSpotCheck, canIds, openRecord, onOpenPage }: {
  site: string; auditor: boolean; until?: string | null; canSpotCheck: boolean; canIds?: boolean; openRecord?: string | null;
  onOpenPage?: (itemId: string, name: string) => void;
}) {
  const months = useMemo(() => recentMonths(), []);
  const [month, setMonth] = useState(months[0].value);
  const [ids, setIds] = useState(false);
  const people = canIds && ids ? "ids" : "names";
  const [filter, setFilter] = useState("all");
  const [rows, setRows] = useState<ProofSummary[]>([]);
  const [next, setNext] = useState<number | null>(null);
  const [err, setErr] = useState("");
  const [loading, setLoading] = useState(false);
  const [open, setOpen] = useState<string | null>(openRecord ?? null);
  const [chain, setChain] = useState<ProofVerification | null>(null);
  const [checking, setChecking] = useState(false);
  useEffect(() => { if (openRecord) setOpen(openRecord); }, [openRecord]);

  const load = useCallback(async (before?: number) => {
    setLoading(true); setErr("");
    try {
      const f = PROOF_FILTERS.find((x) => x.key === filter)?.query ?? {};
      const list = await api<ProofList>(`/api/proofs?${q({ site, ...f, before })}`);
      setRows((r) => (before ? [...r, ...list.records] : list.records));
      setNext(list.next ?? null);
    } catch (e) { setErr((e as Error).message); }
    setLoading(false);
  }, [site, filter]);
  useEffect(() => { void load(); }, [load]);

  const verifyAll = async () => {
    setChecking(true);
    try { setChain(await api<ProofVerification>(`/api/proof/verify?${q({ site })}`)); } catch (e) { setErr((e as Error).message); }
    setChecking(false);
  };

  if (open) return <ProofRecord site={site} reference={open} canSpotCheck={canSpotCheck && !auditor} people={people} onBack={() => { setOpen(null); void load(); }}
    onOpen={setOpen} onOpenPage={auditor ? undefined : onOpenPage} />;

  return (
    <div className="home proof">
      <div className="home-head">
        <h2 className="grow">Proof records</h2>
        <button className="btn ghost" disabled={checking} onClick={verifyAll}>{checking ? "Checking…" : "Verify every record"}</button>
      </div>
      <div className="scrolly home-body">
        <p className="muted">Every version that goes live gets a signed record: what changed, what it was asked to do, the review, the sources, and who or
          what approved it. Each record carries the previous record's fingerprint, so a gap or a later edit shows up when you verify.</p>
        {auditor && <p className="banner-ro" role="note">{readOnlyUntil(until)}</p>}
        {chain && <p className={chain.ok ? "verified" : "error"} role="status">{chain.summary}
          {!chain.ok && <ul>{chain.problems.slice(0, 10).map((p) => <li key={p.record + p.problem}><b>{p.record}</b>: {p.problem}</li>)}</ul>}</p>}
        <div className="proof-tools">
          <div className="seg sm proof-filters" role="group" aria-label="Show">
            {PROOF_FILTERS.map((f) => <button key={f.key} className={filter === f.key ? "on" : ""} onClick={() => setFilter(f.key)}>{f.label}</button>)}
          </div>
          <span className="sp" />
          <span className="export">
            <select aria-label="Month to download" value={month} onChange={(e) => setMonth(e.target.value)}>
              {months.map((m) => <option key={m.value} value={m.value}>{m.label}</option>)}
            </select>
            <a className="btn ghost sm" href={`/api/proof/export?${q({ site, month, people })}`} download>
              Download {months.find((m) => m.value === month)?.label.split(" ")[0]} as a ZIP</a>
          </span>
          {canIds && <label className="check small" title="For an export that leaves the company. The signature covers the names, so a copy with ids can't be checked against it.">
            <input type="checkbox" checked={ids} onChange={(e) => setIds(e.target.checked)} /> Ids in place of names</label>}
        </div>
        {err && <p className="error" role="alert">{err}</p>}
        <table className="ac-table proof-table">
          <thead><tr><th>Record</th><th>Page and version</th><th>Went live</th><th>How it was approved</th><th /></tr></thead>
          <tbody>
            {rows.map((r) => (
              <tr key={r.id} tabIndex={0} onClick={() => setOpen(r.record)} onKeyDown={(e) => { if (e.key === "Enter") setOpen(r.record); }}>
                <td><b>{r.record}</b>{r.rebuilt && <small> rebuilt</small>}</td>
                <td>{r.title}{r.version ? ` · v${r.version}` : ""}<small>{r.url ?? ""}</small></td>
                <td>{when(r.recordedAt)}</td>
                <td><span className={`pill ${r.approval === "auto" ? "ok" : r.kind === "unpublished" ? "warn" : ""}`}>{howApproved(r)}</span></td>
                <td><button className="btn ghost sm" onClick={(e) => { e.stopPropagation(); setOpen(r.record); }}>Open</button></td>
              </tr>
            ))}
            {!loading && rows.length === 0 && <tr><td colSpan={5} className="muted">No records here yet. A record is written each time a version goes live.</td></tr>}
          </tbody>
        </table>
        {next && <button className="btn ghost more" disabled={loading} onClick={() => load(next)}>{loading ? "Loading…" : "Show more"}</button>}
      </div>
    </div>
  );
}

export function ProofRecord({ site, reference, canSpotCheck, people = "names", onBack, onOpen, onOpenPage, compact }: {
  site: string; reference: string; canSpotCheck: boolean; people?: "names" | "ids"; onBack?: () => void; onOpen?: (record: string) => void;
  onOpenPage?: (itemId: string, name: string) => void; compact?: boolean;
}) {
  const [view, setView] = useState<ProofView | null>(null);
  const [err, setErr] = useState("");
  const [verify, setVerify] = useState<ProofVerification | null>(null);
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState("");
  const [spot, setSpot] = useState<"" | "disagree">("");
  const [spotMsg, setSpotMsg] = useState("");

  const load = useCallback(() => {
    setErr(""); setVerify(null);
    api<ProofView>(`/api/proof?${q({ site, ref: reference })}`).then(setView).catch((e) => { setView(null); setErr((e as Error).message); });
  }, [site, reference]);
  useEffect(() => { load(); }, [load]);

  if (err) return <div className="proof-rec"><p className="muted">{/not found/i.test(err) ? "No proof record yet: a record is written when a version goes live." : err}</p></div>;
  if (!view) return <div className="proof-rec"><p className="muted">Loading the proof record…</p></div>;

  const r = view.record;
  const live = r.what_went_live ?? {};
  const review = r.review;
  const decision = r.decision ?? {};
  const isEvent = view.summary.kind === "spot_check" || view.summary.kind === "unpublished";
  const spotDone = view.later.some((l) => l.kind === "spot_check");
  const canSpot = canSpotCheck && !isEvent && decision.path === "auto" && review?.run_id && !spotDone;

  const doVerify = async () => {
    setBusy(true);
    try { setVerify(await api<ProofVerification>(`/api/proof/verify?${q({ site, record: view.summary.record })}`)); } catch (e) { setErr((e as Error).message); }
    setBusy(false);
  };
  const doSpot = async (verdict: "agree" | "disagree") => {
    if (verdict === "disagree" && !note.trim()) { setSpot("disagree"); return; }
    setBusy(true); setSpotMsg("");
    const res = await runAction(site, "spot_check", { review: review.run_id, verdict, note: note.trim() || undefined });
    setBusy(false);
    if (!res.ok) { setSpotMsg(res.error); return; }
    setSpotMsg(verdict === "agree" ? "Thanks. Your check counts toward the trust numbers." : "Noted. Your check is in the record, and it counts toward the trust numbers.");
    setSpot(""); setNote(""); load();
  };

  return (
    <div className={`proof-rec ${compact ? "compact" : "scrolly home-body"}`}>
      {onBack && <button className="btn ghost sm" onClick={onBack}>‹ All proof records</button>}
      <p className="kicker">PROOF RECORD {view.summary.record}{view.summary.rebuilt ? " · rebuilt after the fact" : ""}</p>
      <h2>{live.title ?? view.summary.title}{live.version ? ` · version ${live.version}` : ""}</h2>
      <p className="muted">{isEvent ? view.summary.summary
        : <>Live {live.url ? <>on {live.url} </> : null}since {when(live.live_since)}{decision.rule ? ` · ${decision.rule}` : ""}</>}</p>
      {!isEvent && <p className="proof-summary">{r.summary}</p>}
      <div className="acts flat">
        <button className="btn" disabled={busy} onClick={doVerify}>Verify signature</button>
        <a className="btn ghost" href={`/api/proof/export?${q({ site, record: view.summary.record, people })}`} download>Export JSON</a>
        <a className="btn ghost" href={`/api/proof/print?${q({ site, ref: view.summary.record, people })}`} target="_blank" rel="noopener">Print</a>
        {onOpenPage && live.item_id && <button className="btn ghost" onClick={() => onOpenPage(live.item_id, live.title ?? "")}>Open the page</button>}
      </div>
      {verify && (verify.ok
        ? <p className="verified" role="status">Signature verified just now with the site's published public key ({view.integrity.keyId}). The fingerprint matches
            {view.integrity.previousHash ? `, and the link to the record before it is intact` : ""}.</p>
        : <p className="error" role="alert">{verify.problems.map((p) => `${p.record}: ${p.problem}`).join(" ")}</p>)}
      {!verify && !view.integrity.verified && <p className="error" role="alert">This record doesn't verify: {view.integrity.problem}</p>}

      {canSpot && (
        <section className="spotbox">
          <b>Spot check.</b> The AI published this on its own. Do you agree it was safe to go live?
          {spot === "disagree" && <textarea className="note-in" rows={2} value={note} onChange={(e) => setNote(e.target.value)} placeholder="What did the AI miss?" />}
          <div className="acts flat">
            <button className="btn" disabled={busy} onClick={() => doSpot("agree")}>I agree</button>
            <button className="btn ghost" disabled={busy || (spot === "disagree" && !note.trim())} onClick={() => doSpot("disagree")}>I disagree</button>
          </div>
        </section>
      )}
      {spotMsg && <p className="small" role="status">{spotMsg}</p>}

      {isEvent ? <EventDetail r={r} onOpen={onOpen} /> : (
        <>
          <section className="proof-sec">
            <h3>What went live</h3>
            <dl className="ac-dl">
              <dt>Page</dt><dd>{live.title}{live.url ? ` (${live.url})` : ` (${live.path})`}</dd>
              <dt>Version</dt><dd>v{live.version} · content fingerprint <code>{shortHash(live.content_hash)}</code></dd>
              {live.publish_job && <><dt>Publish</dt><dd>{live.publish_job.status} {when(live.publish_job.finished_at)} · snapshot <code>{live.publish_job.snapshot_id}</code></dd></>}
              {live.replaced && <><dt>Replaced</dt><dd><button className="linkish" onClick={() => onOpen?.(live.replaced.record)}>{live.replaced.record}</button></dd></>}
            </dl>
          </section>
          <section className="proof-sec">
            <h3>What it was asked to do</h3>
            <Brief brief={r.what_was_asked ?? {}} />
            <p className="small muted">Written by {(r.who_wrote_it?.writers ?? []).map((w: any) => w.ai_client && !["Studio", "bootstrap"].includes(w.ai_client) ? `${w.name} with ${w.ai_client}` : w.name).join(", ") || "unknown"}
              {r.who_wrote_it?.submitted ? `, sent for review by ${r.who_wrote_it.submitted.name} ${when(r.who_wrote_it.submitted.at)}` : ""}.</p>
          </section>
          <section className="proof-sec">
            <h3>Review</h3>
            {review ? (
              <>
                <div className="scores">
                  {(review.dimensions ?? []).map((d: any) => (
                    <div key={d.dimension} className={`sc ${!d.skipped && !d.passed ? "low" : ""}`}>
                      <small>{DIMENSION_LABELS[d.dimension] ?? d.dimension}</small>
                      <b>{d.skipped ? "–" : d.score ?? (d.passed ? "✓" : "✗")}</b>
                      <small>{d.skipped ? "not needed" : d.threshold ? `bar ${d.threshold}` : d.passed ? "passed" : "failed"}</small>
                    </div>
                  ))}
                </div>
                <p className="small muted">Review model {review.model ?? "as set in Admin"}. Rules and standards: {Object.entries(review.rules_and_standards ?? {}).map(([k, v]) => `${k} v${v}`).join(", ") || "site defaults"}.
                  {decision.rule ? ` Rule applied: ${decision.rule}.` : ""}</p>
              </>
            ) : <p className="muted">No AI review applied to this version: people decided.</p>}
          </section>
          <section className="proof-sec">
            <h3>Claims and sources</h3>
            {(r.claims ?? []).length === 0 ? <p className="muted">No factual claims needed a source in this change.</p> : (
              <ul className="claims">
                {r.claims.map((c: any, i: number) => {
                  const b = backedBy(c.backed_by);
                  return <li key={i} className={b.ok ? "ok" : "bad"}><span className="ic">{b.ok ? "✓" : "!"}</span><div>{c.claim}
                    <small> · {c.source ? `${c.source}: ` : ""}{b.text}</small>{c.quote && <q className="small muted">{c.quote}</q>}</div></li>;
                })}
              </ul>
            )}
          </section>
          <section className="proof-sec">
            <h3>Who or what approved it</h3>
            {decision.path === "auto" ? <p>Published on its own by the {decision.rule ?? "site's"} rule{decision.bar ? `: every score cleared ${decision.bar}` : ""}.</p> : null}
            <ul className="plain">
              {(decision.approvals ?? []).map((a: any, i: number) => (
                <li key={i}><b>{a.name}</b> · {confirmedWith(a.confirmed_with)} · {when(a.at)}{a.comment ? <> · “{a.comment}”</> : null}</li>
              ))}
            </ul>
            {decision.approvals_required ? <p className="small muted">The rule needed {decision.approvals_required} {decision.approvals_required === 1 ? "approval" : "approvals"}.</p> : null}
          </section>
          {view.later.length > 0 && (
            <section className="proof-sec">
              <h3>Afterwards</h3>
              <ul className="plain">{view.later.map((l) => <li key={l.id}><button className="linkish" onClick={() => onOpen?.(l.record)}>{l.record}</button> · {l.summary} · {when(l.recordedAt)}</li>)}</ul>
            </section>
          )}
        </>
      )}
      <section className="proof-sec">
        <h3>The record itself</h3>
        <dl className="ac-dl">
          <dt>Fingerprint</dt><dd><code title={view.integrity.hash}>{shortHash(view.integrity.hash)}</code></dd>
          <dt>Previous record</dt><dd>{r.chain?.previous ? <><button className="linkish" onClick={() => onOpen?.(r.chain.previous.record)}>{r.chain.previous.record}</button> · <code>{shortHash(r.chain.previous.hash)}</code></> : "None: this is the first record"}</dd>
          {live.publish_job && <><dt>Publish job</dt><dd><code>{live.publish_job.id}</code></dd></>}
        </dl>
        <p className="small muted">Signed with site key {view.integrity.keyId}. The public key is published, so anyone can check this record without trusting the server.</p>
      </section>
    </div>
  );
}

function EventDetail({ r, onOpen }: { r: any; onOpen?: (record: string) => void }) {
  const w = r.what ?? {};
  return (
    <section className="proof-sec">
      <h3>{r.kind === "spot_check" ? "Spot check" : "Taken down"}</h3>
      <dl className="ac-dl">
        {r.about && <><dt>About</dt><dd><button className="linkish" onClick={() => onOpen?.(r.about.record)}>{r.about.record}</button></dd></>}
        <dt>By</dt><dd>{w.by}{w.confirmed_with ? ` · ${confirmedWith(w.confirmed_with)}` : ""}</dd>
        <dt>When</dt><dd>{when(w.at)}</dd>
        {w.verdict && <><dt>Verdict</dt><dd>{w.verdict === "agree" ? "Agreed it was safe to go live" : "Disagreed"}</dd></>}
        {(w.note || w.reason) && <><dt>Note</dt><dd>{w.note ?? w.reason}</dd></>}
        {w.emergency && <><dt>Emergency</dt><dd>Yes</dd></>}
      </dl>
    </section>
  );
}

function Brief({ brief }: { brief: Record<string, any> }) {
  const rows: Array<[string, any]> = [
    ["Audience", brief.audience], ["Purpose", brief.purpose], ["Key points", brief.key_points], ["Call to action", brief.call_to_action],
    ["Length and format", brief.length_and_format], ["Sources", brief.sources],
  ];
  const shown = rows.filter(([, v]) => (Array.isArray(v) ? v.length > 0 : !!v));
  if (shown.length === 0) return <p className="muted">No brief was set.</p>;
  return (
    <dl className="ac-dl">
      {shown.map(([k, v]) => <div key={k} style={{ display: "contents" }}><dt>{k}</dt><dd>{Array.isArray(v) ? v.join("; ") : String(v)}</dd></div>)}
    </dl>
  );
}

/** The canvas's Proof tab: the record of the page's live version. */
export function ProofTab({ site, itemId, live }: { site: string; itemId: string; live: boolean }) {
  if (!live) return <div className="proof-rec compact"><p className="muted">This page isn't live, so it has no proof record yet. One is written when a version goes live.</p></div>;
  return <ProofRecord site={site} reference={itemId} canSpotCheck={false} compact />;
}
