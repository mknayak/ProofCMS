// ------------------------------------------------------------------------------------------------------------------
// The print view of one proof record (save as PDF from the browser). Every printed page carries the record number and
// its fingerprint, so a page can't be passed off as part of another record. Everything from the record is escaped.
// ------------------------------------------------------------------------------------------------------------------

type Json = any;

export const esc = (v: unknown): string =>
  String(v ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]!);

const when = (iso?: string | null) => (iso ? new Date(iso).toUTCString().replace(" GMT", " UTC") : "");
const row = (k: string, v: unknown) => (v === undefined || v === null || v === "" ? "" : `<tr><th>${esc(k)}</th><td>${esc(v)}</td></tr>`);
const person = (p: Json) => (p ? `${p.name ?? p.by ?? p.user_id ?? "someone"}${p.ai_client && !["Studio", "browser", "bootstrap"].includes(p.ai_client) ? ` via ${p.ai_client}` : ""}` : "");

const DIMENSIONS: Record<string, string> = { intent: "Intent", brand: "Brand voice", policy: "Policy", ui: "Access and layout" };
const CLAIM: Record<string, string> = {
  key_fact: "Matched a key fact", source: "Backed by a source passage", general_knowledge: "Passed as general knowledge", not_traced: "Not traced",
};

export function proofPrintHtml(view: { summary: Json; record: Json; integrity: Json; later?: Json[] }, people: "names" | "ids" = "names"): string {
  const r = view.record, s = view.summary, i = view.integrity;
  const live = r.what_went_live ?? {};
  const asked = r.what_was_asked ?? {};
  const wrote = r.who_wrote_it ?? {};
  const dec = r.decision ?? {};
  const review = r.review;
  const sections: string[] = [];

  sections.push(`<section><h2>What went live</h2><table>${[
    row("Page", live.title), row("Address", live.url ?? live.path), row("Version", live.version), row("Content hash", live.content_hash),
    row("Live since", when(live.live_since)), row("Publish job", live.publish_job?.id), row("Snapshot", live.publish_job?.snapshot_id),
    row("Replaced", live.replaced?.record ? `${live.replaced.record} (${live.replaced.version_id})` : ""),
  ].join("")}</table></section>`);

  if (Object.keys(asked).length)
    sections.push(`<section><h2>What was asked</h2><table>${[
      row("Purpose", asked.purpose), row("Audience", asked.audience), row("Key points", (asked.key_points ?? []).join("; ")),
      row("Call to action", asked.call_to_action), row("Sources", (asked.sources ?? []).join("; ")),
    ].join("")}</table></section>`);

  if (wrote.writers?.length || wrote.submitted)
    sections.push(`<section><h2>Who wrote it</h2><ul>${(wrote.writers ?? []).map((w: Json) =>
      `<li>${esc(person(w))}: ${esc(w.edits)} edit${w.edits === 1 ? "" : "s"}, ${esc(when(w.first_at))} to ${esc(when(w.last_at))}</li>`).join("")}
      ${wrote.submitted ? `<li>Sent for review by ${esc(person(wrote.submitted))}, ${esc(when(wrote.submitted.at))}${wrote.submitted.note ? `: “${esc(wrote.submitted.note)}”` : ""}</li>` : ""}</ul></section>`);

  if (r.claims?.length)
    sections.push(`<section><h2>Claims and sources</h2><table><tr><th>Claim</th><th>Backed by</th></tr>${r.claims.map((c: Json) =>
      `<tr><td>${esc(c.claim)}</td><td>${esc(CLAIM[c.backed_by] ?? c.backed_by ?? "")}${c.source ? `: ${esc(c.source)}` : ""}${c.quote ? ` “${esc(c.quote)}”` : ""}</td></tr>`).join("")}</table></section>`);

  if (review)
    sections.push(`<section><h2>Review</h2><p>${esc(review.outcome)}${review.reason ? `: ${esc(review.reason)}` : ""}${review.model ? ` · model ${esc(review.model)}` : ""}</p>
      <table><tr><th>Check</th><th>Score</th><th>Bar</th></tr>${(review.dimensions ?? []).map((d: Json) =>
        `<tr><td>${esc(DIMENSIONS[d.dimension] ?? d.dimension)}</td><td>${esc(d.score)}</td><td>${esc(d.threshold)}</td></tr>`).join("")}</table></section>`);

  sections.push(`<section><h2>Decision</h2><p>${esc(r.summary)}</p>${(dec.approvals ?? []).length ? `<ul>${dec.approvals.map((a: Json) =>
    `<li>${esc(person(a))}, ${esc(when(a.at))}${a.confirmed_with ? `, confirmed with ${esc(a.confirmed_with)}` : ""}${a.comment ? `: “${esc(a.comment)}”` : ""}</li>`).join("")}</ul>` : ""}
    ${dec.rule ? `<p>Rule: ${esc(dec.rule)}</p>` : ""}</section>`);

  if (r.what) sections.push(`<section><h2>What happened</h2><p>${esc(person(r.what))}${r.what.verdict ? `: ${esc(r.what.verdict)}` : ""}${r.what.note ? `, “${esc(r.what.note)}”` : ""}</p></section>`);

  if (view.later?.length)
    sections.push(`<section><h2>Afterwards</h2><ul>${view.later.map((l: Json) => `<li>${esc(l.record)}: ${esc(l.summary)}, ${esc(when(l.recordedAt))}</li>`).join("")}</ul></section>`);

  sections.push(`<section><h2>Integrity</h2><table>${[
    row("Fingerprint (SHA-256)", i.hash), row("Previous record", r.chain?.previous ? `${r.chain.previous.record} · ${r.chain.previous.hash}` : "First record on the site"),
    row("Signed with", `${i.keyId} (${i.algorithm})`), row("Signature", i.signature),
    row("Verified when printed", i.verified ? "Yes: the hash, signature and link to the previous record match." : `No: ${i.problem ?? "unknown problem"}`),
  ].join("")}</table>
  <p class="small">To check it without ProofCMS, export the record as JSON: its signed_text hashes to the fingerprint, and the signature checks with the site's public key at /.well-known/proofcms-proof-keys.</p></section>`);

  return `<!doctype html><html lang="en"><head><meta charset="utf-8"><title>${esc(s.record)} · ${esc(live.title ?? s.title)}</title>
<style>
  body { font: 13px/1.5 system-ui, sans-serif; color: #111; margin: 24px 32px 60px; }
  h1 { font-size: 22px; margin: 0 0 4px; } h2 { font-size: 14px; margin: 18px 0 6px; border-bottom: 2px solid #111; padding-bottom: 2px; }
  table { border-collapse: collapse; width: 100%; } th, td { text-align: left; vertical-align: top; padding: 4px 8px 4px 0; border-bottom: 1px solid #ddd; }
  th { width: 28%; font-weight: 600; } td { overflow-wrap: anywhere; } ul { margin: 0; padding-left: 18px; } .small { font-size: 11px; color: #555; }
  .meta { color: #444; } .rebuilt { color: #8a4600; font-weight: 600; }
  footer { position: fixed; bottom: 0; left: 0; right: 0; padding: 6px 32px; font-size: 10px; color: #444; border-top: 1px solid #ccc; background: #fff; }
  section { break-inside: avoid; }
  @media screen { .bar { position: sticky; top: 0; background: #fff; padding: 8px 0; } }
  @media print { .bar { display: none; } }
</style></head><body>
<div class="bar"><button onclick="window.print()">Print or save as PDF</button></div>
<h1>${esc(s.record)}: ${esc(live.title ?? s.title)}</h1>
<p class="meta">Proof record of ${esc(r.site?.name ?? "")} · recorded ${esc(when(r.recorded_at))}${people === "ids" ? " · people shown by id" : ""}</p>
${r.rebuilt ? `<p class="rebuilt">Rebuilt after the fact from stored history: this version went live before proof records existed.</p>` : ""}
${sections.join("\n")}
<footer>${esc(s.record)} · fingerprint ${esc(i.hash)}</footer>
<script>window.addEventListener("load", () => setTimeout(() => window.print(), 300));</script>
</body></html>`;
}
