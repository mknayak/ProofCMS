// Media and Forms, as Studio shows them. No React here, so it's tested on its own.

export type FormEntry = { itemId: string; blockId?: string | null; title: string; path: string; where: string; live: boolean; thisWeek?: number | null; total?: number | null };
export type Submission = { id: string; itemId: string; blockId?: string | null; pageUrl?: string | null; answers: Record<string, unknown>; createdAt: string };

/** A CSV of form answers: one column per question asked, oldest question first; cells a spreadsheet would run as formulas stay text. */
export function answersCsv(rows: Submission[]): string {
  const cols: string[] = [];
  for (const r of rows) for (const k of Object.keys(r.answers)) if (!cols.includes(k)) cols.push(k);
  const cell = (v: unknown) => {
    let s = v === null || v === undefined ? "" : typeof v === "string" ? v : JSON.stringify(v);
    if (s && "=+-@\t\r".includes(s[0])) s = "'" + s;
    return /[",\n\r]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
  };
  const lines = [["sent_at", "page", ...cols].map(cell).join(",")];
  for (const r of rows) lines.push([r.createdAt, r.pageUrl ?? "", ...cols.map((c) => r.answers[c])].map(cell).join(","));
  return lines.join("\n") + "\n";
}

/** A file picked in the browser, as base64 for upload_media. */
export function toBase64(bytes: Uint8Array): string {
  let bin = "";
  for (let i = 0; i < bytes.length; i += 0x8000) bin += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(bin);
}

export const MAX_UPLOAD = 10 * 1024 * 1024;
