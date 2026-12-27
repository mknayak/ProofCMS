/**
 * Rich text for the formatted editor, without React or the DOM so tests can import it. A rich value is stored as Markdown or as
 * the allowed HTML tags (ContentFormats.Rich): p, h2–h4, ul, ol, li, a (href only), strong, em, blockquote, code, pre, br.
 * The editor shows either as formatted text and saves what the author typed as that HTML subset, cleaned so it always passes the
 * server's check: no attributes, no other tags, "<" in text written as &lt;.
 */
import { linkProblem } from "./validate";

/** A cleaned rich text node: text, or one of the allowed tags with its children (a keeps its href). */
export type RNode = { text: string } | { tag: string; href?: string; children: RNode[] };
/** What the editor reads from the page: any tag, any attributes it cares about. */
export type RawNode = { text: string } | { tag: string; href?: string | null; children: RawNode[] };

const BLOCKS = new Set(["p", "h2", "h3", "h4", "ul", "ol", "li", "blockquote", "pre"]);
const INLINE = new Set(["a", "strong", "em", "code", "br"]);
const DROP = new Set(["script", "style", "template", "noscript", "iframe", "object", "embed", "img", "picture", "video", "audio", "svg", "canvas", "head", "title", "meta", "link", "button", "input", "select", "textarea"]);
const RENAME: Record<string, string> = { b: "strong", i: "em", h1: "h2", h5: "h4", h6: "h4", div: "p", section: "p", article: "p", header: "p", footer: "p", tt: "code", kbd: "code", samp: "code" };

const isText = (n: RNode | RawNode): n is { text: string } => "text" in n;
const RICH_HTML = /<\/?(p|h[2-4]|ul|ol|li|a|strong|em|blockquote|code|pre|br)\b[^>]*>/i;

/** True when the stored value is HTML rather than Markdown. */
export const looksLikeHtml = (s: string): boolean => RICH_HTML.test(s);

export const escapeHtml = (s: string): string => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
const escapeAttr = (s: string): string => escapeHtml(s).replace(/"/g, "&quot;");

// ---- Markdown to HTML (the small subset rich text allows), so a Markdown value opens formatted too.

function inlineMd(src: string): string {
  // Code spans first, so their contents stay literal; the rest is escaped, then bold, italic and links are marked.
  const parts = src.split(/(`[^`]+`)/g);
  return parts.map((part) => {
    if (/^`[^`]+`$/.test(part)) return `<code>${escapeHtml(part.slice(1, -1))}</code>`;
    let s = escapeHtml(part);
    s = s.replace(/\[([^\]]+)\]\(([^)\s]+)\)/g, (_m, text: string, url: string) => {
      const href = url.replace(/&amp;/g, "&");
      return linkProblem(href) ? text : `<a href="${escapeAttr(href)}">${text}</a>`;
    });
    s = s.replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>").replace(/__([^_]+)__/g, "<strong>$1</strong>");
    s = s.replace(/(^|[^*\w])\*([^*\s][^*]*?)\*(?!\*)/g, "$1<em>$2</em>").replace(/(^|[^_\w])_([^_\s][^_]*?)_(?!\w)/g, "$1<em>$2</em>");
    return s;
  }).join("");
}

