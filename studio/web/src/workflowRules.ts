/**
 * Workflow rules as the Admin edits them: the `workflow` part of the site's versioned review rules.
 * Kept in step with ProofCMS's WorkflowRules (src/ProofCMS.Workflow/WorkflowRules.cs), which checks every proposal again.
 */

export type WfMatch = { schemas?: string[]; paths?: string[]; tags?: string[] };
export type WfPath = { ai_review?: boolean; publish?: "people" | "auto" | string; bar?: number | null; approvals?: number; on_fail?: "person" | "return" | string };
export type WfClass = WfPath & { id: string; name: string; match: WfMatch };
export type Workflow = { classes: WfClass[]; otherwise: WfPath };

export const MAX_CLASSES = 20;
export const MAX_APPROVALS = 3;
const ID = /^[a-z0-9][a-z0-9-]{0,39}$/;

/** The workflow in a rules body, or a starting point when the site has none yet (everything goes to one person, as before). */
export function workflowOf(rules: { workflow?: Partial<Workflow> | null } | null | undefined): Workflow {
  const w = rules?.workflow;
  return {
    classes: (w?.classes ?? []).map((c) => ({ ...c, match: { ...c.match } })),
    otherwise: { publish: "people", approvals: 1, ...(w?.otherwise ?? {}) },
  };
}

/** A rule id from its name: lower case letters, digits and hyphens, unique among the others. */
export function ruleId(name: string, taken: string[]): string {
  const base = name.toLowerCase().normalize("NFKD").replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 36) || "rule";
  let id = base === "otherwise" ? "rule" : base;
  for (let n = 2; taken.includes(id); n++) id = `${base}-${n}`;
  return id;
}

export function newRule(taken: string[], name = "New rule"): WfClass {
  return { id: ruleId(name, taken), name, match: { schemas: [], paths: [], tags: [] }, ai_review: true, publish: "people", approvals: 1, on_fail: "person" };
}

/** Moves a rule up (-1) or down (+1); order matters because the first match wins. */
export function moveRule<T>(list: T[], i: number, dir: -1 | 1): T[] {
  const j = i + dir;
  if (j < 0 || j >= list.length) return list;
  const next = list.slice();
  [next[i], next[j]] = [next[j], next[i]];
  return next;
}

/** Comma or line separated text to a clean list; sections always start with a slash. */
export function listOf(text: string, kind: "schemas" | "paths" | "tags" = "tags"): string[] {
  const items = text.split(/[\n,]/).map((x) => x.trim()).filter(Boolean)
    .map((x) => kind === "paths" ? "/" + x.replace(/^\/+|\/+$/g, "") : x);
  return [...new Set(items)];
}

/** "page type BlogPost, section /legal or tag policy" */
export function matchText(m: WfMatch): string {
  const parts = [
    ...(m.schemas ?? []).map((x) => `page type ${x}`),
    ...(m.paths ?? []).map((x) => `section ${x}`),
    ...(m.tags ?? []).map((x) => `tag ${x}`),
  ];
  if (parts.length === 0) return "nothing yet";
  return parts.length === 1 ? parts[0] : `${parts.slice(0, -1).join(", ")} or ${parts[parts.length - 1]}`;
}

/** The path in plain words, as ProofCMS describes it on the review record. */
export function pathText(p: WfPath): string {
  const ai = p.ai_review !== false;
  if (p.publish === "auto" && ai) {
    const bar = p.bar != null ? `${p.bar} or more` : "at the site's thresholds";
    return `Publishes on its own when every AI score is ${bar}, otherwise ${p.on_fail === "return" ? "goes back to the author" : "goes to a person"}.`;
  }
  const n = p.approvals ?? 1;
  return `${n} ${n === 1 ? "person approves" : "people approve"}${ai ? " after AI review" : ""}.`;
}

/** Sets how a rule publishes; auto publish needs AI scores, so it turns AI review on. */
export function withPublish<T extends WfPath>(p: T, publish: "people" | "auto"): T {
  return publish === "auto" ? { ...p, publish, ai_review: true } : { ...p, publish };
}

/** Turning AI review off means a person always decides. */
export function withAiReview<T extends WfPath>(p: T, on: boolean): T {
  return on ? { ...p, ai_review: true } : { ...p, ai_review: false, publish: "people" };
}

/** Problems ProofCMS would refuse, so the Admin sees them before proposing. */
export function problems(w: Workflow, minBar = 0): string[] {
  const out: string[] = [];
  if (w.classes.length > MAX_CLASSES) out.push(`There are ${w.classes.length} rules; the most is ${MAX_CLASSES}.`);
  const seen = new Set<string>();
  w.classes.forEach((c, i) => {
    const label = `Rule ${i + 1}${c.name ? ` (${c.name})` : ""}`;
    if (!ID.test(c.id)) out.push(`${label}: its id must be lower case letters, digits and hyphens.`);
    else if (c.id === "otherwise") out.push(`${label}: "otherwise" is kept for everything else.`);
    else if (seen.has(c.id)) out.push(`${label}: its id ${c.id} is used twice.`);
    seen.add(c.id);
    if (!c.name.trim()) out.push(`${label}: give it a name.`);
    const m = c.match ?? {};
    if (!(m.schemas?.length || m.paths?.length || m.tags?.length)) out.push(`${label}: pick at least one page type, section or tag to match.`);
    out.push(...pathProblems(c, label, minBar));
  });
  out.push(...pathProblems(w.otherwise, "Everything else", minBar));
  return out;
}

function pathProblems(p: WfPath, label: string, minBar: number): string[] {
  const out: string[] = [];
  if (p.publish === "auto" && p.ai_review === false) out.push(`${label}: publishing on its own needs AI review on.`);
  if (p.bar != null && (!Number.isInteger(p.bar) || p.bar < minBar || p.bar > 100)) out.push(`${label}: the score bar must be a whole number from ${minBar} to 100.`);
  if (p.approvals != null && (!Number.isInteger(p.approvals) || p.approvals < 1 || p.approvals > MAX_APPROVALS)) out.push(`${label}: approvals must be 1 to ${MAX_APPROVALS}.`);
  return out;
}
