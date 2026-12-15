// Turns the Vite build of the MCP app (dist/mcp-app) into one self-contained HTML file and writes it where ProofCMS.MCP
// embeds it (src/ProofCMS.MCP/Apps/editor.html). MCP hosts load an app view as a single HTML document with no network by default.
import { readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

const dist = fileURLToPath(new URL("../dist/mcp-app/", import.meta.url));
const out = fileURLToPath(new URL("../../src/ProofCMS.MCP/Apps/editor.html", import.meta.url));
let html = readFileSync(dist + "index.html", "utf8");
const read = (ref) => readFileSync(dist + ref.replace(/^\.?\//, ""), "utf8");
let scripts = 0, styles = 0;
html = html.replace(/<script type="module" crossorigin src="([^"]+)"><\/script>/g, (_, src) => {
  scripts++;
  return `<script type="module">${read(src).replace(/<\/script/gi, "<\\/script")}</script>`;
});
html = html.replace(/<link rel="stylesheet" crossorigin href="([^"]+)">/g, (_, href) => {
  styles++;
  return `<style>${read(href).replace(/<\/style/gi, "<\\/style")}</style>`;
});
if (scripts !== 1 || styles !== 1) throw new Error(`Expected one script and one stylesheet in the build, found ${scripts} and ${styles}.`);
if (/\b(src|href)="\.?\/?(app|assets)/.test(html)) throw new Error("The built page still points at a separate file.");
writeFileSync(out, html.endsWith("\n") ? html : html + "\n");
console.log(`Wrote ${out} (${(Buffer.byteLength(html) / 1024).toFixed(0)} KB)`);
