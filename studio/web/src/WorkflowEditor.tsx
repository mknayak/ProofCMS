/**
 * Workflow rules, as an Admin edits them in the Admin console's Rules tab: which review path each kind of content takes.
 * The rules are part of the site's versioned review rules, so a change is proposed, dry-run and approved by a second Admin
 * (with a passkey) like any other rules change. "Try a page" asks ProofCMS which path a page would take under the edited rules.
 */
import { useEffect, useRef, useState } from "react";
import { api, type ContentList, type ReviewPathView } from "./api";
import { PathSteps } from "./PageEditor";
import {
  listOf, matchText, MAX_APPROVALS, MAX_CLASSES, moveRule, newRule, pathText, problems, withAiReview, withPublish,
  type WfClass, type WfPath, type Workflow,
} from "./workflowRules";

type PageType = { key: string; name: string; status: string };
type TryResult = { item: { name?: string; title?: string }; pageType?: string | null; url: string; tags: string[]; path: ReviewPathView; problems: string[] };

export function WorkflowEditor({ site, value, onChange }: { site: string; value: Workflow; onChange: (w: Workflow) => void }) {
  const [types, setTypes] = useState<PageType[]>([]);
  useEffect(() => {
    api<PageType[]>(`/api/page-types?site=${encodeURIComponent(site)}`).then((all) => setTypes(all.filter((t) => t.status === "active")), () => setTypes([]));
  }, [site]);
  const issues = problems(value);
  const setRule = (i: number, c: WfClass) => onChange({ ...value, classes: value.classes.map((x, j) => (j === i ? c : x)) });
  const remove = (i: number) => onChange({ ...value, classes: value.classes.filter((_, j) => j !== i) });
  const add = () => onChange({ ...value, classes: [...value.classes, newRule(value.classes.map((c) => c.id))] });

  return (
    <section className="wf">
      <h4>Workflow rules</h4>
      <p className="small muted">When an author submits, ProofCMS picks a review path from these rules. The first rule that matches wins, and authors can't change it.</p>
      <datalist id="wf-page-types">{types.map((t) => <option key={t.key} value={t.key}>{t.name}</option>)}</datalist>
      {value.classes.map((c, i) => (
        <div className="wf-rule" key={i}>
          <div className="ac-row">
            <b>{i + 1}.</b>
            <input className="wf-name" aria-label={`Rule ${i + 1} name`} value={c.name} onChange={(e) => setRule(i, { ...c, name: e.target.value })} />
            <span className="small muted">id {c.id}</span>
            <span className="sp" />
            <button className="btn ghost sm" disabled={i === 0} aria-label="Move up" onClick={() => onChange({ ...value, classes: moveRule(value.classes, i, -1) })}>↑</button>
            <button className="btn ghost sm" disabled={i === value.classes.length - 1} aria-label="Move down" onClick={() => onChange({ ...value, classes: moveRule(value.classes, i, 1) })}>↓</button>
            <button className="btn ghost sm danger" onClick={() => remove(i)}>Remove</button>
          </div>
          <div className="ac-grid">
            <ListInput label="Page types" list="wf-page-types" placeholder="BlogPost" value={c.match.schemas ?? []} kind="schemas"
              onChange={(v) => setRule(i, { ...c, match: { ...c.match, schemas: v } })} />
            <ListInput label="Sections" placeholder="/legal, /pricing" value={c.match.paths ?? []} kind="paths"
              onChange={(v) => setRule(i, { ...c, match: { ...c.match, paths: v } })} />
            <ListInput label="Tags (the page's tags field)" placeholder="policy" value={c.match.tags ?? []} kind="tags"
              onChange={(v) => setRule(i, { ...c, match: { ...c.match, tags: v } })} />
          </div>
          <p className="small muted">Matches {matchText(c.match)}.</p>
          <PathFields path={c} onChange={(p) => setRule(i, { ...c, ...p })} />
        </div>
      ))}
      <div className="ac-row">
        <button className="btn ghost" disabled={value.classes.length >= MAX_CLASSES} onClick={add}>+ Add a rule</button>
        {value.classes.length >= MAX_CLASSES && <span className="small muted">{MAX_CLASSES} rules is the most.</span>}
      </div>
      <div className="wf-rule">
        <b>Everything else</b>
        <p className="small muted">Pages no rule matches.</p>
        <PathFields path={value.otherwise} onChange={(p) => onChange({ ...value, otherwise: { ...value.otherwise, ...p } })} />
      </div>
      {issues.length > 0 && <div className="error small" role="alert"><b>Fix these before proposing:</b><ul>{issues.map((m) => <li key={m}>{m}</li>)}</ul></div>}
      <details className="small">
        <summary>Always on</summary>
        <ul>
          <li>The rule comes from page type, section or tag, set here. AI never picks the rule.</li>
          <li>An edit can't move a live page onto an easier path: the stricter of the live and draft rules applies.</li>
          <li>AI can only add review. A score under the bar sends the page to a person, or back to the author if the rule says so.</li>
          <li>Errors from the rule checks always block submitting.</li>
          <li>Publishing on its own needs AI review, and with no model connected it goes to a person instead.</li>
          <li>Auto publish runs as the AI agent account. History records the rule and the scores, and the previous version can be made live again.</li>
        </ul>
      </details>
      <TryPage site={site} workflow={value} />
    </section>
  );
}

