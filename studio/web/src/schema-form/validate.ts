/**
 * Browser-side checks for the generated editor: a TypeScript port of ContentValidator and ContentFormats
 * (src/ProofCMS.Schema/Validation.cs and ContentFormats.cs). The server stays the authority; this only lets the form
 * show problems on the field before Save. Paths use the server's form ($.cta.url, $.slides[0].title).
 */
export type Json = null | boolean | number | string | Json[] | { [k: string]: Json };
export type JObj = { [k: string]: any };
export type Problem = { path: string; message: string };

export const TYPE_PROPERTY = "_component";
export const CHOICES = "x-choices";
export const RICH_TAGS = ["p", "h2", "h3", "h4", "ul", "ol", "li", "a", "strong", "em", "blockquote", "code", "pre", "br"];

const isObj = (v: unknown): v is JObj => typeof v === "object" && v !== null && !Array.isArray(v);

export function deepEqual(a: unknown, b: unknown): boolean {
  if (a === b) return true;
  if (typeof a !== typeof b || a === null || b === null || typeof a !== "object") return false;
  if (Array.isArray(a) !== Array.isArray(b)) return false;
  if (Array.isArray(a)) return a.length === (b as unknown[]).length && a.every((x, i) => deepEqual(x, (b as unknown[])[i]));
  const ka = Object.keys(a as JObj), kb = Object.keys(b as JObj);
  return ka.length === kb.length && ka.every((k) => deepEqual((a as JObj)[k], (b as JObj)[k]));
}

/** Component keys a node names in x-component: "Link", {key}, or a list of either. */
export function componentKeys(node: JObj): string[] {
  const x = node["x-component"];
  if (typeof x === "string") return [x];
  if (isObj(x) && typeof x.key === "string") return [x.key];
  if (Array.isArray(x)) return x.map((e) => (typeof e === "string" ? e : isObj(e) ? e.key : null)).filter((k): k is string => typeof k === "string");
  return [];
}

export function matches(condition: JObj, data: JObj): boolean {
  return Object.entries(condition).every(([field, expected]) =>
    Array.isArray(expected) ? expected.some((e) => deepEqual(e, data[field])) : deepEqual(expected, data[field]));
}

/** A property with x-when applies only while its condition holds. */
export const isActive = (prop: JObj, data: JObj) => !isObj(prop["x-when"]) || matches(prop["x-when"], data);

export function describe(condition: JObj): string {
  return Object.entries(condition).map(([k, v]) => Array.isArray(v) ? `${k} is one of ${v.join(", ")}` : `${k} is ${typeof v === "string" ? v : JSON.stringify(v)}`).join(" and ");
}

const isMissing = (v: unknown) => v === null || v === undefined || (typeof v === "string" && v.trim() === "");

export function validate(schema: JObj, data: JObj, skip?: string): Problem[] {
  const problems: Problem[] = [];
  validateObject("$", schema, data, problems, skip);
  return problems;
}

function validateObject(path: string, schema: JObj, data: JObj, out: Problem[], skip?: string) {
  const props: JObj = isObj(schema.properties) ? schema.properties : {};
  const keys = componentKeys(schema);
  for (const r of Array.isArray(schema.required) ? schema.required as string[] : [])
    if (r !== skip && (!isObj(props[r]) || isActive(props[r], data)) && isMissing(data[r])) out.push({ path: `${path}.${r}`, message: "is required." });
  if (isObj(schema["x-required-when"]))
    for (const [field, cond] of Object.entries(schema["x-required-when"] as JObj))
      if (isObj(cond) && matches(cond, data) && isMissing(data[field])) out.push({ path: `${path}.${field}`, message: `is required when ${describe(cond)}.` });

  const allowExtra = schema.additionalProperties === true;
  for (const [name, value] of Object.entries(data)) {
    if (name === skip || value === undefined) continue;
    if (name === TYPE_PROPERTY && keys.length > 0) {
      if (typeof value !== "string" || !keys.includes(value)) out.push({ path: `${path}.${name}`, message: `names the component; it must be ${keys.join(" or ")}.` });
      continue;
    }
    const ps = props[name];
    if (isObj(ps)) {
      if (isActive(ps, data)) validateNode(`${path}.${name}`, ps, value, out);
      else if (value !== null) out.push({ path: `${path}.${name}`, message: `only applies when ${describe(ps["x-when"])}; remove it or change that field.` });
    } else if (!allowExtra) out.push({ path: `${path}.${name}`, message: `is not a field of this schema; fields: ${Object.keys(props).join(", ")}.` });
  }
}

