import { useCallback, useEffect, useState } from "react";
import { api } from "./api";
import { defaultPicks, sendLabel, waitingOn, type ChangeSetView, type FindResult } from "./changeSetHelpers";

// ------------------------------------------------------------------------------------------------------------------
// "Change something everywhere" (author) and a change set's review (approver). The change is the exact text given, found
// and replaced by ProofCMS, not by AI. A person approves or sends back the whole set, and it publishes in one go.
// ------------------------------------------------------------------------------------------------------------------

type Problem = { text: string; stepUp?: string } | null;

async function post<T = any>(path: string, body: unknown): Promise<T> {
  const r = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, credentials: "same-origin", body: JSON.stringify(body) });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw Object.assign(new Error(j.error ?? `${r.status} ${r.statusText}`), { stepUp: j.stepUp as string | undefined });
  return j as T;
}

function ProblemNote({ p }: { p: Problem }) {
  if (!p) return null;
  return <p className="error" role="alert">{p.stepUp ? "Confirm it's you in ProofCMS, then press the button again." : p.text}{" "}
    {p.stepUp && <a href={`${p.stepUp}?return=/step-up/done`} target="_blank" rel="noopener">Confirm in ProofCMS</a>}</p>;
}

export function useChangeSets(site: string, tick = 0) {
  const [sets, setSets] = useState<ChangeSetView[]>([]);
  const load = useCallback(() => {
    if (!site) return;
    api<ChangeSetView[]>(`/api/change-sets?site=${encodeURIComponent(site)}&status=pending`).then(setSets).catch(() => setSets([]));
  }, [site]);
  useEffect(load, [load, tick]);
  return { sets, reload: load };
}

export function ChangeEverywhere({ site, onDone, onOpen }: { site: string; onDone: (text: string) => void; onOpen: (id: string, name: string) => void }) {
  const [find, setFind] = useState("");
  const [replace, setReplace] = useState("");
  const [matchCase, setMatchCase] = useState(true);
  const [found, setFound] = useState<FindResult | null>(null);
  const [picks, setPicks] = useState<Record<string, boolean>>({});
  const [why, setWhy] = useState<Record<string, string>>({});
  const [note, setNote] = useState("");
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<Problem>(null);
  const [sent, setSent] = useState<ChangeSetView | null>(null);

  const look = async () => {
    setBusy(true); setProblem(null); setSent(null);
    try {
      const r = await post<FindResult>("/api/find-everywhere", { site, find, replace, matchCase });
      setFound(r); setPicks(defaultPicks(r.found)); setWhy({});
    } catch (e) { setProblem({ text: (e as Error).message }); }
    setBusy(false);
  };
  const keep = found?.found.filter((p) => picks[p.itemId] && p.status !== "in_review") ?? [];
  const send = async () => {
    if (!found) return;
    setBusy(true); setProblem(null);
    try {
      const leftOut = Object.fromEntries(found.found.filter((p) => !picks[p.itemId] && why[p.itemId]?.trim()).map((p) => [p.itemId, why[p.itemId].trim()]));
      const r = await post<{ summary: string; data: ChangeSetView }>("/api/change-sets",
        { site, find: found.find, replace: found.replace, items: keep.map((p) => p.itemId), note, leftOut, matchCase });
      setSent(r.data); setFound(null); onDone(r.summary);
    } catch (e) { setProblem({ text: (e as Error).message, stepUp: (e as any).stepUp }); }
    setBusy(false);
  };

  return (
    <div className="home change-everywhere">
      <div className="scrolly home-body">
        <h1>Change something everywhere</h1>
        <p className="muted">A name, price or link on every page and shared item, sent as one change set. A person approves or sends back the whole set, and it
          goes live in one go. ProofCMS finds the exact words you give; nothing is rewritten by AI.</p>
        <form className="ce-form" onSubmit={(e) => { e.preventDefault(); void look(); }}>
          <label>Change<input value={find} onChange={(e) => setFind(e.target.value)} placeholder="AI for .NET" required /></label>
          <label>to<input value={replace} onChange={(e) => setReplace(e.target.value)} placeholder="AI for .NET Developers" /></label>
          <label className="check"><input type="checkbox" checked={matchCase} onChange={(e) => setMatchCase(e.target.checked)} /> Match capital letters</label>
          <button className="btn pri" type="submit" disabled={busy || find.trim().length < 2}>{busy && !found ? "Finding…" : "Find"}</button>
        </form>
        <ProblemNote p={problem} />
        {sent && (
          <div className="home-card ok-card" role="status">
            <span><b>Sent “{sent.title}”</b> for approval: {sent.items.length} {sent.items.length === 1 ? "item" : "items"}. A person approves or sends back the whole
              set. {sent.why}</span>
          </div>
        )}
        {found && (
          <>
            <p><b>{found.summary}</b> {found.found.length > 0 && "Untick anything that should stay as it is."}</p>
            <section className="ce-list">
              {found.found.map((p) => {
                const locked = p.status === "in_review";
                return (
                  <div key={p.itemId} className={`ce-row ${locked ? "locked" : ""}`}>
                    <label className="check">
                      <input type="checkbox" disabled={locked} checked={!!picks[p.itemId] && !locked} onChange={(e) => setPicks({ ...picks, [p.itemId]: e.target.checked })} />
                      <b>{p.name}</b>
                    </label>
                    <span className="muted small">{p.url ?? p.path} · {p.where}{p.count > 1 ? ` · ${p.count} times` : ""}{p.kind !== "page" ? " · shared item" : ""}</span>
                    <span className="ce-diff"><del>{p.before}</del><ins>{p.after}</ins></span>
                    {p.note && <span className={`small ${locked ? "muted" : "warn-text"}`}>{p.note}</span>}
                    {!locked && !picks[p.itemId] && (
                      <input className="ce-why" aria-label={`Why ${p.name} stays as it is`} placeholder="Why it stays as it is (optional, the approver sees it)"
                        value={why[p.itemId] ?? ""} onChange={(e) => setWhy({ ...why, [p.itemId]: e.target.value })} />
                    )}
                    <button className="linkish small" type="button" onClick={() => onOpen(p.itemId, p.name)}>Open</button>
                  </div>
                );
              })}
            </section>
            {found.found.length > 0 && (
              <div className="ce-send">
                <input aria-label="Note for the approver" placeholder="Note for the approver (optional)" value={note} onChange={(e) => setNote(e.target.value)} />
                <button className="btn pri" disabled={busy || keep.length === 0} onClick={send}>{busy ? "Sending…" : sendLabel(keep.length)}</button>
              </div>
            )}
          </>
        )}
      </div>
    </div>
  );
}