function PathFields({ path, onChange }: { path: WfPath; onChange: (p: WfPath) => void }) {
  const ai = path.ai_review !== false;
  const auto = path.publish === "auto" && ai;
  const bars = [...new Set([70, 80, 90, ...(path.bar != null ? [path.bar] : [])])].sort((a, b) => a - b);
  return (
    <>
      <div className="wf-fields">
        <Seg label="AI review" value={ai ? "on" : "off"} options={[["on", "On"], ["off", "Off"]]} onPick={(v) => onChange(withAiReview(path, v === "on"))} />
        <Seg label="Who publishes" value={auto ? "auto" : "people"} options={[["people", "A person approves"], ["auto", "Publishes on its own"]]}
          onPick={(v) => onChange(withPublish(path, v as "people" | "auto"))} />
        {ai && <Seg label="Score bar for every dimension" value={path.bar == null ? "site" : String(path.bar)}
          options={[["site", "Site's"], ...bars.map((b) => [String(b), String(b)] as [string, string])]}
          onPick={(v) => onChange({ ...path, bar: v === "site" ? null : Number(v) })} />}
        {!auto && <Seg label="People who must approve" value={String(path.approvals ?? 1)}
          options={Array.from({ length: MAX_APPROVALS }, (_, k) => [String(k + 1), String(k + 1)] as [string, string])}
          onPick={(v) => onChange({ ...path, approvals: Number(v) })} />}
        {auto && <Seg label="Under the bar" value={path.on_fail === "return" ? "return" : "person"}
          options={[["person", "A person looks"], ["return", "Back to the author"]]} onPick={(v) => onChange({ ...path, on_fail: v })} />}
      </div>
      <p className="small"><b>Path:</b> {pathText(path)}</p>
    </>
  );
}

function Seg({ label, value, options, onPick }: { label: string; value: string; options: Array<[string, string]>; onPick: (v: string) => void }) {
  return (
    <div className="wf-seg">
      <span className="small muted">{label}</span>
      <div className="seg sm" role="group" aria-label={label}>
        {options.map(([v, l]) => <button key={v} type="button" className={value === v ? "on" : ""} aria-pressed={value === v} onClick={() => onPick(v)}>{l}</button>)}
      </div>
    </div>
  );
}

/** A comma separated list that keeps what's being typed, and hands a clean list up. */
function ListInput({ label, value, onChange, kind, placeholder, list }: {
  label: string; value: string[]; onChange: (v: string[]) => void; kind: "schemas" | "paths" | "tags"; placeholder?: string; list?: string;
}) {
  const [raw, setRaw] = useState(value.join(", "));
  useEffect(() => { if (listOf(raw, kind).join("|") !== value.join("|")) setRaw(value.join(", ")); }, [value.join("|")]); // eslint-disable-line react-hooks/exhaustive-deps
  return <label>{label}<input value={raw} list={list} placeholder={placeholder}
    onChange={(e) => { setRaw(e.target.value); onChange(listOf(e.target.value, kind)); }} onBlur={() => setRaw(listOf(raw, kind).join(", "))} /></label>;
}

/** Which path a page would take under the rules as edited. Reads only; nothing changes until the rules are approved. */
function TryPage({ site, workflow }: { site: string; workflow: Workflow }) {
  const [pages, setPages] = useState<ContentList["rows"]>([]);
  const [pick, setPick] = useState("");
  const [result, setResult] = useState<TryResult | null>(null);
  const [err, setErr] = useState("");
  const seq = useRef(0);
  useEffect(() => {
    api<ContentList>(`/api/content?site=${encodeURIComponent(site)}&take=200&sort=edited`)
      .then((c) => { setPages(c.rows); if (c.rows[0]) setPick((p) => p || c.rows[0].itemId); }, (e) => setErr((e as Error).message));
  }, [site]);
  const key = JSON.stringify(workflow);
  useEffect(() => {
    if (!pick) return;
    const n = ++seq.current;
    const t = setTimeout(async () => {
      try {
        const r = await api<TryResult>("/api/review-admin/try_review_path", { method: "POST", body: { site, args: { item: pick, body: workflow } } });
        if (n === seq.current) { setResult(r); setErr(""); }
      } catch (e) { if (n === seq.current) { setResult(null); setErr((e as Error).message); } }
    }, 300);
    return () => clearTimeout(t);
  }, [site, pick, key]); // eslint-disable-line react-hooks/exhaustive-deps
  return (
    <div className="wf-try">
      <h4>Try a page</h4>
      <p className="small muted">See which path a page would take under the rules above, before you propose them.</p>
      <select aria-label="Page to try" value={pick} onChange={(e) => setPick(e.target.value)}>
        {pages.map((p) => <option key={p.itemId} value={p.itemId}>{p.title} ({p.url ?? p.path})</option>)}
      </select>
      {err && <p className="small error">{err}</p>}
      {result && <>
        <p className="small muted">{[result.pageType && `Page type ${result.pageType}`, `address ${result.url}`, result.tags.length ? `tags ${result.tags.join(", ")}` : "no tags"].filter(Boolean).join(" · ")}</p>
        <PathSteps path={result.path} />
      </>}
    </div>
  );
}