export function markdownToHtml(md: string): string {
  const lines = md.replace(/\r\n?/g, "\n").split("\n");
  const out: string[] = [];
  let para: string[] = [];
  const flush = () => { if (para.length) { out.push(`<p>${para.map(inlineMd).join("<br>")}</p>`); para = []; } };
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i];
    const fence = /^\s*(```|~~~)/.exec(line);
    if (fence) {
      flush();
      const body: string[] = [];
      for (i++; i < lines.length && !lines[i].trimStart().startsWith(fence[1]); i++) body.push(lines[i]);
      out.push(`<pre>${escapeHtml(body.join("\n"))}</pre>`);
      continue;
    }
    const h = /^(#{1,6})\s+(.*)$/.exec(line);
    if (h) { flush(); const lvl = Math.min(4, Math.max(2, h[1].length)); out.push(`<h${lvl}>${inlineMd(h[2].trim())}</h${lvl}>`); continue; }
    if (/^\s*([-*+]|\d+[.)])\s+/.test(line)) {
      flush();
      const ordered = /^\s*\d+[.)]\s+/.test(line);
      const items: string[] = [];
      for (; i < lines.length && /^\s*([-*+]|\d+[.)])\s+/.test(lines[i]); i++) items.push(lines[i].replace(/^\s*([-*+]|\d+[.)])\s+/, ""));
      i--;
      const tag = ordered ? "ol" : "ul";
      out.push(`<${tag}>${items.map((x) => `<li>${inlineMd(x)}</li>`).join("")}</${tag}>`);
      continue;
    }
    if (/^\s*>/.test(line)) {
      flush();
      const quote: string[] = [];
      for (; i < lines.length && /^\s*>/.test(lines[i]); i++) quote.push(lines[i].replace(/^\s*>\s?/, ""));
      i--;
      out.push(`<blockquote>${markdownToHtml(quote.join("\n"))}</blockquote>`);
      continue;
    }
    if (!line.trim()) { flush(); continue; }
    para.push(line.trim());
  }
  flush();
  return out.join("\n");
}

/** The HTML the editor opens with: HTML as stored, Markdown converted. */
export const toEditorHtml = (value: string): string => (!value.trim() ? "" : looksLikeHtml(value) ? value : markdownToHtml(value));

// ---- Cleaning what the editor holds into the allowed tags.

const textOf = (nodes: RawNode[]): string => nodes.map((n) => (isText(n) ? n.text : n.tag === "br" ? "\n" : textOf(n.children))).join("");
const isBlank = (n: RNode): boolean => isText(n) ? !n.text.trim() : n.tag === "br" ? false : n.children.every(isBlank) && n.children.every((c) => isText(c) || c.tag !== "br");

/** Inline content: text and the inline tags; blocks inside are flattened to their text. */
function cleanInline(nodes: RawNode[], inPre = false): RNode[] {
  const out: RNode[] = [];
  for (const n of nodes) {
    if (isText(n)) { const t = inPre ? n.text : n.text.replace(/\u00a0/g, " "); if (t) out.push({ text: t }); continue; }
    const tag = RENAME[n.tag] ?? n.tag;
    if (DROP.has(tag)) continue;
    if (tag === "br") { out.push({ tag: "br", children: [] }); continue; }
    const kids = cleanInline(n.children, inPre);
    if (tag === "a") {
      const href = (n.href ?? "").trim();
      if (href && !linkProblem(href)) { if (kids.length) out.push({ tag: "a", href, children: kids }); }
      else out.push(...kids);
      continue;
    }
    if (tag === "strong" || tag === "em" || tag === "code") { if (kids.some((k) => !isBlank(k))) out.push({ tag, children: kids }); else out.push(...kids); continue; }
    out.push(...kids); // span, font, u, a block inside a line: keep the words
  }
  // A line break at the very end shows nothing; contentEditable leaves one behind.
  while (out.length && !isText(out[out.length - 1]) && (out[out.length - 1] as { tag: string }).tag === "br") out.pop();
  return out;
}

const hasBlock = (nodes: RawNode[]): boolean => nodes.some((n) => !isText(n) && (BLOCKS.has(RENAME[n.tag] ?? n.tag) || hasBlock(n.children)));

/** Block content: paragraphs, headings, lists, quotes and code; loose text and inline tags are wrapped in paragraphs. */
function cleanBlocks(nodes: RawNode[]): RNode[] {
  const out: RNode[] = [];
  let loose: RawNode[] = [];
  const flush = () => {
    if (!loose.length) return;
    const kids = cleanInline(loose);
    if (kids.some((k) => !isBlank(k))) out.push({ tag: "p", children: trimEdges(kids) });
    loose = [];
  };
  for (const n of nodes) {
    if (isText(n)) { loose.push(n); continue; }
    const tag = RENAME[n.tag] ?? n.tag;
    if (DROP.has(tag)) continue;
    if (!BLOCKS.has(tag)) {
      if (tag === "br" || INLINE.has(tag) || !hasBlock(n.children)) { loose.push(n); continue; }
      flush(); out.push(...cleanBlocks(n.children)); continue; // a wrapper around blocks
    }
    flush();
    if (tag === "pre") { const t = textOf(n.children).replace(/\n$/, ""); if (t.trim()) out.push({ tag: "pre", children: [{ text: t }] }); continue; }
    if (tag === "ul" || tag === "ol") {
      const items = n.children.flatMap((c): RNode[] => {
        if (isText(c)) return c.text.trim() ? [{ tag: "li", children: [{ text: c.text.trim() }] }] : [];
        const ct = RENAME[c.tag] ?? c.tag;
        if (ct === "ul" || ct === "ol") return cleanBlocks([c]); // a nested list straight inside a list
        const kids = cleanListItem(ct === "li" ? c.children : [c]);
        return kids.some((k) => !isBlank(k)) ? [{ tag: "li", children: kids }] : [];
      });
      if (items.length) out.push({ tag, children: items });
      continue;
    }
    if (tag === "li") { const kids = cleanListItem(n.children); if (kids.some((k) => !isBlank(k))) out.push({ tag: "ul", children: [{ tag: "li", children: kids }] }); continue; }
    if (tag === "blockquote") { const kids = cleanBlocks(n.children); if (kids.length) out.push({ tag: "blockquote", children: kids }); continue; }
    // p, h2, h3, h4: a paragraph that holds blocks (pasted HTML) is unwrapped.
    if (hasBlock(n.children)) { out.push(...cleanBlocks(n.children)); continue; }
    const kids = trimEdges(cleanInline(n.children));
    if (kids.some((k) => !isBlank(k))) out.push({ tag, children: kids });
  }
  flush();
  return out;
}

/** A list item holds its line and may hold a nested list; paragraphs inside it are unwrapped. */
function cleanListItem(nodes: RawNode[]): RNode[] {
  const out: RNode[] = [];
  let line: RawNode[] = [];
  const flush = () => { if (line.length) { out.push(...cleanInline(line)); line = []; } };
  for (const n of nodes) {
    const tag = isText(n) ? "" : RENAME[n.tag] ?? n.tag;
    if (tag === "ul" || tag === "ol") { flush(); out.push(...cleanBlocks([n])); }
    else if (tag && BLOCKS.has(tag) && !isText(n)) { if (line.length || out.length) line.push({ tag: "br", children: [] }); line.push(...n.children); }
    else line.push(n);
  }
  flush();
  return trimEdges(out);
}

function trimEdges(nodes: RNode[]): RNode[] {
  const out = [...nodes];
  const first = out[0], last = out[out.length - 1];
  if (first && isText(first)) out[0] = { text: first.text.replace(/^\s+/, "") };
  if (last && isText(last)) out[out.length - 1] = { text: (out[out.length - 1] as { text: string }).text.replace(/\s+$/, "") };
  return out.filter((n) => !isText(n) || n.text);
}

export const cleanTree = (nodes: RawNode[]): RNode[] => cleanBlocks(nodes);

export function serialize(nodes: RNode[], top = true): string {
  const parts = nodes.map((n) => {
    if (isText(n)) return escapeHtml(n.text);
    if (n.tag === "br") return "<br>";
    const open = n.tag === "a" ? `<a href="${escapeAttr(n.href ?? "")}">` : `<${n.tag}>`;
    return `${open}${serialize(n.children, false)}</${n.tag}>`;
  });
  return parts.join(top ? "\n" : "");
}

// ---- A tiny HTML reader for stored values, so cleaning and previews work without a DOM (tests, and the block list).

const ENTITIES: Record<string, string> = { amp: "&", lt: "<", gt: ">", quot: "\"", apos: "'", nbsp: "\u00a0" };
export const decodeEntities = (s: string): string =>
  s.replace(/&(#x[0-9a-f]+|#\d+|[a-z]+);/gi, (m, e: string) =>
    e[0] === "#" ? String.fromCodePoint(e[1].toLowerCase() === "x" ? parseInt(e.slice(2), 16) : parseInt(e.slice(1), 10)) : ENTITIES[e.toLowerCase()] ?? m);

const VOID = new Set(["br", "img", "hr", "meta", "link", "input"]);

export function parseHtml(html: string): RawNode[] {
  const root: { tag: string; href?: string | null; children: RawNode[] } = { tag: "#root", children: [] };
  const stack = [root];
  const re = /<!--[\s\S]*?-->|<\/?([a-zA-Z][a-zA-Z0-9-]*)([^<>]*)>|([^<]+|<)/g;
  for (let m: RegExpExecArray | null; (m = re.exec(html)); ) {
    const top = stack[stack.length - 1];
    if (m[3] !== undefined) { top.children.push({ text: decodeEntities(m[3]) }); continue; }
    if (!m[1]) continue; // comment
    const tag = m[1].toLowerCase();
    if (m[0].startsWith("</")) {
      const at = stack.map((x) => x.tag).lastIndexOf(tag);
      if (at > 0) stack.length = at;
      continue;
    }
    const href = /\shref\s*=\s*("([^"]*)"|'([^']*)')/i.exec(m[2]);
    const node = { tag, href: href ? decodeEntities(href[2] ?? href[3] ?? "") : null, children: [] as RawNode[] };
    top.children.push(node);
    if (!VOID.has(tag) && !m[2].trim().endsWith("/")) stack.push(node);
  }
  return root.children;
}

/** Stored rich text (HTML or Markdown) as the cleaned HTML the editor saves. */
export const cleanHtml = (value: string): string => serialize(cleanTree(parseHtml(toEditorHtml(value))));

// ---- One line of words for lists (the block rows in the editor).

export function plainText(value: string): string {
  const html = looksLikeHtml(value) ? value : markdownToHtml(value);
  return decodeEntities(html.replace(/<(br|\/p|\/h[1-6]|\/li|\/blockquote|\/pre)\b[^>]*>/gi, " ").replace(/<[^>]*>/g, ""))
    .replace(/\u00a0/g, " ").replace(/\s+/g, " ").trim();
}

const PREVIEW_KEYS = ["title", "headline", "heading", "label", "name", "quote", "text", "body", "caption", "alt", "source", "code", "content", "description"];

/** A short preview of a block's words for its row: the first field that reads as text, tags and Markdown removed. */
export function blockPreview(inline: unknown, max = 90): string {
  if (typeof inline !== "object" || inline === null) return "";
  const d = inline as Record<string, unknown>;
  const words = (v: unknown): v is string => typeof v === "string" && !!v.trim() && !/^(media:|https?:\/\/|itm_)\S*$/.test(v.trim());
  const key = PREVIEW_KEYS.find((k) => words(d[k])) ?? Object.keys(d).find((k) => words(d[k]));
  let text = "";
  if (key === "code" || key === "source") text = String(d[key]).split("\n").map((l) => l.trim()).find(Boolean) ?? "";
  else if (key) text = plainText(String(d[key]));
  else if (Array.isArray(d.items)) text = d.items.map((x) => (words(x) ? x : typeof x === "object" && x ? Object.values(x).find(words) ?? "" : "")).filter(Boolean).map((x) => plainText(String(x))).join(" · ");
  return text.length > max ? text.slice(0, max - 1).trimEnd() + "…" : text;
}
