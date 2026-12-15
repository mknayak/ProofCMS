import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import { fileURLToPath } from "node:url";

/** The MCP app view (ui://proofcms/editor): one JS file and one CSS file, inlined into one HTML by scripts/inline-mcp-app.mjs. */
export default defineConfig({
  root: fileURLToPath(new URL("./mcp-app", import.meta.url)),
  base: "./",
  plugins: [react()],
  build: {
    outDir: fileURLToPath(new URL("../dist/mcp-app", import.meta.url)),
    emptyOutDir: true,
    assetsInlineLimit: 100_000_000,
    cssCodeSplit: false,
    modulePreload: false,
    rollupOptions: { output: { codeSplitting: false, entryFileNames: "app.js", assetFileNames: "app[extname]" } },
  },
});
