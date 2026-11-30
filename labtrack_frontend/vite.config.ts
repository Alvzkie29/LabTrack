import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import tailwindcss from "@tailwindcss/vite";
import { fileURLToPath } from "url";

const masterStatusPage = new URL("../LabSyncService/StatusPage/", import.meta.url);
const offlineSource = new URL("./src/offline/", import.meta.url);

export default defineConfig({
  plugins: [
    react(),
    tailwindcss(),
    {
      name: "labtrack-server-outage-page",
      apply: "build",
      generateBundle() {
        const styles = readFileSync(new URL("status.css", masterStatusPage), "utf8");
        const illustration = readFileSync(new URL("master-unreachable.png", masterStatusPage)).toString("base64");
        const script = readFileSync(new URL("master-status-link.js", offlineSource), "utf8").replace(/\r\n?/g, "\n");
        const scriptHash = createHash("sha256").update(script).digest("base64");
        const page = readFileSync(new URL("server-unreachable.html", offlineSource), "utf8")
          .replace("__STATUS_STYLES__", () => styles)
          .replace("__MASTER_STATUS_SCRIPT__", () => script)
          .replace("__STATUS_ILLUSTRATION__", () => "data:image/png;base64," + illustration);
        const worker = readFileSync(new URL("server-unreachable-sw.js", offlineSource), "utf8")
          .replace("__MASTER_STATUS_SCRIPT_HASH__", () => scriptHash)
          .replace('"__LABTRACK_UNREACHABLE_HTML__"', () => JSON.stringify(page));
        this.emitFile({ type: "asset", fileName: "server-unreachable-sw.js", source: worker });
      },
    },
  ],
  resolve: {
    alias: {
      "@": fileURLToPath(new URL("./src", import.meta.url)),
    },
  },
  server: {
    port: 3000,
  },
});
