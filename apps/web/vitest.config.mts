import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

export default defineConfig({
  plugins: [react()],
  test: {
    environment: "jsdom",
    // vmThreads (Diagnóstico 4.6): isolated VM contexts on worker threads, faster and steadier than forks for jsdom.
    pool: "vmThreads",
    setupFiles: ["./test/setup.ts"],
    include: ["**/*.test.{ts,tsx}"],
    exclude: ["node_modules", ".next", "e2e/**", "playwright-report/**", "test-results/**"],
  },
});