function validateChoice(path: string, s: JObj, value: unknown, out: Problem[]) {
  const choices: JObj = isObj(s[CHOICES]) ? s[CHOICES] : {};
  if (!isObj(value)) { out.push({ path, message: "must be an object." }); return; }
  const name = typeof value[TYPE_PROPERTY] === "string" ? value[TYPE_PROPERTY] : null;
  if (!name || !isObj(choices[name])) {
    out.push({ path: `${path}.${TYPE_PROPERTY}`, message: `must name the component this is: one of ${Object.keys(choices).join(", ")}.` });
    return;
  }
  validateObject(path, choices[name], value, out, TYPE_PROPERTY);
}

function validateNode(path: string, s: JObj, value: unknown, out: Problem[]) {
  if (value === null || value === undefined) return;
  if (isObj(s["x-ref"])) {
    if (!isObj(value) || typeof value.ref !== "string" || !value.ref.startsWith("itm_")) out.push({ path, message: 'must be a reference: { "ref": "itm_..." }.' });
    return;
  }
  if (isObj(s[CHOICES])) { validateChoice(path, s, value, out); return; }
  switch (s.type) {
    case "object":
      if (isObj(value)) validateObject(path, s, value, out); else out.push({ path, message: "must be an object." });
      break;
    case "array": {
      if (!Array.isArray(value)) { out.push({ path, message: "must be an array." }); break; }
      if (typeof s.minItems === "number" && value.length < s.minItems) out.push({ path, message: `needs at least ${s.minItems} items.` });
      if (typeof s.maxItems === "number" && value.length > s.maxItems) out.push({ path, message: `allows at most ${s.maxItems} items.` });
      if (isObj(s.items)) value.forEach((v, i) => validateNode(`${path}[${i}]`, s.items, v, out));
      break;
    }
    case "string": {
      if (typeof value !== "string") { out.push({ path, message: "must be a string." }); break; }
      if (typeof s.minLength === "number" && value.length < s.minLength) out.push({ path, message: `must be at least ${s.minLength} characters.` });
      if (typeof s.maxLength === "number" && value.length > s.maxLength) out.push({ path, message: `is ${value.length} characters; limit is ${s.maxLength}.` });
      if (typeof s.pattern === "string") { try { if (!new RegExp(s.pattern).test(value)) out.push({ path, message: `must match pattern ${s.pattern}.` }); } catch { /* .NET-only pattern: the server checks it */ } }
      if (typeof s.format === "string" && s.format !== "uri" && !formatOk(s.format, value)) out.push({ path, message: `is not a valid ${s.format}.` });
      if (s.enum === undefined) for (const m of checkFormat(formatOf(s), value)) out.push({ path, message: m });
      break;
    }
    case "integer":
      if (typeof value !== "number" || !Number.isInteger(value)) { out.push({ path, message: "must be an integer." }); break; }
      checkRange(path, s, value, out);
      break;
    case "number":
      if (typeof value !== "number") { out.push({ path, message: "must be a number." }); break; }
      checkRange(path, s, value, out);
      break;
    case "boolean":
      if (typeof value !== "boolean") out.push({ path, message: "must be true or false." });
      break;
  }
  if (Array.isArray(s.enum) && !s.enum.some((e: unknown) => deepEqual(e, value)))
    out.push({ path, message: `must be one of ${s.enum.map((e: unknown) => JSON.stringify(e)).join(", ")}.` });
}

function checkRange(path: string, s: JObj, v: number, out: Problem[]) {
  if (typeof s.minimum === "number" && v < s.minimum) out.push({ path, message: `must be ≥ ${s.minimum}.` });
  if (typeof s.maximum === "number" && v > s.maximum) out.push({ path, message: `must be ≤ ${s.maximum}.` });
}

function formatOk(format: string, s: string): boolean {
  switch (format) {
    case "email": return /^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(s);
    case "date": return /^\d{4}-\d{2}-\d{2}$/.test(s) && !Number.isNaN(Date.parse(s));
    case "date-time": return !Number.isNaN(Date.parse(s));
    default: return true;
  }
}

// ---- ContentFormats

export type TextFormat = "plain" | "rich" | "link" | "code";

export function formatOf(prop: JObj): TextFormat {
  const f = prop["x-format"];
  if (f === "plain" || f === "rich" || f === "link" || f === "code") return f;
  return prop.format === "uri" ? "link" : "plain";
}

