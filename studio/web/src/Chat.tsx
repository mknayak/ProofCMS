import { useEffect, useRef } from "react";

/** One line of a Studio chat, as the browser shows it. */
export type ChatItem =
  | { kind: "user"; text: string }
  | { kind: "assistant"; text: string }
  | { kind: "tool"; id: string; name: string; summary: string; status: "running" | "ok" | "error"; result?: string }
  | { kind: "confirm"; id: string; tool: string; summary: string; args: Record<string, unknown>; state: "open" | "allowed" | "declined" }
  | { kind: "info"; text: string; tone?: "error" }
  | { kind: "step_up"; url: string; action: string };

/** The message list shared by the page chat and CoPilot: replies, tool steps, Confirm buttons and step-up prompts. */
export function Chat({ items, busy, onConfirm, onSend }: { items: ChatItem[]; busy: boolean; onConfirm: (id: string, allow: boolean) => void; onSend: (text: string) => void }) {
  const end = useRef<HTMLDivElement>(null);
  // Braces matter: scrollIntoView returns a Promise in current browsers, and an effect's return value is its cleanup.
  useEffect(() => { void end.current?.scrollIntoView({ behavior: "smooth" }); }, [items]);
  return (
    <div className="scrolly msgs">
      {items.map((i, n) => {
        switch (i.kind) {
          case "user": return <div key={n} className="m me">{i.text}</div>;
          case "assistant": return <div key={n} className="m ai">{i.text}</div>;
          case "info": return <div key={n} className={`info ${i.tone ?? ""}`}>{i.text}</div>;
          case "step_up": return (
            <div key={n} className="confirm">
              <div><strong>Confirm it's you</strong> to {i.action.replace(/_/g, " ")}: publishing and admin changes need a passkey or authenticator check from the last 15 minutes.</div>
              <div className="actions">
                <a className="btn pri" href={`${i.url}?return=/step-up/done`} target="_blank" rel="noopener">Confirm in ProofCMS</a>
                <button className="btn ghost" onClick={() => onSend("Done, I confirmed it's me. Please try again.")}>I've confirmed, retry</button>
              </div>
            </div>
          );
          case "tool":
            return (
              <div key={n} className={`tool ${i.status}`} title={i.result}>
                <span className="dot" /> <span>{i.summary}{i.result && i.status !== "running" ? <span className="muted"> — {i.result}</span> : null}</span>
              </div>
            );
          case "confirm":
            return (
              <div key={n} className={`confirm ${i.state}`}>
                <div><strong>Confirm:</strong> {i.summary}</div>
                <details><summary className="small muted">Details</summary><pre>{JSON.stringify(i.args, null, 2)}</pre></details>
                {i.state === "open" ? (
                  <div className="actions">
                    <button className="btn pri" onClick={() => onConfirm(i.id, true)}>{i.tool.startsWith("approve") || i.tool === "publish" ? "Yes, do it" : "Confirm"}</button>
                    <button className="btn ghost" onClick={() => onConfirm(i.id, false)}>Decline</button>
                  </div>
                ) : <div className="small muted">{i.state === "allowed" ? "Confirmed" : "Declined"}</div>}
              </div>
            );
        }
      })}
      {busy && <div className="typing muted">Working…</div>}
      <div ref={end} />
    </div>
  );
}

/** A chat saved on the server (per page, or CoPilot's one site-wide chat). */
export type SavedChat = { site: string; item: string | null; title: string; updatedAt: string; lines: Array<{ kind: "user" | "assistant" | "tool" | "info"; text: string; ok?: boolean }> };

/** A saved chat as chat lines, for showing it without resending it. */
export function savedItems(c: SavedChat): ChatItem[] {
  return c.lines.map((l, i): ChatItem => l.kind === "tool"
    ? { kind: "tool", id: `saved-${i}`, name: "", summary: l.text, status: l.ok === false ? "error" : "ok" }
    : l.kind === "info" ? { kind: "info", text: l.text, tone: "error" } : { kind: l.kind, text: l.text });
}
