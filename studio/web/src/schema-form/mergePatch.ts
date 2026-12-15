/**
 * A JSON merge patch (RFC 7386) that turns `before` into `after`, as update_draft takes it: removed keys become null,
 * objects recurse, arrays and other values are replaced whole. Undefined means "no change".
 */
import { deepEqual } from "./validate";

export function mergePatch(before: Record<string, any>, after: Record<string, any>): Record<string, any> | undefined {
  const patch: Record<string, any> = {};
  for (const k of Object.keys(before)) if (!(k in after) || after[k] === undefined) patch[k] = null;
  for (const [k, v] of Object.entries(after)) {
    if (v === undefined) continue;
    const b = before[k];
    if (deepEqual(b, v)) continue;
    const bothObjects = b && v && typeof b === "object" && typeof v === "object" && !Array.isArray(b) && !Array.isArray(v);
    if (bothObjects) { const inner = mergePatch(b, v); if (inner) patch[k] = inner; }
    else patch[k] = v;
  }
  return Object.keys(patch).length ? patch : undefined;
}
