// Draws the page's Mermaid diagrams (Diagram blocks). The layout loads this only on pages that have one.
// Mermaid comes from the jsDelivr CDN, the address Mermaid's own docs give; a site that would rather host it can
// override this file in its own theme.
import mermaid from "https://cdn.jsdelivr.net/npm/mermaid@11/dist/mermaid.esm.min.mjs";

mermaid.initialize({ startOnLoad: false, securityLevel: "strict" });
await mermaid.run({ querySelector: "pre.mermaid" });
