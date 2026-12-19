import { api } from "./api";

// The Admin area's words for what the rules always do, worked out from the site's review policy. No React, so it's tested on its own.

export type ReviewPolicyView = {
  policy: {
    enabled: boolean; general_knowledge?: boolean; token_budget?: number;
    manual_approval?: { new_url?: boolean; url_change?: boolean; schemas?: string[]; paths?: string[] };
  };
  modelConfigured: boolean; model: string;
};

/** "Always on, for every change": only what ProofCMS actually enforces for this site. */
export function alwaysOn(p: ReviewPolicyView): string[] {
  const m = p.policy.manual_approval ?? {};
  const toPerson = [
    ...(m.paths ?? []).map((x) => `pages under ${x}`),
    ...(m.schemas ?? []).map((x) => `${x} items`),
    ...(m.new_url ? ["new addresses"] : []),
    ...(m.url_change ? ["address changes"] : []),
  ];
  const lines = [
    "Code checks on every draft: broken links, images without alt text, banned terms and search basics",
    p.policy.enabled
      ? p.policy.general_knowledge === false
        ? "Every factual claim needs a key fact or one of your sources, or the review fails it"
        : "Factual claims are checked against your key facts and sources, and the rest is marked as general knowledge"
      : "The AI review is off, so every change goes to a person",
    ...(toPerson.length ? [`Always to a person: ${joinList(toPerson)}`] : []),
    "Approvers confirm with a passkey or authenticator app",
    p.modelConfigured ? "If the AI review fails, a person checks the change" : "No review model is connected, so nothing publishes on its own",
    "Every version that goes live gets a signed proof record",
  ];
  return lines;
}

export function joinList(items: string[]): string {
  return items.length <= 1 ? (items[0] ?? "") : `${items.slice(0, -1).join(", ")} and ${items[items.length - 1]}`;
}

/** Roles in the order the Admin area lists them, with their plain names. */
export const ROLE_NAMES: Array<[string, string]> = [["admin", "Admin"], ["approver", "Approver"], ["author", "Author"], ["developer", "Developer"], ["auditor", "Auditor"]];

export type Msg = { text: string; tone?: "ok" | "error"; stepUp?: string } | null;

export const read = <T = any,>(tool: string, site: string, q: Record<string, string | number | undefined> = {}) => {
  const p = new URLSearchParams({ site });
  for (const [k, v] of Object.entries(q)) if (v !== undefined && v !== "") p.set(k, String(v));
  return api<T>(`/api/review-admin/${tool}?${p}`);
};
export const write = (tool: string, site: string, args: Record<string, unknown>) => api(`/api/review-admin/${tool}`, { method: "POST", body: { site, args } });

export async function attempt(fn: () => Promise<any>, setMsg: (m: Msg) => void): Promise<any> {
  try {
    const r = await fn();
    setMsg({ text: r?.summary ?? "Done.", tone: "ok" });
    return r;
  } catch (e) {
    const m = (e as Error).message;
    if (/StepUpRequired/.test(m)) {
      const cfg = await api<{ stepUpUrl: string }>("/api/auth-config").catch(() => null);
      setMsg({ text: "Confirm it's you in ProofCMS, then try again.", tone: "error", stepUp: cfg?.stepUpUrl });
    } else setMsg({ text: m, tone: "error" });
    return null;
  }
}

