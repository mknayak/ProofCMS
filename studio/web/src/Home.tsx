import { useEffect, useState } from "react";
import { api } from "./api";
import type { QueueEntry } from "./Approval";
import type { ProofList, ProofSummary } from "./proofs";
import { useChangeSets } from "./ChangeSets";
import { inSets } from "./changeSetHelpers";

// ------------------------------------------------------------------------------------------------------------------
// Each role's Home, as the prototype shows it. Authors: "What do you need to get done" with the ways in. Approvers: the
// decisions waiting on them and a spot check. Admins: the site's week in four numbers. My work and All content stay below
// for anyone who writes.
// ------------------------------------------------------------------------------------------------------------------

/** "What do you need to get done, Manas?" Asks the AI when there is one; otherwise looks the words up in All content. */
export function AuthorHero({ name, aiReady, onAsk, onSearch, onBrowse, onNew, onChangeEverywhere }: {
  name: string; aiReady: boolean; onAsk: (text: string) => void; onSearch: (q: string) => void; onBrowse: () => void; onNew?: () => void;
  onChangeEverywhere?: () => void;
}) {
  const [text, setText] = useState("");
  const go = () => { const t = text.trim(); if (!t) return; if (aiReady) onAsk(t); else onSearch(t); setText(""); };
  return (
    <section className="hero">
      <h1>What do you need to get done, {name}?</h1>
      <form className="hero-ask" onSubmit={(e) => { e.preventDefault(); go(); }}>
        <input aria-label={aiReady ? "Describe what you need" : "Search pages"} value={text} onChange={(e) => setText(e.target.value)}
          placeholder={aiReady ? "For example: update the pricing page with the annual plan" : "Search pages by title or address"} />
        <button className="btn pri" type="submit" disabled={!text.trim()}>{aiReady ? "Go" : "Search"}</button>
      </form>
      <div className="hero-cards">
        <button className="hero-card" onClick={onBrowse}><b>Browse the content tree</b><span>Every page and folder, and where each one stands.</span></button>
        {onChangeEverywhere && <button className="hero-card" onClick={onChangeEverywhere}><b>Change something everywhere</b><span>A name, price or link on every page, as one change set.</span></button>}
        {onNew && <button className="hero-card" onClick={onNew}><b>+ New page</b><span>Pick a page type{aiReady ? ", or describe the page and let AI draft it" : ""}.</span></button>}
      </div>
    </section>
  );
}

/** Pages that AI agents published on their own since the last visit (or the last 7 days), from the proof records. */
export function AgentDone({ site, since, onOpenRecord }: { site: string; since: string; onOpenRecord: (record: string) => void }) {
  const [rows, setRows] = useState<ProofSummary[] | null>(null);
  useEffect(() => {
    setRows(null);
    api<ProofList>(`/api/proofs?site=${encodeURIComponent(site)}&approval=auto&kind=published&from=${encodeURIComponent(since)}&take=5`)
      .then((l) => setRows(l.records)).catch(() => setRows([]));
  }, [site, since]);
  if (!rows || rows.length === 0) return null;
  return (
    <section className="home-group agent-done">
      <h3 className="g-ai">Done by AI agents while you were away <span className="muted">{rows.length}</span></h3>
      {rows.map((r) => (
        <div key={r.id} className="done-row">
          <b>{r.title}</b>
          <span className="muted">{r.summary} · {new Date(r.recordedAt).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })}</span>
          <button className="btn ghost" onClick={() => onOpenRecord(r.record)}>See the proof</button>
        </div>
      ))}
    </section>
  );
}

