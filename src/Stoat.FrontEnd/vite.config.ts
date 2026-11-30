/// <reference types="vitest/config" />
import { fileURLToPath, URL } from "node:url";
import { defineConfig } from "vite";
import vue from "@vitejs/plugin-vue";

// The /api proxy targets the critterstack host's fixed dev port. ws: true carries the SignalR
// websocket upgrade for /api/messages through the same proxy. critterstack binds 5526 (coordination) and
// 5527 (its run receiver); 5525 is `bobcat ui`'s (stoat#128), and the two run side by side.
// CRITTERSTACK_URL (or the earlier STOAT_URL) points a second dev server at a second host, beside the one on 5526.
const stoatUrl = process.env.CRITTERSTACK_URL ?? process.env.STOAT_URL ?? "http://localhost:5526";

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
      "/api": {
        target: stoatUrl,
        ws: true,
        changeOrigin: true,
        // A runner Start must come from Stoat's own origin (stoat#245). Through this proxy the page's origin is the dev
        // server's, so a request the dev server's own page sent is said to come from the target. Any other origin passes
        // through unchanged, and Stoat refuses it.
        configure: (proxy) => {
          proxy.on("proxyReq", (proxyReq, req) => {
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
