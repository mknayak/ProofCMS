import type { TaskEvent } from "./api";
import type { ChatItem } from "./Chat";

/** The saved-chat key for CoPilot's one site-wide chat (matches the server). */
export const COPILOT_CHAT = "@copilot";

/** Ready-made asks: each one is grounded in the site's own content. */
export const COPILOT_STARTERS: Array<{ label: string; text: string }> = [
  { label: "Find gaps in a series", text: "Look at the posts in one of our series and tell me which topics are missing or thin. Ask me which series if it isn't clear." },
  { label: "Suggest internal links", text: "Pick a recent post and suggest internal links to and from our other pages, with the sentence each link would sit in." },
  { label: "What have we written about…", text: "Summarise what our site already says about a topic I'll name, and list the pages you used." },
  { label: "Plan the next post", text: "From what we've already published, suggest the next post to write: a title, who it's for, and three key points it should cover." },
];

/** Applies one task event to CoPilot's chat lines (the same lines the page chat shows). */
export function copilotEvent(items: ChatItem[], e: TaskEvent): ChatItem[] {
  switch (e.type) {
    case "user": return [...items, { kind: "user", text: e.text }];
    case "delta": {
      const last = items[items.length - 1];
      if (last?.kind === "assistant") return [...items.slice(0, -1), { ...last, text: last.text + e.text }];
      return [...items, { kind: "assistant", text: e.text }];
    }
    case "tool": return [...items, { kind: "tool", id: e.id, name: e.name, summary: e.summary, status: "running" }];
    case "tool_result": return items.map((i) => (i.kind === "tool" && i.id === e.id ? { ...i, status: e.ok ? "ok" : "error", result: e.summary } : i));
    case "confirm": return [...items, { kind: "confirm", id: e.id, tool: e.tool, summary: e.summary, args: e.args, state: "open" }];
    case "confirm_resolved": return items.map((i) => (i.kind === "confirm" && i.id === e.id ? { ...i, state: e.allowed ? "allowed" : "declined" } : i));
    case "step_up": return [...items, { kind: "step_up", url: e.url, action: e.action }];
    case "error": return [...items, { kind: "info", tone: "error", text: e.message }];
    case "done": return e.subtype === "success" ? items : [...items, { kind: "info", tone: "error", text: "CoPilot stopped before it finished. Send a message to carry on (your drafts are saved)." }];
    default: return items;
  }
}

/** Whether an event ends CoPilot's turn (so the composer opens again). */
export function endsTurn(e: TaskEvent): boolean {
  return e.type === "done" || e.type === "error" || e.type === "closed";
}