/** The approver's Home: only what the rules say needs a person, then a spot check of something the AI published on its own. */
export function ApproverHome({ site, tick, queue: all, spots, onReview, onReviewSet, onSpotChecks }: {
  site: string; tick: number; queue: QueueEntry[]; spots: any | null; onReview: (itemId: string) => void; onReviewSet: (id: string) => void; onSpotChecks: () => void;
}) {
  const { sets } = useChangeSets(site, tick);
  const hidden = inSets(sets);
  const queue = all.filter((q) => !hidden.has(q.version.id));
  const total = queue.length + sets.length;
  const open: any[] = spots?.open ?? [];
  return (
    <div className="home role-home">
      <div className="scrolly home-body">
        <h1>{total ? `${total} ${total === 1 ? "change needs" : "changes need"} your decision` : "Nothing needs your decision"}</h1>
        <p className="muted">Everything else went live on its own because it passed the rules. You only see what the rules say needs a person.</p>
        <section className="home-list">
          {sets.map((x) => (
            <button key={x.id} className="home-line" onClick={() => onReviewSet(x.id)}>
              <b>{x.title}</b>
              <span className="muted">Change set of {x.items.length} items from {x.createdByName ?? x.createdBy}. {x.why}</span>
              <span className="go">Review ›</span>
            </button>
          ))}
          {queue.map((q) => (
            <button key={q.version.id} className="home-line" onClick={() => onReview(q.item.id)}>
              <b>{q.item.name}</b>
              <span className="muted">{q.whyHere ?? `Sent by ${q.submittedByName ?? q.submittedBy}`}
                {q.requiredApprovals > 1 ? ` · approval ${q.approvals + 1} of ${q.requiredApprovals}` : ""}</span>
              <span className="go">Review ›</span>
            </button>
          ))}
          {total === 0 && <p className="home-line muted">Nothing waits on you.</p>}
        </section>
        {open.length > 0 && (
          <section className="home-card spot-card">
            <span><b>Spot check: {open[0].item.name}</b><br />The AI published this on its own. Check whether you agree, so everyone can see how far to trust the AI.</span>
            <button className="btn" onClick={onSpotChecks}>{open.length === 1 ? "Check it" : `Check ${open.length}`}</button>
          </section>
        )}
      </div>
    </div>
  );
}

type Week = { onTheirOwn: number; sentBack: number; disagreeRate?: number | null; spotChecks: number };

/** The admin's Home: the site's week in four numbers, each opening where it comes from. */
export function AdminOverview({ site, siteName, waiting, onReviews, onProof, onAudit, onTrust, onRules, onAgents }: {
  site: string; siteName: string; waiting: number; onReviews: () => void; onProof: () => void; onAudit: () => void; onTrust: () => void; onRules: () => void;
  onAgents: () => void;
}) {
  const [w, setW] = useState<Week | null>(null);
  useEffect(() => { setW(null); api<Week>(`/api/trust?site=${encodeURIComponent(site)}&days=7`).then(setW).catch(() => setW(null)); }, [site]);
  const cards: Array<[string, string, () => void]> = [
    [String(waiting), "Waiting for a person", onReviews],
    [w ? String(w.onTheirOwn) : "–", "Went live on their own this week", onProof],
    [w ? String(w.sentBack) : "–", "Sent back this week", onAudit],
    [w?.disagreeRate != null ? `${w.disagreeRate}%` : "–", w && w.spotChecks === 0 ? "Spot checks where people disagreed (none yet)" : "Spot checks where people disagreed", onTrust],
  ];
  return (
    <section className="hero admin-hero">
      <h1>{siteName} this week</h1>
      <div className="hero-cards four">
        {cards.map(([num, label, go]) => <button key={label} className="hero-card num" onClick={go}><b>{num}</b><span>{label}</span></button>)}
      </div>
      <div className="actions">
        <button className="btn pri" onClick={onRules}>Workflow rules</button>
        <button className="btn ghost" onClick={onAgents}>AI agents</button>
        <button className="btn ghost" onClick={onTrust}>Trust</button>
      </div>
    </section>
  );
}

/** When the person last opened Home on this site (for "while you were away"), at most 7 days back. */
export function lastVisit(site: string, now = Date.now()): string {
  const key = `studio.lastVisit.${site}`;
  let prev: number | null = null;
  try { prev = Number(localStorage.getItem(key)) || null; localStorage.setItem(key, String(now)); } catch { /* private mode */ }
  const week = now - 7 * 86_400_000;
  return new Date(prev && prev > week ? prev : week).toISOString();
}
