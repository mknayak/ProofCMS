/**
 * The approver's side of a submission: why it needs a person (the workflow rule and how many approvals), the AI scores against
 * the bar, and the decision. Approve and Request changes call one ProofCMS tool each; the last approval asks for a passkey or
 * authenticator check first (ProofCMS's step-up), and Studio walks the approver through it.
 */
import { useState } from "react";
import { runAction, type ReviewView } from "./api";
import { approvalsLine, isLastApproval } from "./approvals";
import { willRecord } from "./proofs";

export type QueueEntry = {
  item: { id: string; name: string; url?: string | null; path: string };
  version: { id: string; versionNo: number; submitNote?: string | null };
  submittedBy: string; submittedByName?: string | null; submittedByYou?: boolean; ageHours: number; risk: string;
  usedOnLivePages: number; whyHere?: string | null; agentReview?: ReviewView | null; className?: string | null;
  approvals: number; requiredApprovals: number; approvedBy?: string[] | null; approvedByNames?: string[] | null; approvedByYou?: boolean;
};

const DIMS: Record<string, string> = { intent: "Intent", brand: "Brand voice", policy: "Policy", ui: "Accessibility and layout" };

export function WhyHere({ q }: { q: QueueEntry }) {
  return (
    <div className="why">
      <b>Why this needs you</b>
      {q.className && <span className="badge b-review">{q.className}</span>}
      {q.whyHere && <p className="small">{q.whyHere.replace(/\.?$/, ".")}</p>}
      <p className="small"><b>{approvalsLine(q)}</b></p>
    </div>
  );
}

/** Each AI score as a bar, with the bar it had to reach marked. */
export function ScoreBars({ review }: { review: ReviewView }) {
  return (
    <div className="sbars">
      {review.dimensions.map((d) => {
        const label = DIMS[d.dimension] ?? d.dimension;
        const rules = d.score == null && !d.error && !d.skipped;
        const value = d.score ?? null;
        const low = value != null && d.threshold != null && value < d.threshold;
        return (
          <div key={d.dimension} className={`sbar ${d.error ? "err" : low || (!d.passed && !d.skipped) ? "low" : ""}`}>
            <span className="sbar-l">{label}</span>
            <span className="sbar-track" aria-hidden="true">
              {value != null && <span className="sbar-fill" style={{ width: `${Math.max(0, Math.min(100, value))}%` }} />}
              {d.threshold != null && <span className="sbar-mark" style={{ left: `${Math.max(0, Math.min(100, d.threshold))}%` }} />}
            </span>
            <b className="sbar-n">{d.error ? "–" : d.skipped ? "–" : value ?? `${d.checks.filter((c) => c.passed).length}/${d.checks.length}`}</b>
            <span className="sbar-note small muted">
              {d.error ? "Scorer unavailable, so check this yourself."
                : d.skipped ? d.note ?? "Not checked."
                : rules ? (d.passed ? "Rules pass." : "A rule failed.")
                : low ? `Under the bar of ${d.threshold}.`
                : d.threshold != null ? `Bar ${d.threshold}.` : ""}
            </span>
          </div>
        );
      })}
    </div>
  );
}

