import { useCallback, useEffect, useState } from "react";
import { api } from "./api";
import { isBusy, jobButtons, STATUS, targetLabel, type Job } from "./jobs";

/**
 * AI Jobs: plan one instruction over many live pages, approve it, read every before and after once the Worker has written the drafts,
 * then publish them together (Lite) or send them for approval as one set (Proof). Every step is ProofCMS's ai_jobs tool.
 */
type Msg = { text: string; tone?: "ok" | "error"; stepUp?: string } | null;

async function post(body: Record<string, unknown>) {
  const r = await fetch("/api/jobs", { method: "POST", headers: { "Content-Type": "application/json" }, credentials: "same-origin", body: JSON.stringify(body) });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw Object.assign(new Error(j.error ?? `${r.status} ${r.statusText}`), { stepUp: j.stepUp as string | undefined });
  return j;
}

const when = (s?: string | null) => (s ? new Date(s).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" }) : "");

export function JobsScreen({ site, meId, roles, openId, onOpen, onChanged }: {
  site: string; meId: string; roles: string[]; openId?: string | null; onOpen: (id: string, name: string) => void; onChanged: () => void;
}) {
  const [jobs, setJobs] = useState<Job[] | null>(null);
  const [open, setOpen] = useState<Job | null>(null);
  const [msg, setMsg] = useState<Msg>(null);
  const [busy, setBusy] = useState(false);
  const [form, setForm] = useState({ instruction: "", target: "description", field: "", schema: "", path: "/web", onlyEmpty: true });

  const load = useCallback(async () => {
    try { setJobs(await api<Job[]>(`/api/jobs?site=${encodeURIComponent(site)}`)); } catch (e) { setMsg({ text: (e as Error).message, tone: "error" }); }
  }, [site]);
  useEffect(() => { setOpen(null); setJobs(null); void load(); }, [load]);
  const refresh = useCallback(async (id: string) => {
    const j = await api<Job>(`/api/jobs?id=${encodeURIComponent(id)}`);
    setOpen(j);
    void load();
  }, [load]);
  // Opened from Content health with a job just planned: show it.
  useEffect(() => { if (openId) void refresh(openId).catch(() => undefined); }, [openId]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    if (!open || !isBusy(open.status)) return;
    const t = setInterval(() => void refresh(open.id), 3000);
    return () => clearInterval(t);
  }, [open, refresh]);

  const run = async (body: Record<string, unknown>, after?: (r: any) => void) => {
    setBusy(true); setMsg(null);
    try {
      const r = await post(body);
      setMsg({ text: r.summary ?? "Done.", tone: "ok" });
      after?.(r);
      onChanged();
    } catch (e) {
      const err = e as Error & { stepUp?: string };
      setMsg(/StepUpRequired/.test(err.message) ? { text: "Confirm it's you in ProofCMS, then try again.", tone: "error", stepUp: err.stepUp } : { text: err.message, tone: "error" });
    } finally { setBusy(false); }
  };

  const plan = () => run({
    action: "plan", site, instruction: form.instruction.trim(),
    target: form.target === "description" ? "description" : `field:${form.field.trim()}`,
    schema: form.schema.trim() || undefined, path: form.path.trim() || undefined, only_empty: form.onlyEmpty,
  }, (r) => { setOpen(r.data); setForm({ ...form, instruction: "" }); void load(); });

  const note = msg && (
    <p className={`small ${msg.tone === "error" ? "error" : "ok"}`}>{msg.text}{" "}
      {msg.stepUp && <a href={`${msg.stepUp}?return=/step-up/done`} target="_blank" rel="noopener">Confirm in ProofCMS</a>}</p>
  );

  if (open) {
    const [label, tone] = STATUS[open.status] ?? [open.status, "mute"];
    return (
      <div className="pad jobs">
        <button className="btn ghost sm" onClick={() => { setOpen(null); setMsg(null); }}>← All jobs</button>
        <h3>{open.title} <span className={`pill ${tone}`}>{label}</span></h3>
        <p className="small muted">{targetLabel(open.target)} · {open.items} {open.items === 1 ? "page" : "pages"} · planned by {open.createdByName ?? open.createdBy} {when(open.createdAt)}
          {open.tokens ? ` · ${open.tokens.toLocaleString("en")} tokens` : ` · about ${open.estimatedTokens.toLocaleString("en")} tokens`}</p>
        <blockquote className="wsource">{open.instruction}</blockquote>
        <p className="small">{open.next}</p>
        {open.error && <p className="small warn">{open.error}</p>}
        <div className="wactions">
          {jobButtons(open, meId, roles).map((b) => (
            <button key={b.action} className={`btn ${b.primary ? "pri" : b.action === "cancel" ? "ghost" : ""}`} disabled={busy}
              onClick={() => { if (b.confirm && !window.confirm(b.confirm)) return; void run({ action: b.action, id: open.id }, () => void refresh(open.id)); }}>{b.label}</button>
          ))}
        </div>
        {note}
        <table className="ac-table">
          <thead><tr><th>Page</th><th>Before</th><th>After</th></tr></thead>
          <tbody>
            {open.changes.map((c) => (
              <tr key={c.item_id}>
                <td><button className="linkish" onClick={() => onOpen(c.item_id, c.name)}>{c.name}</button><small>{c.path.replace(/^\/web/, "") || "/"}</small></td>
                <td className="muted">{c.before || "(empty)"}</td>
                <td>{c.error ? <span className="error small">Not written: {c.error}</span> : c.after ?? <span className="muted">{isBusy(open.status) ? "Writing…" : "Not written yet"}</span>}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    );
  }

  return (
    <div className="pad jobs">
      <h3>AI Jobs</h3>
      <p className="muted small">One instruction over many live pages, such as writing every missing search description. You see which pages it would change
        before anything runs, and nothing goes live until you publish the result. Pages with a draft in progress are left out.</p>
      <section className="jobplan">
        <h4>Plan a job</h4>
        <textarea rows={3} placeholder="What should it write? For example: a search description that says what the reader learns, in plain words."
          value={form.instruction} onChange={(e) => setForm({ ...form, instruction: e.target.value })} />
        <div className="row">
          <label className="small">Write{" "}
            <select value={form.target} onChange={(e) => setForm({ ...form, target: e.target.value })}>
              <option value="description">the search description</option>
              <option value="field">a text field</option>
            </select>
          </label>
          {form.target === "field" && <input placeholder="field name, e.g. summary" value={form.field} onChange={(e) => setForm({ ...form, field: e.target.value })} />}
          <input placeholder="page type (optional)" value={form.schema} onChange={(e) => setForm({ ...form, schema: e.target.value })} />
          <input placeholder="section, e.g. /blog" value={form.path} onChange={(e) => setForm({ ...form, path: e.target.value })} />
          <label className="small"><input type="checkbox" checked={form.onlyEmpty} onChange={(e) => setForm({ ...form, onlyEmpty: e.target.checked })} /> only where it's empty</label>
        </div>
        <button className="btn pri" disabled={busy || !form.instruction.trim() || (form.target === "field" && !form.field.trim())} onClick={() => void plan()}>Plan it</button>
      </section>
      {note}
      {!jobs ? <p className="muted pad">Loading…</p> : jobs.length === 0 ? <p className="muted">No jobs yet.</p> : (
        <table className="ac-table">
          <thead><tr><th>Job</th><th>Status</th><th className="num">Pages</th><th>Planned</th></tr></thead>
          <tbody>
            {jobs.map((j) => {
              const [label, tone] = STATUS[j.status] ?? [j.status, "mute"];
              return (
                <tr key={j.id}>
                  <td><button className="linkish" onClick={() => { setMsg(null); setOpen(j); }}>{j.title}</button><small>{targetLabel(j.target)}</small></td>
                  <td><span className={`pill ${tone}`}>{label}</span></td>
                  <td className="num">{j.items}</td>
                  <td className="small muted">{when(j.createdAt)}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
    </div>
  );
}
