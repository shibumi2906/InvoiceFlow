import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";
import type { Plugin } from "vite";
import { readFileSync, readdirSync } from "node:fs";
import { fileURLToPath } from "node:url";

const api = "http://127.0.0.1:8080";
const pdfRoot = new URL("./node_modules/pdfjs-dist/", import.meta.url);

function pdfAssets(): Plugin {
  const files = new Map(["cmaps", "standard_fonts", "wasm", "iccs"].flatMap((folder) =>
    readdirSync(new URL(folder + "/", pdfRoot), { withFileTypes: true })
      .filter((entry) => entry.isFile())
      .map((entry) => {
        const name = folder + "/" + entry.name;
        return [name, fileURLToPath(new URL(name, pdfRoot))] as const;
      })));
  files.set("LICENSE", fileURLToPath(new URL("LICENSE", pdfRoot)));
  return {
    name: "invoiceflow-pdf-assets",
    configureServer(server) {
      server.middlewares.use("/pdf-assets", (request, response, next) => {
        const relative = request.url?.split("?")[0].slice(1) ?? "";
        const file = files.get(relative);
        if (!file) { next(); return; }
        response.setHeader("Content-Type", relative.endsWith(".wasm") ? "application/wasm"
          : relative.endsWith(".js") ? "text/javascript" : "application/octet-stream");
        response.end(readFileSync(file));
      });
    },
    generateBundle() {
      for (const [name, file] of files) {
        this.emitFile({ type: "asset", fileName: "pdf-assets/" + name, source: readFileSync(file) });
      }
    },
  };
}

export default defineConfig({
  plugins: [react(), pdfAssets()],
  server: {
    host: "127.0.0.1",
    proxy: { "/api": api, "/health": api },
  },
});
