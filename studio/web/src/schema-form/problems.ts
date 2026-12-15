/** Turning ProofCMS tool errors into problems the form can show on the matching field. Shared by Studio and the MCP app. */
import type { Problem } from "./validate";

/** The "- $.path: message" lines of a ProofCMS error ("{code}: {message}\nFix: …\n- $.title: is required."). */
export function parseProblems(message: string): Problem[] {
  return message.split("\n")
    .map((l) => /^- (\$[^:]*): (.*)$/.exec(l.trim()))
    .filter((m): m is RegExpExecArray => !!m)
    .map((m) => ({ path: m[1], message: m[2] }));
}

/** The first line and the Fix line of a ProofCMS error, for a status line under the form. */
export function errorSummary(message: string): string {
  const lines = message.split("\n").map((l) => l.trim()).filter(Boolean);
  const head = (lines[0] ?? "Save failed.").replace(/^[a-z_]+: /, "");
  const fix = lines.find((l) => l.startsWith("Fix: "));
  return fix ? `${head} ${fix.slice(5)}` : head;
}

/** Server paths for a block ($.zones.hero[0].inline.title) as the form's paths ($.title). Variant problems become "variant". */
export function blockProblems(problems: Problem[], zone: string, index: number): { fields: Problem[]; variant: string[]; other: string[] } {
  const base = `$.zones.${zone}[${index}]`;
  const out = { fields: [] as Problem[], variant: [] as string[], other: [] as string[] };
  for (const p of problems) {
    if (p.path === `${base}.inline`) out.fields.push({ path: "$", message: p.message });
    else if (p.path.startsWith(`${base}.inline.`) || p.path.startsWith(`${base}.inline[`)) out.fields.push({ path: "$" + p.path.slice(`${base}.inline`.length), message: p.message });
    else if (p.path === `${base}.variant`) out.variant.push(p.message);
    else out.other.push(`${p.path}: ${p.message}`);
  }
  return out;
}
