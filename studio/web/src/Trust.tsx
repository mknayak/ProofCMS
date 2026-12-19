import { useEffect, useState } from "react";
import { api } from "./api";
import { auditWho, readOnlyUntil, type AuditRow } from "./proofs";

// ------------------------------------------------------------------------------------------------------------------
// Trust: how far to trust the AI, from proof records (what went live and how) and spot checks. Audit log: every action by people,
// AI agents and ProofCMS itself. Both are read-only.
// ------------------------------------------------------------------------------------------------------------------

type TrustReport = {
  site: string; days: number; wentLive: number; onTheirOwn: number; byPeople: number; sentBack: number; spotChecks: number; disagreed: number;
  disagreeRate?: number | null; weeks: Array<{ week: string; auto: number; people: number }>;
  disagreements: Array<{ record: string; about?: string | null; title: string; note?: string | null; by: string; at: string }>;
  writers: Array<{ who: string; ai: boolean; count: number }>; summary: string;
};

const when = (iso: string) => new Date(iso).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });

export function Trust({ site, auditor, until, onOpenRecord }: { site: string; auditor: boolean; until?: string | null; onOpenRecord: (record: string) => void }) {
  const [days, setDays] = useState(30);
  const [t, setT] = useState<TrustReport | null>(null);
  const [err, setErr] = useState("");
  useEffect(() => {
    setT(null); setErr("");
    api<TrustReport>(`/api/trust?site=${encodeURIComponent(site)}&days=${days}`).then(setT).catch((e) => setErr((e as Error).message));
  }, [site, days]);
  const pct = (a: number, b: number) => (b === 0 ? 0 : Math.round((100 * a) / b));
  const max = Math.max(1, ...(t?.weeks ?? []).map((w) => w.auto + w.people));

  return (
    <div className="home trust">
      <div className="home-head">
        <h2 className="grow">How far to trust the AI</h2>
        <div className="seg sm" role="group" aria-label="Period">
          {[30, 90].map((d) => <button key={d} className={days === d ? "on" : ""} onClick={() => setDays(d)}>Last {d} days</button>)}
        </div>
      </div>
      <div className="scrolly home-body">
        {auditor && <p className="banner-ro" role="note">{readOnlyUntil(until)}</p>}
        {err && <p className="error" role="alert">{err}</p>}
        {!t && !err && <p className="muted">Loading…</p>}
        {t && (
          <>
            <p className="muted">{t.summary} These numbers come from the signed proof records and spot checks, not from the AI.</p>
            <div className="scores kpis">
              <div className="sc"><small>Changes went live</small><b>{t.wentLive}</b><small>from people and AI agents</small></div>
              <div className="sc"><small>Published on their own</small><b>{t.onTheirOwn}</b><small>{pct(t.onTheirOwn, t.wentLive)}% passed the rules</small></div>
              <div className="sc"><small>Sent back by a person</small><b>{t.sentBack}</b><small>before going live</small></div>
              <div className={`sc ${(t.disagreeRate ?? 0) > 10 ? "low" : ""}`}><small>Spot checks where people disagreed</small>
                <b>{t.disagreeRate == null ? "–" : `${t.disagreeRate}%`}</b><small>{t.disagreed} of {t.spotChecks} checked</small></div>
            </div>
            <section className="proof-sec">
              <h3>Changes that went live each week</h3>
              <div className="weeks" role="img" aria-label="Changes per week, published on their own and approved by a person">
                {t.weeks.map((w) => (
                  <div key={w.week} className="wk">
                    <div className="wk-bar" style={{ height: `${Math.round((100 * (w.auto + w.people)) / max)}%` }}>
                      <i className="auto" style={{ flexGrow: w.auto }} /><i className="people" style={{ flexGrow: w.people }} />
                    </div>
                    <b>{w.auto + w.people}</b><small>{w.week}</small>
                  </div>
                ))}
              </div>
              <p className="legend small"><span><i className="auto" /> Published on its own</span> <span><i className="people" /> Approved by a person</span></p>
            </section>
            <section className="proof-sec">
              <h3>Where people disagreed with the AI</h3>
              {t.disagreements.length === 0 ? <p className="muted">No disagreements in this period.</p> : (
                <ul className="plain">
                  {t.disagreements.map((d) => (
                    <li key={d.record}><b>{d.title}</b>: “{d.note ?? "no note"}” · {d.by}, {when(d.at)} ·{" "}
                      <button className="linkish" onClick={() => onOpenRecord(d.about ?? d.record)}>{d.about ?? d.record}</button></li>
                  ))}
                </ul>
              )}
            </section>
            <section className="proof-sec">
              <h3>Who wrote what went live</h3>
              {t.writers.length === 0 ? <p className="muted">Nothing went live in this period.</p> : (
                <table className="ac-table compact"><tbody>
                  {t.writers.map((w) => <tr key={w.who + w.ai}><td>{w.who}{w.ai ? " (AI agent)" : ""}</td><td className="num">{w.count}</td></tr>)}
                </tbody></table>
              )}
            </section>
          </>
        )}
      </div>
    </div>
  );
}

export function AuditLogView({ site, auditor, until }: { site: string; auditor: boolean; until?: string | null }) {
  const [take, setTake] = useState(100);
  const [rows, setRows] = useState<AuditRow[] | null>(null);
  const [err, setErr] = useState("");
  useEffect(() => {
    setErr("");
    api<AuditRow[]>(`/api/audit?site=${encodeURIComponent(site)}&take=${take}`).then(setRows).catch((e) => setErr((e as Error).message));
  }, [site, take]);
  return (
    <div className="home audit">
      <div className="home-head"><h2 className="grow">Audit log</h2></div>
      <div className="scrolly home-body">
        <p className="muted">Every action by people, AI agents and ProofCMS itself. Nobody can edit or delete an entry.{auditor ? " You have read-only access." : ""}</p>
        {auditor && <p className="banner-ro" role="note">{readOnlyUntil(until)}</p>}
        {err && <p className="error" role="alert">{err}</p>}
        {!rows && !err && <p className="muted">Loading…</p>}
        {rows && (
          <table className="ac-table audit-table">
            <thead><tr><th>Who</th><th>What</th><th>When</th></tr></thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.id} className={r.flagged ? "changed" : ""}>
                  <td>{auditWho(r)}{r.authMethod === "passkey" ? <small>with passkey</small> : null}</td>
                  <td>{r.summary ?? r.action}{r.outcome !== "ok" ? <small>{r.outcome}</small> : null}{r.flagged ? <small>flagged</small> : null}</td>
                  <td>{when(r.at)}</td>
                </tr>
              ))}
              {rows.length === 0 && <tr><td colSpan={3} className="muted">Nothing recorded yet.</td></tr>}
            </tbody>
          </table>
        )}
        {rows && rows.length >= take && take < 500 && <button className="btn ghost more" onClick={() => setTake(500)}>Show more</button>}
      </div>
    </div>
  );
}
