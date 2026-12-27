/** Layout choices for the generated form that don't need React, so tests can import them. */
import type { JObj } from "./validate";

const isObj = (v: unknown): v is JObj => typeof v === "object" && v !== null && !Array.isArray(v);
const ui = (p: JObj, k: string) => (isObj(p["x-ui"]) ? p["x-ui"][k] : undefined);

/**
 * Multi-line only when the field asks for it or allows more than a line of text (over 120 characters: a summary, a bio, a
 * description); names, titles and labels get one line.
 */
export function isMultiline(prop: JObj): boolean {
  if (ui(prop, "widget") === "textarea") return true;
  if (ui(prop, "widget") === "input" || typeof prop.pattern === "string") return false;
  const max: number | undefined = typeof prop.maxLength === "number" ? prop.maxLength : undefined;
  return max === undefined || max > 120;
}
