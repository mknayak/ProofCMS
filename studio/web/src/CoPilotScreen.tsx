import { useEffect, useRef, useState } from "react";
import { api, type TaskEvent } from "./api";
import { Chat, savedItems, type ChatItem, type SavedChat } from "./Chat";
import { COPILOT_CHAT, COPILOT_STARTERS, copilotEvent, endsTurn } from "./copilot";

/**
 * CoPilot: one site-wide chat grounded in the site's own content. It names the pages it used,
 * asks before every change (Confirm button) and only saves drafts; submitting and publishing stay on the page.
 */
export function CoPilotScreen({ site, onChanged }: { site: string; onChanged?: () => void }) {
  const [items, setItems] = useState<ChatItem[]>([]);
  const [saved, setSaved] = useState<SavedChat | null>(null);
  const [taskId, setTaskId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [text, setText] = useState("");
  const [error, setError] = useState("");
  const source = useRef<EventSource | null>(null);
  const taskRef = useRef<string | null>(null);
  taskRef.current = taskId;

  const close = () => {
    source.current?.close();
    source.current = null;
    const id = taskRef.current;
    if (id) void api(`/api/tasks/${id}`, { method: "DELETE" }).catch(() => {});
    setTaskId(null);
    setBusy(false);
  };

  // A new site starts clean; leaving the screen ends the task (the chat is saved on the server).
  useEffect(() => {
    setItems([]); setSaved(null); setError("");
    api<SavedChat | null>(`/api/chats?site=${encodeURIComponent(site)}&item=${encodeURIComponent(COPILOT_CHAT)}`)
      .then((c) => { if (c && c.lines.length > 0) { setSaved(c); setItems(savedItems(c)); } }).catch(() => {});
    return close;
  }, [site]); // eslint-disable-line react-hooks/exhaustive-deps

  const onEvent = (e: TaskEvent) => {
    setItems((c) => copilotEvent(c, e));
    if (endsTurn(e)) { setBusy(false); onChanged?.(); }
  };

  const send = async (message: string) => {
    if (!message.trim() || busy) return;
    setError("");
    setBusy(true);
    try {
      if (taskId) {
        await api(`/api/tasks/${taskId}/messages`, { body: { text: message } });
        return;
      }
      // Continuing a saved chat sends the AI a short summary of it, never the whole transcript.
      const { id } = await api<{ id: string }>("/api/tasks", { body: { site, mode: "copilot", text: message, continue: !!saved } });
      if (saved) setItems((c) => [...c, { kind: "info", text: "Continuing: the AI got a short summary of the chat above, not all of it." }]);
      setSaved(null);
      setTaskId(id);
      const es = new EventSource(`/api/tasks/${id}/events`);
      es.onmessage = (m) => onEvent(JSON.parse(m.data));
      source.current = es;
    } catch (e) {
      setBusy(false);
      setError((e as Error).message);
    }
  };

  const fresh = () => {
    close();
    setItems([]);
    setSaved(null);
    void api(`/api/chats?site=${encodeURIComponent(site)}&item=${encodeURIComponent(COPILOT_CHAT)}`, { method: "DELETE" }).catch(() => {});
  };

  const confirm = (id: string, allow: boolean) => { if (taskId) void api(`/api/tasks/${taskId}/confirm`, { body: { id, allow } }); };

  const submit = (e: React.FormEvent) => {
    e.preventDefault();
    const t = text.trim();
    if (!t || busy) return;
    setText("");
    void send(t);
  };

  return (
    <div className="home copilot">
      <div className="home-head"><h2 className="grow">CoPilot</h2>
        {items.length > 0 && <button className="btn ghost" onClick={fresh} disabled={busy}>Start fresh</button>}
      </div>
      {items.length === 0 ? (
        <div className="scrolly home-body">
          <p className="muted">Ask about your whole site. CoPilot answers from your own pages and names the ones it used. It asks before each change and only saves drafts; you submit and publish from the page.</p>
          <div className="copilot-starters">
            {COPILOT_STARTERS.map((s) => (
              <button key={s.label} className="card-btn copilot-starter" onClick={() => void send(s.text)} disabled={busy}>
                <b>{s.label}</b><span className="small muted">{s.text}</span>
              </button>
            ))}
          </div>
        </div>
      ) : (
        <>
          {saved && <p className="small muted copilot-saved">Your last CoPilot chat ({new Date(saved.updatedAt).toLocaleString()}). Your next message continues it.</p>}
          <Chat items={items} busy={busy} onConfirm={confirm} onSend={(t) => void send(t)} />
        </>
      )}
      {error && <div className="info error copilot-error">{error}</div>}
      <div className="comp">
        <form className="row" onSubmit={submit}>
          <textarea value={text} aria-label="Ask CoPilot" rows={2} placeholder={taskId ? "Reply…" : "Ask about your site…"}
            onChange={(e) => setText(e.target.value)}
            onKeyDown={(e) => { if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); submit(e); } }} />
          <button className="btn pri" disabled={!text.trim() || busy}>Send</button>
        </form>
        <div className="hint">Enter to send, Shift+Enter for a new line.</div>
      </div>
    </div>
  );
}
