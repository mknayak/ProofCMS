/**
 * Content types without React, so tests can import them: how a type's fields read to an author, and how "Add a field" turns a
 * developer's choices into a JSON Schema property and adds it to the type's document. A site type that extends a package's type
 * (x-extends) keeps its own fields in x-own, so a new field goes there and ProofCMS merges it onto the package's fields at save.
 */
import type { JObj } from "./schema-form/validate";

const isObj = (v: unknown): v is JObj => typeof v === "object" && v !== null && !Array.isArray(v);

export type FieldRow = { key: string; label: string; kind: string; required: boolean; help: string; own: boolean };

/** A property's kind in an author's words. */
export function fieldKind(p: JObj): string {
  if (isObj(p["x-ref"])) {
    const r = p["x-ref"] as JObj;
    return r.kind === "media" ? (r.schema === "Image" ? "Image" : "File") : r.kind === "page" ? "Link to a page" : `Link to ${r.schema ? String(r.schema) : "shared content"}`;
  }
  if (p["x-component"]) return `Block: ${Array.isArray(p["x-component"]) ? (p["x-component"] as string[]).join(" or ") : String(p["x-component"])}`;
  if (Array.isArray(p.enum)) return `Choice (${(p.enum as unknown[]).length})`;
  switch (p.type) {
    case "boolean": return "Yes or no";
    case "integer": case "number": return "Number";
    case "array": return isObj(p.items) && (p.items as JObj).type === "string" ? "List of words" : "List";
    case "object": return "Group of fields";
  }
  if (p.format === "date") return "Date";
  if (p.format === "date-time") return "Date and time";
  if (p.format === "email") return "Email";
  const fmt = p["x-format"];
  if (fmt === "rich") return "Rich text";
  if (fmt === "link" || p.format === "uri") return "Link";
  if (fmt === "code") return "Code";
  return typeof p.maxLength === "number" && p.maxLength <= 300 ? "Short text" : "Text";
}

const label = (key: string, p: JObj) =>
  isObj(p["x-ui"]) && typeof (p["x-ui"] as JObj).label === "string" ? String((p["x-ui"] as JObj).label)
    : (key.replace(/_/g, " ").replace(/([a-z])([A-Z])/g, "$1 $2").toLowerCase().replace(/^./, (c) => c.toUpperCase()));

/** The type's fields as rows, in the document's order, zones left out. own marks fields the site added to a package's type. */
export function fieldRows(json: JObj | null | undefined): FieldRow[] {
  if (!json) return [];
  const props = isObj(json.properties) ? (json.properties as Record<string, JObj>) : {};
  const required: string[] = Array.isArray(json.required) ? (json.required as string[]) : [];
  const ownProps = isObj(json["x-own"]) && isObj((json["x-own"] as JObj).properties) ? Object.keys((json["x-own"] as JObj).properties as JObj) : null;
  return Object.entries(props).filter(([k, p]) => k !== "zones" && isObj(p)).map(([k, p]) => ({
    key: k, label: label(k, p), kind: fieldKind(p), required: required.includes(k),
    help: typeof p.description === "string" ? p.description : "", own: ownProps ? ownProps.includes(k) : true,
  }));
}

/** The zones of a page type and the blocks each allows. */
export function zoneRows(json: JObj | null | undefined): Array<{ zone: string; allow: string[]; max: number | null }> {
  const z = json && isObj(json["x-zones"]) ? (json["x-zones"] as Record<string, JObj>) : {};
  return Object.entries(z).map(([zone, v]) => ({ zone, allow: Array.isArray(v?.allow) ? (v.allow as string[]) : [], max: typeof v?.max === "number" ? (v.max as number) : null }));
}

export const FIELD_KINDS = [
  ["text", "Short text"], ["long", "Long text"], ["rich", "Rich text"], ["number", "Number"], ["boolean", "Yes or no"], ["date", "Date"],
  ["link", "Link"], ["choice", "Choice from a list"], ["tags", "List of words (tags)"], ["image", "Image"], ["item", "Link to shared content"],
] as const;
export type FieldKindKey = (typeof FIELD_KINDS)[number][0];

export type NewField = { key: string; label: string; kind: FieldKindKey; required: boolean; help: string; choices?: string; itemType?: string };

/** Why the new field's key can't be used, or null. Keys are lower case with underscores, like reading_time. */
export function fieldKeyProblem(key: string, json: JObj | null | undefined): string | null {
  if (!key) return "Give the field a key, like reading_time.";
  if (!/^[a-z][a-z0-9_]{0,39}$/.test(key)) return "Use lower-case letters, digits and underscores, starting with a letter (e.g. reading_time).";
  if (key === "zones" || key === "_component") return "That key is reserved.";
  if (json && isObj(json.properties) && key in (json.properties as JObj)) return "This type already has a field with that key.";
  return null;
}

/** The JSON Schema property for a new field. */
export function fieldProperty(f: NewField): JObj {
  const p: JObj = (() => {
    switch (f.kind) {
      case "text": return { type: "string", maxLength: 200 };
      case "long": return { type: "string", maxLength: 2000, "x-ui": { widget: "textarea" } };
      case "rich": return { type: "string", maxLength: 20000, "x-format": "rich" };
      case "number": return { type: "integer" };
      case "boolean": return { type: "boolean" };
      case "date": return { type: "string", format: "date" };
      case "link": return { type: "string", "x-format": "link" };
      case "choice": return { type: "string", enum: (f.choices ?? "").split(/[\n,]/).map((s) => s.trim()).filter(Boolean) };
      case "tags": return { type: "array", maxItems: 20, items: { type: "string", maxLength: 40 } };
      case "image": return { type: "object", "x-ref": { kind: "media", schema: "Image" } };
      case "item": return { type: "object", "x-ref": f.itemType ? { kind: "content", schema: f.itemType } : { kind: "content" } };
    }
  })();
  if (f.help.trim()) p.description = f.help.trim();
  if (f.label.trim()) p["x-ui"] = { ...(isObj(p["x-ui"]) ? (p["x-ui"] as JObj) : {}), label: f.label.trim() };
  return p;
}

/** The type's document with the field added: to x-own when the type extends a package's type, else to its own properties. */
export function withField(json: JObj, f: NewField): JObj {
  const doc: JObj = JSON.parse(JSON.stringify(json));
  const prop = fieldProperty(f);
  const target: JObj = isObj(doc["x-own"]) ? (doc["x-own"] as JObj) : doc;
  if (target !== doc && target.type === undefined) target.type = "object";
  target.properties = { ...(isObj(target.properties) ? (target.properties as JObj) : {}), [f.key]: prop };
  if (f.required) target.required = [...new Set([...(Array.isArray(target.required) ? (target.required as string[]) : []), f.key])];
  // The flattened document shows the field straight away too; ProofCMS rebuilds it from x-own at save either way.
  if (target !== doc) {
    doc.properties = { ...(isObj(doc.properties) ? (doc.properties as JObj) : {}), [f.key]: prop };
    if (f.required) doc.required = [...new Set([...(Array.isArray(doc.required) ? (doc.required as string[]) : []), f.key])];
  }
  return doc;
}
