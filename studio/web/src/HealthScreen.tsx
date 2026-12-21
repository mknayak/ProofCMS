import { useEffect, useState } from "react";
import { api } from "./api";
import { jobInstruction, ordered, tone, type Health } from "./health";
import type { Area } from "./menu";

/**
 * Content health: what needs attention, with the pages behind each count. "Fix with an AI Job" plans a job (nothing runs until someone
 * approves it on the AI Jobs screen); the other fixes open the right screen or the pages.
 */
export function HealthScreen({ site, onOpen, onArea, onJob }: {
  site: string; onOpen: (id: string, name: string) => void; onArea: (a: Area) => void; onJob: (id: string) => void;
}) {
  const [h, setH] = useState<Health | null>(null);
  const [err, setErr] = useState("");
  const [busy, setBusy] = useState(false);
  const [openKey, setOpenKey] = useState<string | null>(null);
  useEffect(() => {
    setH(null); setErr("");
    api<Health>(`/api/health?site=${encodeURIComponent(site)}`).then(setH).catch((e) => setErr((e as Error).message));
  }, [site]);

  const planJob = async (target: string, path?: string | null) => {
    setBusy(true); setErr("");
    try {
      const r = await api<any>("/api/jobs", { body: { action: "plan", site, instruction: jobInstruction(target), target, path: path ?? undefined, only_empty: true } });
      onJob(r.data.id);
    } catch (e) { setErr((e as Error).message); } finally { setBusy(false); }
  };

  if (err && !h) return <div className="pad"><p className="error">{err}</p></div>;
  if (!h) return <div className="pad muted">Loading…</div>;
  return (
    <div className="pad health">
      <h3>Content health</h3>
      <div className="health-score"><b>{h.searchReadyPercent}%</b><span className="muted small">of {h.livePages} live {h.livePages === 1 ? "page has" : "pages have"} a search description</span></div>
      <p className="small">{h.summary}</p>
      {err && <p className="error small">{err}</p>}
      {ordered(h.checks).map((c) => (
        <section key={c.key} className={`health-check ${tone(c)}`}>
          <div className="row">
            <b className="grow">{c.label}</b>
            <span className={`pill ${tone(c)}`}>{c.count}{c.outOf != null ? ` of ${c.outOf}` : ""}</span>
          </div>
          <p className="small muted">{c.why}</p>
          {c.count > 0 && (
            <div className="row">
              {c.fix?.kind === "ai_job" && c.fix.target && <button className="btn pri sm" disabled={busy} onClick={() => void planJob(c.fix!.target!, c.fix!.path)}>{c.fix.label}</button>}
              {c.fix?.kind === "media" && <button className="btn sm" onClick={() => onArea("media")}>{c.fix.label}</button>}
              {c.fix?.kind === "review" && <button className="btn sm" onClick={() => onArea("reviews")}>{c.fix.label}</button>}
              <button className="btn ghost sm" onClick={() => setOpenKey(openKey === c.key ? null : c.key)}>{openKey === c.key ? "Hide the pages" : "Show the pages"}</button>
            </div>
          )}
          {openKey === c.key && (
            <ul className="health-items">
              {c.items.map((i) => (
                <li key={i.itemId}><button className="linkish" onClick={() => onOpen(i.itemId, i.name)}>{i.name}</button>
                  <span className="muted small"> {i.path.replace(/^\/web/, "") || "/"}{i.detail ? ` · ${i.detail}` : ""}</span></li>
              ))}
              {c.count > c.items.length && <li className="muted small">and {c.count - c.items.length} more</li>}
            </ul>
          )}
        </section>
      ))}
    </div>
  );
}
