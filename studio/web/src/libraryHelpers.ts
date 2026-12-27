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

// ------------------------------------------------------------------------------------------------------------------
// Folders for Media and Forms. Shared items and media live under /data/{type}/, and may sit in folders inside that
// (upload_media and create_item take folder; move_page with folder files them elsewhere). Pages refer to them by id,
// so a folder is only for finding things.
// ------------------------------------------------------------------------------------------------------------------

export type Folder = { path: string; name: string; count: number; children: Folder[] };

/** The folder an item sits in: its tree path without the last part. */
export const parentOf = (path: string) => path.slice(0, path.lastIndexOf("/")) || "/";

/** Whether the item at path is in folder, or in a folder inside it. */
export const within = (path: string, folder: string) => path === folder || path.startsWith(folder + "/");

/** Words for a folder known only by its path: "/data/image/product-shots" reads "Product shots". */
export function folderLabel(path: string): string {
  const last = path.slice(path.lastIndexOf("/") + 1).replace(/-/g, " ");
  return last ? last[0].toUpperCase() + last.slice(1) : path;
}

/** The type folder (/data/image) a shared item or media path sits under, or null outside /data. */
export function typeRoot(path: string): string | null {
  const m = /^\/data\/[^/]+/.exec(path);
  return m ? m[0] : null;
}

/**
 * The folder tree under root: folders that hold items, folders the server listed (empty ones too) and folders made here but
 * not saved yet. count is how many items are anywhere inside. Children are sorted by name.
 */
export function folderTree(root: string, rootName: string, itemPaths: string[], folders: { path: string; name?: string }[] = []): Folder {
  const top: Folder = { path: root, name: rootName, count: 0, children: [] };
  const byPath = new Map<string, Folder>([[root, top]]);
  const names = new Map(folders.map((f) => [f.path, f.name]));
  const ensure = (path: string): Folder => {
    const found = byPath.get(path);
    if (found) return found;
    const node: Folder = { path, name: names.get(path) || folderLabel(path), count: 0, children: [] };
    byPath.set(path, node);
    ensure(parentOf(path)).children.push(node);
    return node;
  };
  for (const f of folders) if (f.path !== root && within(f.path, root)) ensure(f.path);
  for (const p of itemPaths) {
    if (!within(p, root) || p === root) continue;
    for (let f: string | null = parentOf(p); f; f = f === root ? null : parentOf(f)) ensure(f).count++;
  }
  const sort = (n: Folder) => { n.children.sort((a, b) => a.name.localeCompare(b.name)); n.children.forEach(sort); };
  sort(top);
  return top;
}

/** Every folder in a tree, depth first, with how deep it sits (the root is 0): for a picker or a narrow-screen list. */
export function flattenFolders(f: Folder, depth = 0): { folder: Folder; depth: number }[] {
  return [{ folder: f, depth }, ...f.children.flatMap((c) => flattenFolders(c, depth + 1))];
}

/** A folder path from a name typed in Studio, under parent: "Product shots" → parent + "/product-shots"; null if it has no letters or numbers. */
export function childFolderPath(parent: string, name: string): string | null {
  const slug = name.toLowerCase().normalize("NFKD").replace(/[\u0300-\u036f]/g, "").replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 80).replace(/-+$/, "");
  return slug ? `${parent}/${slug}` : null;
}

/**
 * The folder to send with an upload or a move, relative to the type folder ("products/shoes"), or "/" for the top of it.
 * Null when the folder isn't under that type, so the caller leaves it out.
 */
export function folderArg(folder: string, root: string): string | null {
  if (folder === root) return "/";
  return folder.startsWith(root + "/") ? folder.slice(root.length + 1) : null;
}