/** Note, Request changes, Approve (or Approve and publish), with the passkey step when ProofCMS asks for it. */
export function Decision({ site, q, onDone }: { site: string; q: QueueEntry; onDone: (message: string) => void }) {
  const [note, setNote] = useState("");
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState("");
  const [stepUp, setStepUp] = useState<string | null>(null);
  const [confirmSend, setConfirmSend] = useState(false);
  const last = isLastApproval(q);
  const name = q.item.name;
  const where = q.item.url ?? q.item.path;
  const blocked = q.submittedByYou ? "You sent this one, so someone else approves it."
    : q.approvedByYou ? `You approved it already. It needs ${q.requiredApprovals - q.approvals} more from someone else.` : "";

  const approve = async () => {
    setBusy(true); setErr("");
    const r = await runAction(site, "approve", { version: q.version.id, comment: note.trim() || undefined, publishNow: true });
    setBusy(false);
    if (!r.ok) {
      if (r.stepUp || /StepUpRequired/.test(r.error)) { setStepUp(r.stepUp ?? ""); return; }
      setErr(r.error); return;
    }
    setStepUp(null);
    const data = r.result?.data ?? {};
    const done = data.approvals ?? q.approvals + 1, need = data.requiredApprovals ?? q.requiredApprovals;
    if (done < need) onDone(`Your approval is recorded (${done} of ${need}). It goes live after ${need - done} more ${need - done === 1 ? "person approves" : "people approve"}.`);
    else onDone(data.publish ? `Approved. ${name} is live at ${where}.` : `Approved. ${name} will publish as scheduled.`);
  };

  const sendBack = async () => {
    setBusy(true); setErr("");
    const r = await runAction(site, "reject", { version: q.version.id, reason: note.trim() });
    setBusy(false); setConfirmSend(false);
    if (!r.ok) { setErr(r.error); return; }
    onDone(`Sent back to ${q.submittedByName ?? "the author"} with your note.`);
  };

  return (
    <section className="decide">
      <h4>Your decision</h4>
      <label className="pfield">Note to the author
        <textarea className="note-in" rows={3} value={note} onChange={(e) => { setNote(e.target.value); setErr(""); }}
          placeholder="What to change, or a word on why it's good to go. Needed to send it back." />
      </label>
      {blocked && <p className="small muted">{blocked}</p>}
      {!blocked && (
        <div className="record-will" aria-label="What the proof record will say">
          <b>What the proof record will say</b>
          <ul>{willRecord(q).map((l) => <li key={l}>{l}</li>)}</ul>
        </div>
      )}
      <div className="acts flat">
        {confirmSend ? (
          <>
            <span className="small">Send it back to {q.submittedByName ?? "the author"} with your note?</span>
            <button className="btn danger" disabled={busy} onClick={sendBack}>Send back</button>
            <button className="btn ghost" onClick={() => setConfirmSend(false)}>Cancel</button>
          </>
        ) : (
          <>
            <button className="btn ghost" disabled={busy || !note.trim()} title={note.trim() ? undefined : "Write a note first"} onClick={() => setConfirmSend(true)}>Request changes</button>
            <button className="btn pri" disabled={busy || !!blocked} onClick={approve}>{busy ? "Working…" : last ? "Approve and publish" : "Approve"}</button>
          </>
        )}
      </div>
      <p className="small muted">{last ? `Approving publishes v${q.version.versionNo} at ${where}.` : "Your approval is recorded, and it goes live once the others approve."} Approving asks for your passkey. The proof record keeps who approved and how they confirmed it.</p>
      {err && <p className="error small" role="alert">{err}</p>}
      {stepUp !== null && (
        <StepUpDialog url={stepUp} text={last ? `${name} goes live at ${where} as soon as you confirm.` : "Your approval is recorded once you confirm."}
          busy={busy} onRetry={approve} onClose={() => setStepUp(null)} />
      )}
    </section>
  );
}

function StepUpDialog({ url, text, busy, onRetry, onClose }: { url: string; text: string; busy: boolean; onRetry: () => void; onClose: () => void }) {
  const [opened, setOpened] = useState(false);
  return (
    <div className="modal" onClick={onClose}>
      <div className="card" role="dialog" aria-label="Confirm it's you" onClick={(e) => e.stopPropagation()}>
        <h2>Confirm it's you</h2>
        <p className="small">Approving needs a passkey or authenticator check from the last 15 minutes. {text}</p>
        {opened && <p className="small muted">When ProofCMS says you're confirmed, come back and approve.</p>}
        <div className="actions">
          {!opened && url && <a className="btn pri" href={url} target="_blank" rel="noreferrer" onClick={() => setOpened(true)}>Use my passkey</a>}
          {!url && <p className="error small">ProofCMS didn't give a confirmation link. Sign in again, then approve.</p>}
          {opened && <button className="btn pri" disabled={busy} onClick={onRetry}>{busy ? "Approving…" : "Approve now"}</button>}
          <button className="btn ghost" onClick={onClose}>Cancel</button>
        </div>
      </div>
    </div>
  );
}