/** The approver's view of one change set: every change, what was left out and why, then Approve all or Send back. */
export function ChangeSetReview({ set, canDecide, onDecided }: { set: ChangeSetView; canDecide: boolean; onDecided: (text: string) => void }) {
  const [note, setNote] = useState("");
  const [back, setBack] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<Problem>(null);
  const decide = async (action: "approve" | "send_back") => {
    if (action === "send_back" && !note.trim()) { setBack(true); return; }
    setBusy(true); setProblem(null);
    try {
      const r = await post<{ summary: string }>(`/api/change-sets/${encodeURIComponent(set.id)}/decide`, { action, note });
      onDecided(r.summary);
    } catch (e) { setProblem({ text: (e as Error).message, stepUp: (e as any).stepUp }); }
    setBusy(false);
  };
  const wait = waitingOn(set);
  return (
    <div className="rev cs-rev">
      <p className="kicker">CHANGE SET · {set.items.length} ITEMS · FROM {(set.createdByName ?? set.createdBy).toUpperCase()}{set.agent && !["Studio", "browser"].includes(set.agent) ? ` VIA ${set.agent.toUpperCase()}` : ""}</p>
      <h3>{set.title}</h3>
      <p className="muted">Approve or send back the whole set. It goes live in one publish, so visitors never see half of it.</p>
      <div className="why-box"><small>WHY THIS NEEDS YOU</small><span>{set.why}</span></div>
      {set.note && <p className="quote">Their note: “{set.note}”</p>}
      <h4>The changes</h4>
      <ul className="plain cs-changes">
        {set.changes.map((c) => (
          <li key={c.item_id}><b>{c.name}</b> <span className="muted small">{c.url ?? c.path} · {c.where}</span>
            <span className="ce-diff"><del>{c.before}</del><ins>{c.after}</ins></span>
            {c.note && <span className="small muted">{c.note}</span>}</li>
        ))}
      </ul>
      {set.leftOut.length > 0 && <>
        <h4>Left out on purpose</h4>
        <ul className="plain">{set.leftOut.map((l) => <li key={l.item_id}>{l.item_id}: “{l.why}”</li>)}</ul>
      </>}
      {wait && <p className="small">So far: {wait}.</p>}
      <ProblemNote p={problem} />
      {canDecide && (
        <div className="decide">
          {back && <textarea rows={2} value={note} onChange={(e) => setNote(e.target.value)} placeholder="What should change? The author sees this." />}
          <div className="acts flat">
            <button className="btn pri" disabled={busy} onClick={() => decide("approve")}>Approve all {set.items.length}</button>
            <button className="btn ghost" disabled={busy || (back && !note.trim())} onClick={() => decide("send_back")}>Send back</button>
          </div>
          <p className="small muted">You'll confirm with your passkey or authenticator app.</p>
        </div>
      )}
    </div>
  );
}
