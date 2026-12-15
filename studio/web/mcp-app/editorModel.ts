/**
 * The ProofCMS editor view's logic without React: reading what open_block_editor / open_item_editor returned, and turning
 * the author's edits into the save tool's arguments. Kept apart from the UI so node tests can check it.
 */
import { mergePatch } from "../src/schema-form/mergePatch";
import { blockProblems, errorSummary, parseProblems } from "../src/schema-form/problems";
import { deepEqual, prune, validate, type JObj, type Problem } from "../src/schema-form/validate";
import type { ToolResult } from "./bridge";

export type EditorView = {
  editor: "block" | "item";
  site: string;
  item: { id: string; site: string; kind: string; path: string; url?: string | null; name: string; schema?: string | null; latestState?: string | null };
  version?: { id: string; versionNo: number; state: string; title?: string | null } | null;
  schema: JObj;
  data: JObj;
  block?: { id: string; zone: string; index: number; type: string; variant?: string | null } | null;
  variants: string[];
  save: { tool: string; args: JObj; dataArgument: string; mode: "replace" | "merge_patch" };
  summary: string;
};

export function textOf(result: ToolResult | undefined): string {
  return (result?.content ?? []).filter((c) => c.type === "text" && typeof c.text === "string").map((c) => c.text).join("\n");
}

/** The EditorView in a tool result (structuredContent, or the JSON text that ProofCMS tools return), or why there isn't one. */
export function readView(result: ToolResult | undefined): { view: EditorView } | { error: string } {
  if (!result) return { error: "The editor got no result from ProofCMS." };
  if (result.isError) return { error: errorSummary(textOf(result) || "ProofCMS couldn't open the editor.") };
  let v: any = result.structuredContent;
  if (!isView(v)) {
    try { v = JSON.parse(textOf(result)); } catch { v = undefined; }
  }
  if (!isView(v)) return { error: "ProofCMS's answer wasn't an editor view. Ask Claude to open the editor again." };
  return { view: { ...v, variants: Array.isArray(v.variants) ? v.variants : [], data: v.data ?? {} } };
}

function isView(v: any): v is EditorView {
  return !!v && typeof v === "object" && (v.editor === "block" || v.editor === "item") && v.schema && typeof v.schema === "object"
    && v.save && typeof v.save.tool === "string" && typeof v.save.dataArgument === "string";
}

export type Edit = { value: JObj; variant: string };
export type Plan =
  | { kind: "invalid"; problems: Problem[]; variantErrors: string[] }
  | { kind: "unchanged" }
  | { kind: "save"; tool: string; args: JObj; saved: Edit };

/** What Save does: the form's own checks first, then the save tool's arguments (block: whole data and/or look; item: a merge patch). */
export function planSave(view: EditorView, edit: Edit, idempotencyKey: string): Plan {
  const { schema } = view;
  if (view.editor === "block") {
    const data = prune(schema, edit.value) as JObj;
    const problems = validate(schema, data);
    const variantErrors = edit.variant && view.variants.length && !view.variants.includes(edit.variant) ? [`must be one of ${view.variants.join(", ")}.`] : [];
    if (problems.length || variantErrors.length) return { kind: "invalid", problems, variantErrors };
    const contentChanged = !deepEqual(data, prune(schema, view.data));
    const variantChanged = edit.variant !== (view.block?.variant ?? "");
    if (!contentChanged && !variantChanged) return { kind: "unchanged" };
    const args: JObj = { ...view.save.args, idempotency_key: idempotencyKey };
    if (contentChanged) args[view.save.dataArgument] = data;
    if (variantChanged) args.variant = edit.variant;
    return { kind: "save", tool: view.save.tool, args, saved: { value: data, variant: edit.variant } };
  }
  const after = prune(schema, edit.value) as JObj;
  const problems = validate(schema, after, "zones");
  if (problems.length) return { kind: "invalid", problems, variantErrors: [] };
  const patch = mergePatch(view.data, after);
  if (!patch) return { kind: "unchanged" };
  return { kind: "save", tool: view.save.tool, args: { ...view.save.args, [view.save.dataArgument]: patch, idempotency_key: idempotencyKey }, saved: { value: after, variant: "" } };
}

/** A failed save's message as field problems (block paths mapped onto the form), look problems and a status line. */
export function saveErrors(view: EditorView, message: string): { problems: Problem[]; variantErrors: string[]; status: string } {
  const all = parseProblems(message);
  const status = errorSummary(message);
  if (view.editor === "block" && view.block) {
    const m = blockProblems(all, view.block.zone, view.block.index);
    return { problems: m.fields, variantErrors: m.variant, status: m.other.length ? `${status} ${m.other.join(" ")}` : status };
  }
  return { problems: all, variantErrors: [], status };
}

/** One line for the model after a save, so Claude knows what the author changed by hand. */
export function savedNote(view: EditorView, plan: Extract<Plan, { kind: "save" }>): string {
  const where = view.item.url ?? view.item.path;
  if (view.editor === "block" && view.block) {
    const parts = [view.save.dataArgument in plan.args ? "its content" : "", "variant" in plan.args ? `its look (${plan.args.variant || "default"})` : ""].filter(Boolean).join(" and ");
    return `The author saved ${parts} of the ${view.block.type} block ${view.block.id} on ${where} in the ProofCMS editor (draft only, not published).`;
  }
  const keys = Object.keys(plan.args[view.save.dataArgument] ?? {});
  return `The author saved ${keys.length === 1 ? `the field ${keys[0]}` : `${keys.length} fields (${keys.join(", ")})`} of ${view.item.name} (${where}) in the ProofCMS editor (draft only, not published).`;
}

/** Versions the reviewers have; the server refuses edits to them. */
export const isLocked = (view: EditorView) => ["in_review", "pending_approval"].includes(view.version?.state ?? "");
