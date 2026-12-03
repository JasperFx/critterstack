/// <reference types="vitest/config" />
import { fileURLToPath, URL } from "node:url";
import { defineConfig } from "vite";
import vue from "@vitejs/plugin-vue";

// The /api proxy targets the critterstack host's fixed port, 5525: its pages and API and the composed run console share
// it (critterstack#5). ws: true carries the SignalR websocket upgrade for /api/messages through the same proxy.
// CRITTERSTACK_URL (or the earlier STOAT_URL) points a dev server at a host elsewhere.
const stoatUrl = process.env.CRITTERSTACK_URL ?? process.env.STOAT_URL ?? "http://localhost:5525";

// https://vite.dev/config/
export default defineConfig({
  plugins: [vue()],
  test: {
    globals: true,
    // happy-dom environment for component-mount tests (Element Plus components
    // touch window/document at mount time). Logic-only store tests don't depend
    // on it but are unaffected.
    environment: "happy-dom",
    exclude: ["**/node_modules/**"],
    setupFiles: ["./src/__tests__/setup.ts"],
  },
  server: {
    proxy: {
      // The run console's pages and their files are the composed Bobcat.Ui's (src/Stoat/Hosting/ConsoleShell.cs): the
      // host serves them under critterstack's bar, so a dev server hands them over whole. /assets is safe to send on: Vite
      // serves this app's modules from /src and /@vite in development, never from /assets.
      "^/(runs|runners)(/.*)?$": { target: stoatUrl, changeOrigin: true },
      "/assets": { target: stoatUrl, changeOrigin: true },
      "/api": {
        target: stoatUrl,
        ws: true,
        changeOrigin: true,
        // Every request must come from critterstack's own origin. Through this proxy the page's origin is the dev
        // server's, so a request the dev server's own page sent is said to come from the target. Any other origin passes
        // through unchanged, and critterstack refuses it.
        // Every route refuses a foreign Origin (critterstack#45), the SignalR upgrade included, so the websocket's is rewritten too.
        configure: (proxy) => {
          proxy.on("proxyReq", (proxyReq, req) => {
            const origin = req.headers.origin;
            if (origin && req.headers.host && origin === `http://${req.headers.host}`) proxyReq.setHeader("origin", stoatUrl);
          });
          proxy.on("proxyReqWs", (proxyReq, req) => {
            const origin = req.headers.origin;
            if (origin && req.headers.host && origin === `http://${req.headers.host}`) proxyReq.setHeader("origin", stoatUrl);
          });
        },
      },
    },
  },
  resolve: {
    alias: {
      "@": fileURLToPath(new URL("./src", import.meta.url)),
    },
  },
});
