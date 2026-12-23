import { useCallback, useEffect, useState } from "react";
import { api } from "./api";
import { outcomeLabel, outcomesFor, readyToImport, statusLabel, totals, type ImportBatch, type ImportReport, type ImportResult } from "./imports";
import { toBase64 } from "./libraryHelpers";

// ------------------------------------------------------------------------------------------------------------------
// Import: bring another site's content in from an import package (docs/import-package). Pick the .zip, Check it (nothing is
// written), then Import it as drafts, all or nothing. Each import is kept as a batch: Submit sends its drafts in link order (a
// Lite site publishes them), Undo takes back the drafts nobody has changed. The file goes straight to ProofCMS, not through a model.
// ------------------------------------------------------------------------------------------------------------------

const MAX_PACKAGE = 20 * 1024 * 1024;

export function ImportScreen({ site, lite, onChanged }: { site: string; lite: boolean; onChanged: () => void }) {
  const [file, setFile] = useState<File | null>(null);
  const [zip, setZip] = useState<string | null>(null);
  const [result, setResult] = useState<ImportResult | null>(null);
  const [batches, setBatches] = useState<ImportBatch[] | null>(null);
  const [busy, setBusy] = useState("");
  const [err, setErr] = useState("");
  const [onlyPublished, setOnlyPublished] = useState(true);

  const load = useCallback(() => {
    api<ImportBatch[]>(`/api/imports?site=${encodeURIComponent(site)}`).then(setBatches).catch((e) => setErr((e as Error).message));
  }, [site]);
  useEffect(load, [load]);
  useEffect(() => { setFile(null); setZip(null); setResult(null); }, [site]);

  const run = async (label: string, go: () => Promise<ImportResult>) => {
    setBusy(label); setErr("");
    try { setResult(await go()); } catch (e) { setErr((e as Error).message); }
    setBusy("");
  };

  const check = async () => {
    if (!file) return;
    if (file.size > MAX_PACKAGE) { setErr("That package is over 20 MB. Split it into several packages."); return; }
    const content = toBase64(new Uint8Array(await file.arrayBuffer()));
    setZip(content);
    await run("Checking…", () => api<ImportResult>("/api/imports", { method: "POST", body: { site, action: "validate", zip: content } }));
  };

  const importNow = () => run("Importing…", async () => {
    const r = await api<ImportResult>("/api/imports", { method: "POST", body: { site, action: "import", zip } });
    load(); onChanged();
    return r;
  });

  const submit = (batch: string) => run("Submitting…", async () => {
    const r = await api<ImportResult>(`/api/imports/${encodeURIComponent(batch)}/submit`, { method: "POST", body: { onlyPublishedBefore: onlyPublished } });
    load(); onChanged();
    return r;
  });

  const undo = (batch: string, dryRun: boolean) => run(dryRun ? "Checking…" : "Undoing…", async () => {
    const r = await api<ImportResult>(`/api/imports/${encodeURIComponent(batch)}/undo`, { method: "POST", body: { dryRun } });
    if (!dryRun) { load(); onChanged(); }
    return r;
  });

  const show = (batch: string) => run("Loading…", () => api<ImportResult>(`/api/imports/${encodeURIComponent(batch)}`));

  return (
    <div className="home library">
      <div className="home-head"><h2 className="grow">Import</h2></div>
      <div className="scrolly home-body">
        <p className="muted">
          Bring another site's pages, items and images in from an import package: a .zip with import.json, one JSON file per item and the
          media files. Check it first; nothing is written until you import, and then everything comes in as drafts or nothing does.
        </p>
        <form className="invite upload" onSubmit={(e) => { e.preventDefault(); void check(); }}>
          <b>Package</b>
          <input aria-label="Package .zip" type="file" accept=".zip,application/zip"
            onChange={(e) => { setFile(e.target.files?.[0] ?? null); setZip(null); setResult(null); }} />
          <button className="btn" type="submit" disabled={!!busy || !file}>{busy === "Checking…" ? busy : "Check"}</button>
          {readyToImport(result) && zip && (
            <button className="btn pri" type="button" disabled={!!busy} onClick={() => void importNow()}>{busy === "Importing…" ? busy : "Import as drafts"}</button>
          )}
          <span className="small muted">Up to 20 MB. Pages keep their old addresses.</span>
        </form>
        {busy && <p className="small muted" role="status">{busy}</p>}
        {err && <p className="error">{err}</p>}
        {result && <Report result={result} />}

        <h3>Imports on this site</h3>
        {!batches && !err && <p className="muted">Loading…</p>}
        {batches && batches.length === 0 && <p className="muted">No imports yet.</p>}
        {batches && batches.length > 0 && (
          <>
            <label className="small"><input type="checkbox" checked={onlyPublished} onChange={(e) => setOnlyPublished(e.target.checked)} />{" "}
              Submit only what was published on the old site</label>
            <table className="ac-table">
              <thead><tr><th>Import</th><th>Where it stands</th><th /></tr></thead>
              <tbody>
                {batches.map((b) => (
                  <tr key={b.batchId}>
                    <td><b>{b.name}</b><small>{new Date(b.at).toLocaleString()}{b.source ? ` · from ${b.source}` : ""} · {b.created} items</small></td>
                    <td>{statusLabel(b.status)}</td>
                    <td>
                      <button className="btn ghost sm" disabled={!!busy} onClick={() => void show(b.batchId)}>Report</button>
                      {b.status === "imported" && (
                        <button className="btn ghost sm" disabled={!!busy} onClick={() => void submit(b.batchId)}>{lite ? "Submit and publish" : "Submit"}</button>
                      )}
                      {b.status !== "undone" && (
                        <>
                          <button className="btn ghost sm" disabled={!!busy} onClick={() => void undo(b.batchId, true)}>What would undo remove?</button>
                          <button className="btn ghost sm danger" disabled={!!busy}
                            onClick={() => { if (window.confirm("Remove this import's drafts that nobody has published or changed?")) void undo(b.batchId, false); }}>Undo</button>
                        </>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </>
        )}
      </div>
    </div>
  );
}

function Report({ result }: { result: ImportResult }) {
  const r: ImportReport = result.report;
  const outcomes = outcomesFor(r.action);
  const failed = r.entries.filter((e) => e.outcome === "failed");
  const noted = r.entries.filter((e) => e.outcome !== "failed" && e.notes.length > 0);
  return (
    <section className="import-report" aria-label="Import report">
      <p role="status"><b>{result.summary}</b></p>
      {r.entries.length > 0 && (
        <table className="ac-table">
          <thead><tr><th />{outcomes.map((o) => <th key={o} className="num">{outcomeLabel(r.action, o)}</th>)}</tr></thead>
          <tbody>
            {totals(r).map((t) => (
              <tr key={t.group}><td>{t.group}</td>{outcomes.map((o) => <td key={o} className="num">{t.counts[o] ?? 0}</td>)}</tr>
            ))}
          </tbody>
        </table>
      )}
      {r.problems.length > 0 && (
        <>
          <h4>Problems with the package</h4>
          <ul>{r.problems.map((p, i) => <li key={i}>{p}</li>)}</ul>
        </>
      )}
      {failed.length > 0 && (
        <>
          <h4>{r.action === "submit" ? "Not submitted" : "Items to fix"}</h4>
          <ul>{failed.map((e, i) => <li key={i}><b>{e.key ?? e.url ?? e.title}</b>: {e.notes.join("; ")}</li>)}</ul>
        </>
      )}
      {r.notes.length > 0 && (
        <>
          <h4>Notes</h4>
          <ul>{r.notes.map((n, i) => <li key={i}>{n}</li>)}</ul>
        </>
      )}
      {noted.length > 0 && (
        <details>
          <summary>Notes on {noted.length} items</summary>
          <ul>{noted.map((e, i) => <li key={i}><b>{e.key ?? e.url ?? e.path ?? e.title}</b>: {e.notes.join("; ")}</li>)}</ul>
        </details>
      )}
    </section>
  );
}
