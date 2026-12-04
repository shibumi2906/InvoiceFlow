import { mkdir, mkdtemp, rmdir } from "node:fs/promises";
import { dirname, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { setTimeout as delay } from "node:timers/promises";
import { chromium, expect } from "@playwright/test";

const baseURL = new URL(process.env.INVOICEFLOW_E2E_URL ?? "http://127.0.0.1:8080");
const password = process.env.DEMO_PASSWORD;
if (!["127.0.0.1", "localhost", "[::1]"].includes(baseURL.hostname) || baseURL.protocol !== "http:") {
  throw new Error("Use a local Development instance dedicated to the recording.");
}
if (!password || !process.argv[2]) throw new Error("Set DEMO_PASSWORD and pass an output WebM path.");
const output = resolve(process.argv[2]);
await mkdir(dirname(output), { recursive: true });
const temporary = await mkdtemp(dirname(output) + sep + "invoiceflow-recording-");
const viewport = { width: 1280, height: 900 };
const browser = await chromium.launch();
const context = await browser.newContext({ baseURL: baseURL.href, viewport, recordVideo: { dir: temporary, size: viewport } });
const page = await context.newPage();
page.setDefaultTimeout(15_000);
const video = page.video();
let recorded = false;

async function signIn(role) {
  await page.getByLabel("Email", { exact: true }).fill(`${role}@example.test`);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

async function caption(text, milliseconds = 2200) {
  await page.evaluate((label) => {
    let caption = document.getElementById("demo-video-caption");
    if (!caption) {
      caption = document.createElement("div");
      caption.id = "demo-video-caption";
      caption.style.cssText = "position:fixed;bottom:16px;left:50%;transform:translateX(-50%);z-index:9999;"
        + "background:#142737;color:#fff;border-radius:8px;padding:10px 18px;font:600 17px system-ui;"
        + "box-shadow:0 2px 10px #0005;white-space:nowrap;pointer-events:none";
      document.body.append(caption);
    }
    caption.textContent = label;
  }, text);
  await delay(milliseconds);
}

try {
  await page.goto("/");
  await caption("InvoiceFlow · Synthetic invoice workflow");
  await signIn("operator");
  await page.getByRole("link", { name: "Suppliers", exact: true }).click();
  await page.getByRole("button", { name: /Add supplier/ }).click();
  await page.getByLabel("Supplier name").fill("Example Supplies");
  await page.getByLabel("Country code").fill("IL");
  await page.getByRole("button", { name: "Save supplier" }).click();
  await expect(page.getByText("Example Supplies", { exact: true })).toBeVisible();

  await page.getByRole("link", { name: "Invoices", exact: true }).click();
  await page.getByRole("link", { name: /Upload invoice/ }).click();
  const sample = new URL("../../samples/invoices/invoice-01.pdf", import.meta.url);
  await page.getByLabel("Invoice document").setInputFiles(fileURLToPath(sample));
  await caption("Operator uploads a synthetic PDF", 1500);
  await page.getByRole("button", { name: "Upload invoice", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Extracted suggestion" })).toBeVisible({ timeout: 15_000 });
  await expect(page.getByRole("img", { name: "Original PDF page 1" })).toBeVisible({ timeout: 15_000 });
  await caption("Fake extraction returns a suggestion beside the original");
  await page.getByRole("button", { name: "Apply suggested fields" }).click();
  await page.getByLabel("Supplier", { exact: true }).selectOption({ label: "Example Supplies" });
  await page.getByLabel(/Invoice number/).fill("DEMO-01");
  await caption("Operator compares the original and corrects the invoice number");
  await page.getByRole("button", { name: "Save changes" }).click();
  await expect(page.getByRole("heading", { name: "DEMO-01", exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Submit for approval" }).click();
  await expect(page.getByText("Pending approval", { exact: true })).toBeVisible();
  await page.evaluate(() => window.scrollTo(0, 0));
  await caption("The saved invoice is sent to the approval queue", 1700);
  await page.getByRole("button", { name: "Sign out", exact: true }).click();
  await signIn("approver");

  await page.getByRole("link", { name: "Approvals", exact: true }).click();
  await page.getByRole("link", { name: "DEMO-01", exact: true }).click();
  await caption("A different user reviews the queued invoice", 1700);
  await page.getByRole("button", { name: "Approve invoice" }).click();
  await expect(page.getByText("Approved", { exact: true }).first()).toBeVisible();
  await caption("Approver approves the invoice", 1500);
  await page.getByRole("link", { name: "Invoices", exact: true }).first().click();
  await page.getByRole("checkbox", { name: "Select invoice DEMO-01" }).check();
  const downloads = [];
  for (const format of ["CSV", "XLSX"]) {
    const [download] = await Promise.all([
      page.waitForEvent("download"),
      page.getByRole("button", { name: `Export ${format}` }).click(),
    ]);
    expect(await download.failure()).toBeNull();
    expect(download.suggestedFilename()).toMatch(new RegExp(`\\.${format.toLowerCase()}$`));
    downloads.push(format);
    await caption(`Downloaded ${downloads.join(" and ")} from the approved invoice`, 1700);
  }
  recorded = true;
} finally {
  try {
    await context.close();
    if (recorded) await video.saveAs(output);
    await video.delete();
    await rmdir(temporary);
  } finally {
    await browser.close();
  }
}
console.log(`Recorded complete synthetic workflow to ${output}.`);
