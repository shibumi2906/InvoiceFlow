import { mkdir } from "node:fs/promises";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { chromium, expect } from "@playwright/test";

const baseURL = new URL(process.env.INVOICEFLOW_E2E_URL ?? "http://127.0.0.1:8080");
const password = process.env.DEMO_PASSWORD;
if (!["127.0.0.1", "localhost", "[::1]"].includes(baseURL.hostname) || baseURL.protocol !== "http:") {
  throw new Error("Use a local Development instance dedicated to screenshot capture.");
}
if (!password) {
  throw new Error("Set DEMO_PASSWORD to the password used by the Compose demo accounts.");
}

const outDir = fileURLToPath(new URL("../../.local/screenshots/", import.meta.url));
await mkdir(outDir, { recursive: true });

const viewport = { width: 1280, height: 900 };
const browser = await chromium.launch();
const context = await browser.newContext({ baseURL: baseURL.href, viewport });
const page = await context.newPage();
page.setDefaultTimeout(15_000);

async function signIn(role) {
  await page.getByLabel("Email", { exact: true }).fill(`${role}@example.test`);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

async function shot(filename) {
  await page.screenshot({ path: resolve(outDir, filename), fullPage: false });
}

try {
  const supplier = "Example Supplies";
  const number = "DEMO-01";
  const file = fileURLToPath(new URL("../../samples/invoices/invoice-01.pdf", import.meta.url));

  await page.goto("/");
  await expect(page.getByRole("button", { name: "Sign in", exact: true })).toBeVisible();
  await shot("01-signin.png");

  await signIn("operator");
  await page.getByRole("link", { name: "Suppliers", exact: true }).click();
  await page.getByRole("button", { name: /Add supplier/ }).click();
  await page.getByLabel("Supplier name").fill(supplier);
  await page.getByLabel("Country code").fill("IL");
  await page.getByRole("button", { name: "Save supplier" }).click();
  await expect(page.getByText(supplier, { exact: true })).toBeVisible();

  await page.getByRole("link", { name: "Invoices", exact: true }).click();
  await page.getByRole("link", { name: /Upload invoice/ }).click();
  await page.getByLabel("Invoice document").setInputFiles(file);
  await page.getByRole("button", { name: "Upload invoice", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Extracted suggestion" })).toBeVisible();
  await expect(page.getByRole("img", { name: "Original PDF page 1" })).toBeVisible();

  await page.getByRole("button", { name: "Apply suggested fields" }).click();
  await page.getByLabel("Supplier", { exact: true }).selectOption({ label: supplier });
  await page.getByLabel(/Invoice number/).fill(number);
  await page.getByRole("button", { name: "Save changes" }).click();
  await expect(page.getByRole("heading", { name: number, exact: true })).toBeVisible();
  await page.evaluate(() => window.scrollTo(0, 0));
  await shot("03-review.png");

  await page.getByRole("button", { name: "Submit for approval" }).click();
  await expect(page.getByText("Pending approval", { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "Overview", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await shot("02-dashboard.png");

  await page.getByRole("button", { name: "Sign out", exact: true }).click();
  await signIn("approver");
  await page.getByRole("link", { name: "Approvals", exact: true }).click();
  await expect(page.getByRole("link", { name: number, exact: true })).toBeVisible();
  await shot("04-approvals.png");
  await page.getByRole("link", { name: number, exact: true }).click();
  await page.getByRole("button", { name: "Approve invoice" }).click();
  await expect(page.getByText("Approved", { exact: true }).first()).toBeVisible();

  await page.getByRole("button", { name: "Sign out", exact: true }).click();
  await signIn("admin");
  await page.getByRole("link", { name: "Audit log", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Audit log" })).toBeVisible();
  await shot("05-audit.png");
} finally {
  await context.close();
  await browser.close();
}

console.log(`Captured product screenshots to ${outDir}.`);