const ANY_TAG = /<\/?([a-zA-Z][a-zA-Z0-9-]*)((?:\s[^<>]*)?\/?)>/g;
const CONTROL = /[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/;
const MEDIA = /^media:[a-z0-9]+(?:-[a-z0-9]+)*-[0-9a-f]{16}\.(?:jpg|png|gif|webp|avif|pdf)$/;
const short = (s: string) => (s.length > 60 ? s.slice(0, 57) + "…" : s);

export function checkFormat(format: TextFormat, value: string): string[] {
  if (format === "rich") return checkRich(value);
  if (format === "link") { const p = linkProblem(value); return p ? [p] : []; }
  // Verbatim text (source code, a diagram's source): anything but control characters; themes print it escaped.
  if (format === "code") return CONTROL.test(value) ? ["contains control characters; remove them (tabs and new lines are fine)."] : [];
  return checkPlain(value);
}

export function checkPlain(s: string): string[] {
  const out: string[] = [];
  if (new RegExp(ANY_TAG.source).test(s) || s.includes("<!--")) out.push("is plain text; remove the HTML tags (this field takes words only, and the theme handles the look).");
  if (CONTROL.test(s)) out.push("contains control characters; remove them.");
  return out;
}

export function checkRich(s: string): string[] {
  const out: string[] = [];
  if (s.includes("<!--")) out.push("contains an HTML comment; remove it.");
  for (const m of s.matchAll(new RegExp(ANY_TAG.source, "g"))) {
    const name = m[1].toLowerCase();
    const attrs = m[2].trim().replace(/\/$/, "").trim();
    if (name === "h1") { out.push("uses <h1>; the page title is the only h1. Start sections at <h2> (or ##)."); continue; }
    if (!RICH_TAGS.includes(name)) {
      out.push(`uses <${name}>, which rich text does not allow. Allowed: ${RICH_TAGS.join(", ")}.` +
        (["img", "picture", "video", "iframe"].includes(name) ? " Put media in its own block (Image, Carousel) instead." : ""));
      continue;
    }
    if (m[0].startsWith("</") || attrs.length === 0) continue;
    if (name !== "a") { out.push(`<${name}> has attributes (${short(attrs)}); rich text tags take none. Styling comes from the theme or a block variant.`); continue; }
    const href = /^\s*href\s*=\s*(?:"([^"]*)"|'([^']*)')\s*$/i.exec(attrs);
    if (!href) { out.push(`<a> may only carry href (found ${short(attrs)}); no style, class, target or event attributes.`); continue; }
    const url = href[1] ?? href[2] ?? "";
    const lp = linkProblem(decodeEntities(url));
    if (lp) out.push(`link ${short(url)} ${lp}`);
  }
  for (const m of s.matchAll(/\]\(([^)\s]*)\)/g)) { const lp = linkProblem(m[1]); if (lp) out.push(`link ${short(m[1])} ${lp}`); }
  if (/^#\s/m.test(s)) out.push("has a level-1 heading (# ); the page title is the only h1. Use ## for sections.");
  if (CONTROL.test(s)) out.push("contains control characters; remove them.");
  return [...new Set(out)];
}

function decodeEntities(s: string): string {
  return s.replace(/&amp;/g, "&").replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, '"').replace(/&#39;/g, "'");
}

/** Null when the link is allowed; otherwise why not. */
export function linkProblem(url: string): string | null {
  const u = url.trim();
  if (u.length === 0) return "is empty.";
  if (u.startsWith("//")) return "is protocol-relative; write https://… in full.";
  if (u.startsWith("/") || u.startsWith("#")) return null;
  const lower = u.toLowerCase();
  if (lower.startsWith("https://")) { try { return new URL(u).host ? null : "is not a valid https URL."; } catch { return "is not a valid https URL."; } }
  if (lower.startsWith("mailto:")) return u.includes("@") ? null : "is not a valid mailto: address.";
  if (u.startsWith("media:")) return MEDIA.test(u) ? null : "is not a media reference from upload_media (media:name-<hash>.ext).";
  if (lower.startsWith("http://")) return "uses http; links must use https:// (or a site path like /about).";
  return "is not allowed; links must be https://…, a site path like /about, #anchor or mailto:.";
}

/** The data as it will be saved: fields whose x-when no longer holds are dropped (the form keeps them while you switch back and forth). */
export function prune(schema: JObj, data: unknown): any {
  if (data === undefined || data === null) return data;
  if (isObj(schema["x-ref"])) return data;
  if (isObj(schema[CHOICES]) && isObj(data)) {
    const chosen = (schema[CHOICES] as JObj)[data[TYPE_PROPERTY]];
    return isObj(chosen) ? { ...pruneObject(chosen, data), [TYPE_PROPERTY]: data[TYPE_PROPERTY] } : data;
  }
  if (schema.type === "array" && Array.isArray(data) && isObj(schema.items)) return data.map((v) => prune(schema.items, v));
  if (isObj(data) && (schema.type === "object" || isObj(schema.properties))) return pruneObject(schema, data);
  return data;
}

function pruneObject(schema: JObj, data: JObj): JObj {
  const props: JObj = isObj(schema.properties) ? schema.properties : {};
  const out: JObj = {};
  for (const [k, v] of Object.entries(data)) {
    if (v === undefined) continue;
    const p = props[k];
    if (isObj(p)) { if (isActive(p, data)) out[k] = prune(p, v); }
    else out[k] = v;
  }
  return out;
}
