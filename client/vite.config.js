import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// The build goes into the server's wwwroot, so one origin serves both the page and the API.
// DPoP proofs are checked against that origin, so there is no dev proxy.
export default defineConfig({
  plugins: [react()],
  build: { outDir: "../server/TideNotes.Server/wwwroot", emptyOutDir: true },
});
