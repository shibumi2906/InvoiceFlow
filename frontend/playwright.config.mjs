import { defineConfig } from "@playwright/test";

export default defineConfig({
  testDir: "./e2e",
  workers: 1,
  timeout: 60_000,
  expect: { timeout: 15_000 },
  use: {
    baseURL: process.env.INVOICEFLOW_E2E_URL ?? "http://127.0.0.1:8080",
    browserName: "chromium",
  },
});
