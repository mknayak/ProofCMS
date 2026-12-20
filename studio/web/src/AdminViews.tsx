import { useCallback, useEffect, useState } from "react";
import { api } from "./api";
import { alwaysOn, attempt, read, ROLE_NAMES, write, type Msg, type ReviewPolicyView } from "./admin";
import { EDITIONS, packageRows, switchLine, type Edition, type PackageRow } from "./editions";

// ------------------------------------------------------------------------------------------------------------------
// The Admin area's tabs from the prototype that weren't in Studio yet: AI agents, Users and roles, Review model, and the
// "Always on" list beside the workflow rules. Each reads ProofCMS directly; every change goes through a ProofCMS tool,
// which asks for a passkey or authenticator check where it should.
// ------------------------------------------------------------------------------------------------------------------

export function Note({ msg }: { msg: Msg }) {
  if (!msg) return null;
  return <p className={`small ${msg.tone === "error" ? "error" : msg.tone === "ok" ? "ok" : "muted"}`}>{msg.text}{" "}
    {msg.stepUp && <a href={`${msg.stepUp}?return=/step-up/done`} target="_blank" rel="noopener">Confirm in ProofCMS</a>}</p>;
}

const when = (s?: string | null) => (s ? new Date(s).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" }) : "");
const day = (s?: string | null) => (s ? new Date(s).toLocaleDateString(undefined, { dateStyle: "medium" }) : "");

/** What every change gets, whatever the rules say, worded from this site's policy. */
export function AlwaysOn({ site }: { site: string }) {
  const [p, setP] = useState<ReviewPolicyView | null>(null);
  useEffect(() => { read<ReviewPolicyView>("get_review_policy", site).then(setP).catch(() => setP(null)); }, [site]);
  if (!p) return null;
  return (
    <section className="always-on">
      <h4>Always on, for every change</h4>
      <ul>{alwaysOn(p).map((l) => <li key={l}>{l}</li>)}</ul>
    </section>
  );
}

type Agent = { name: string; kind: string; mayDo: string; changes: number; people: number; lastSeen?: string | null };

export function AgentsView({ site }: { site: string }) {
  const [v, setV] = useState<{ agents: Agent[]; note: string } | null>(null);
  const [err, setErr] = useState("");
  useEffect(() => { setV(null); read("ai_agents", site).then(setV).catch((e) => setErr((e as Error).message)); }, [site]);
  return (
    <>
      <p className="muted">AI clients sign in as a person through MCP and get that person's role. They draft and run checks, and every change is in the
        audit log under the client's name. Publishing happens only when a person approves or a rule allows it.</p>
      {err && <p className="error small">{err}</p>}
      {!v ? <p className="muted pad">Loading…</p> : (
        <table className="ac-table">
          <thead><tr><th>Agent</th><th>What it may do</th><th className="num">This month</th></tr></thead>
          <tbody>
            {v.agents.map((a) => (
              <tr key={a.name}>
                <td><b>{a.name}</b><small>{a.kind === "client" ? `${a.people} ${a.people === 1 ? "person" : "people"} · last ${when(a.lastSeen)}` : a.kind === "review" ? "ProofCMS's review agent" : "ProofCMS"}</small></td>
                <td>{a.mayDo}</td>
                <td className="num">{a.changes} {a.kind === "client" ? (a.changes === 1 ? "change" : "changes") : a.kind === "review" ? "reviews" : "published"}</td>
              </tr>
            ))}
            {v.agents.every((a) => a.kind !== "client") && <tr><td colSpan={3} className="muted">No AI client has changed content on this site this month.</td></tr>}
          </tbody>
        </table>
      )}
      {v && <p className="small muted">{v.note}</p>}
    </>
  );
}

type Person = { userId: string; name: string; email: string; active: boolean; signIn: string; inviteAccepted: boolean;
  roles: Array<{ role: string; groupId?: string | null; groupName?: string | null; global: boolean; until?: string | null }> };
type PeopleData = { people: Person[]; roleGroups: Array<{ role: string; groupId: string; groupName: string }> };

export function PeopleView({ site, meId }: { site: string; meId: string }) {
  const [v, setV] = useState<PeopleData | null>(null);
  const [msg, setMsg] = useState<Msg>(null);
  const [edit, setEdit] = useState<string | null>(null);
  const [invite, setInvite] = useState({ email: "", name: "", role: "author" });
  const load = useCallback(() => { read<PeopleData>("site_people", site).then(setV).catch((e) => setMsg({ text: (e as Error).message, tone: "error" })); }, [site]);
  useEffect(load, [load]);

  const group = (role: string) => v?.roleGroups.find((g) => g.role === role);
  const setRole = async (p: Person, role: string, on: boolean) => {
    const g = group(role);
    if (!g) return;
    const r = await attempt(() => write("manage_groups", site, { action: "update", group_id: g.groupId, ...(on ? { add_members: [p.email] } : { remove_members: [p.email] }) }), setMsg);
    if (r) load();
  };
  const sendInvite = async () => {
    const email = invite.email.trim();
    if (!email) return;
    const r = await attempt(() => write("manage_users", site, { action: "invite", email, name: invite.name.trim() || email }), setMsg);
    if (!r) return;
    const g = group(invite.role);
    if (g) await attempt(() => write("manage_groups", site, { action: "update", group_id: g.groupId, add_members: [email] }), setMsg);
    setInvite({ email: "", name: "", role: "author" });
    load();
  };

  return (
    <>
      <p className="muted">Approvers confirm with a passkey or authenticator app. Auditors can read and export proof records and the audit log only.
        Changing someone's roles asks you to confirm it's you.</p>
      <Note msg={msg} />
      {!v ? <p className="muted pad">Loading…</p> : (
        <table className="ac-table">
          <thead><tr><th>Person</th><th>Role</th><th>Sign-in</th><th /></tr></thead>
          <tbody>
            {v.people.map((p) => {
              const site_ = p.roles.filter((r) => !r.global);
              return (
                <tr key={p.userId} className={p.active ? "" : "muted"}>
                  <td><b>{p.name}</b><small>{p.email}{p.active ? "" : " · deactivated"}</small></td>
                  <td>
                    {edit === p.userId ? (
                      <span className="role-picks">
                        {ROLE_NAMES.filter(([r]) => group(r)).map(([r, label]) => {
                          const has = site_.some((x) => x.role === r);
                          const self = p.userId === meId && r === "admin";
                          return <label key={r} className="check" title={self ? "You can't remove your own Admin role." : undefined}>
                            <input type="checkbox" checked={has} disabled={self} onChange={(e) => setRole(p, r, e.target.checked)} /> {label}</label>;
                        })}
                      </span>
                    ) : (
                      <>{p.roles.map((r) => ROLE_NAMES.find(([k]) => k === r.role)?.[1] ?? r.role).filter((x, i, a) => a.indexOf(x) === i).join(", ")}
                        {p.roles.filter((r) => r.until).map((r) => <small key={r.role}>{ROLE_NAMES.find(([k]) => k === r.role)?.[1]}, read-only until {day(r.until)}</small>)}
                        {p.roles.some((r) => r.global) && <small>Some roles come from a group for every site</small>}</>
                    )}
                  </td>
                  <td><span className={`pill ${p.signIn === "Not set up yet" ? "warn" : "ok"}`}>{p.signIn}</span></td>
                  <td><button className="btn ghost sm" onClick={() => setEdit(edit === p.userId ? null : p.userId)}>{edit === p.userId ? "Done" : "Change roles"}</button></td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
      <form className="invite" onSubmit={(e) => { e.preventDefault(); void sendInvite(); }}>
        <b>Invite someone</b>
        <input aria-label="Email" type="email" placeholder="Email" value={invite.email} onChange={(e) => setInvite({ ...invite, email: e.target.value })} />
        <input aria-label="Name" placeholder="Name" value={invite.name} onChange={(e) => setInvite({ ...invite, name: e.target.value })} />
        <select aria-label="Role" value={invite.role} onChange={(e) => setInvite({ ...invite, role: e.target.value })}>
          {ROLE_NAMES.filter(([r]) => group(r)).map(([r, label]) => <option key={r} value={r}>{label}</option>)}
        </select>
        <button className="btn" type="submit" disabled={!invite.email.trim()}>Invite</button>
        <span className="small muted">They get an email to set up a passkey or authenticator app.</span>
      </form>
    </>
  );
}

type Insights = { tokensThisMonth: number; avgTokens: number; reviews: number; overBudget: number };

export function ReviewModelView({ site }: { site: string }) {
  const [p, setP] = useState<ReviewPolicyView | null>(null);
  const [ins, setIns] = useState<Insights | null>(null);
  const [msg, setMsg] = useState<Msg>(null);
  const load = useCallback(() => {
    read<ReviewPolicyView>("get_review_policy", site).then(setP).catch((e) => setMsg({ text: (e as Error).message, tone: "error" }));
    read<Insights>("review_insights", site).then(setIns).catch(() => setIns(null));
  }, [site]);
  useEffect(load, [load]);
  const toggle = async () => {
    if (!p) return;
    const r = await attempt(() => api("/api/admin/review", { method: "PUT", body: { site, patch: { enabled: !p.policy.enabled } } }), setMsg);
    if (r) load();
  };
  if (!p) return <><Note msg={msg} /><p className="muted pad">Loading…</p></>;
  const on = p.policy.enabled;
  return (
    <section className="model-card">
      <div className="model-head"><b>Review model</b>
        <span className={`pill ${on && p.modelConfigured ? "ok" : "warn"}`}>{!p.modelConfigured ? "No model connected" : on ? `On · ${p.model}` : "Off"}</span></div>
      <p>The model only reviews and suggests. It can't publish, approve or change rules: a workflow rule decides whether a change publishes on its own.</p>
      {ins && <p>This month: {ins.tokensThisMonth.toLocaleString()} tokens over {ins.reviews} {ins.reviews === 1 ? "review" : "reviews"} in the last 30 days
        {ins.avgTokens ? `, about ${Math.round(ins.avgTokens).toLocaleString()} each` : ""}. Each review is capped at {p.policy.token_budget?.toLocaleString() ?? "the site's"} tokens
        {ins.overBudget ? `, and ${ins.overBudget} went over` : ""}. Each review records the tokens it used.</p>}
      <p className="muted">{on ? "If you turn it off, every change goes to a person, and nothing publishes on its own." : "While it's off, every change goes to a person, and nothing publishes on its own."}</p>
      <Note msg={msg} />
      <button className={`btn ${on ? "ghost" : "pri"}`} onClick={toggle}>{on ? "Turn the AI review off" : "Turn the AI review on"}</button>
    </section>
  );
}

/**
 * Edition and packages: which edition the site is on, what each one does, a switch with one confirm step, and the content
 * packages installed or built in. Switching goes through manage_site action=edition, which asks for a passkey check.
 */
export function EditionView({ site, edition }: { site: string; edition: Edition }) {
  const [current, setCurrent] = useState<Edition>(edition);
  const [confirm, setConfirm] = useState<Edition | null>(null);
  const [msg, setMsg] = useState<Msg>(null);
  const [pkgs, setPkgs] = useState<PackageRow[] | null>(null);
  const [pkgErr, setPkgErr] = useState("");
  useEffect(() => { setCurrent(edition); setConfirm(null); setMsg(null); }, [site, edition]);
  useEffect(() => {
    setPkgs(null); setPkgErr("");
    read("manage_packages", site).then((l) => setPkgs(packageRows(l))).catch((e) => setPkgErr((e as Error).message));
  }, [site]);
  const doSwitch = async (to: Edition) => {
    const r = await attempt(() => write("manage_site", site, { action: "edition", edition: to }), setMsg);
    if (r) { setCurrent(to); setConfirm(null); }
  };
  return (
    <>
      <p className="muted">Both editions are the same ProofCMS with different rules for going live. Switching changes no content: pages, history
        and proof records stay where they are.</p>
      <div className="ac-two">
        {(["lite", "proof"] as Edition[]).map((e) => (
          <section key={e} className={`edition-card${current === e ? " on" : ""}`} aria-current={current === e ? "true" : undefined}>
            <h4>{EDITIONS[e].label} <span className="muted small">{EDITIONS[e].for}</span>{current === e && <span className="pill ok">This site</span>}</h4>
            <ul>{EDITIONS[e].lines.map((l) => <li key={l}>{l}</li>)}</ul>
            {current !== e && (confirm === e
              ? <div className="confirm">
                  <p className="small">{switchLine(e)}</p>
                  <button className="btn pri" onClick={() => void doSwitch(e)}>Switch to {EDITIONS[e].label}</button>{" "}
                  <button className="btn ghost" onClick={() => setConfirm(null)}>Cancel</button>
                </div>
              : <button className="btn" onClick={() => { setMsg(null); setConfirm(e); }}>Switch to {EDITIONS[e].label}…</button>)}
          </section>
        ))}
      </div>
      <Note msg={msg} />
      {msg?.tone === "ok" && <p className="small muted">Reload Studio to see the menu for this edition. <button className="btn ghost sm" onClick={() => window.location.reload()}>Reload</button></p>}
      <h4>Packages</h4>
      {pkgErr && <p className="error small">{pkgErr}</p>}
      {!pkgs && !pkgErr ? <p className="muted pad">Loading…</p> : pkgs && (
        <table className="ac-table">
          <thead><tr><th>Package</th><th>What it adds</th><th>Version</th></tr></thead>
          <tbody>
            {pkgs.map((p) => (
              <tr key={p.name}>
                <td><b>{p.name}</b><small>{p.installed ? "Installed" : "Built in, not installed"}</small></td>
                <td>{p.description ?? ""}</td>
                <td>{p.version ?? ""}</td>
              </tr>
            ))}
            {pkgs.length === 0 && <tr><td colSpan={3} className="muted">No packages.</td></tr>}
          </tbody>
        </table>
      )}
      <p className="small muted">A Developer installs or upgrades packages from an AI client with manage_packages.</p>
    </>
  );
}
