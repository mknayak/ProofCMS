/**
 * The AI writing panel's data side: which text on an item can be worked on, the page's text as one passage, and what to save when
 * the author keeps or undoes a result. Saving goes through /api/edit (fields and blocks) or the set_details action (title and
 * search description), the same tools the editor uses.
 */

export type WriteActionKey = "improve" | "shorten" | "simplify" | "expand" | "fix" | "intro" | "title" | "seo-description";

export const PASSAGE_ACTIONS: Array<[WriteActionKey, string]> = [
  ["improve", "Improve"], ["shorten", "Shorten"], ["simplify", "Simplify"], ["expand", "Expand"], ["fix", "Fix spelling and grammar"],
];
export const PAGE_ACTIONS: Array<[WriteActionKey, string]> = [
  ["title", "Suggest a title"], ["seo-description", "Write a search description"], ["intro", "Write an introduction"],
];

/** A piece of text the panel can rewrite: a top-level string field, or a string field of an inline block in a zone. */
export type TextTarget = {
  id: string; label: string; kind: "item" | "block"; key: string; text: string;
  blockId?: string; type?: string; inline?: Record<string, unknown>;
};

/** Strings shorter than this are labels, ids or slugs, not passages. */
export const MIN_PASSAGE = 20;
const SKIP = new Set(["id", "slug", "url", "href", "src", "ref", "type", "variant", "language", "tone", "tags"]);

const isPassage = (k: string, v: unknown): v is string =>
  typeof v === "string" && v.trim().length >= MIN_PASSAGE && !SKIP.has(k) && !/^https?:\/\//.test(v.trim()) && !/^itm_|^\/data\//.test(v.trim());

export function textTargets(fields: Record<string, any> | null | undefined): TextTarget[] {
  const out: TextTarget[] = [];
  if (!fields) return out;
  for (const [k, v] of Object.entries(fields)) if (k !== "zones" && isPassage(k, v)) out.push({ id: `field:${k}`, label: `Field · ${k}`, kind: "item", key: k, text: v });
  const zones = (fields.zones ?? {}) as Record<string, any[]>;
  for (const [zone, blocks] of Object.entries(zones)) {
    (Array.isArray(blocks) ? blocks : []).forEach((b, i) => {
      if (!b || typeof b !== "object" || !b.inline || typeof b.inline !== "object" || !b.id) return; // shared items are edited on their own page
      for (const [k, v] of Object.entries(b.inline as Record<string, unknown>))
        if (isPassage(k, v)) out.push({ id: `block:${b.id}:${k}`, label: `${zone} ${i + 1} · ${b.type ?? "block"} · ${k}`, kind: "block", key: k, text: v, blockId: b.id, type: b.type, inline: b.inline });
    });
  }
  return out;
}

/** The whole page as one passage, for the page actions: title first, then every passage in order. */
export function pageText(title: string | null | undefined, targets: TextTarget[]): string {
  return [title ? `# ${title}` : "", ...targets.map((t) => t.text)].filter(Boolean).join("\n\n");
}

/** The /api/edit body that sets a target's text: a block saves its whole inline data, an item a merge patch of one field. */
export function editBody(site: string, item: string, t: TextTarget, text: string): Record<string, unknown> {
  return t.kind === "block"
    ? { site, item, kind: "block", blockId: t.blockId, data: { ...(t.inline ?? {}), [t.key]: text } }
    : { site, item, kind: "item", patch: { [t.key]: text } };
}

/** Where an introduction goes: at the start of the first rich text block, or else the first passage. */
export function introTarget(targets: TextTarget[]): TextTarget | null {
  return targets.find((t) => t.kind === "block" && /rich/i.test(t.type ?? "")) ?? targets[0] ?? null;
}

export function withIntro(intro: string, existing: string): string {
  return `${intro.trim()}\n\n${existing}`;
}
