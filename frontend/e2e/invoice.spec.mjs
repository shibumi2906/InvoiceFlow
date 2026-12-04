import { randomUUID } from "node:crypto";
import { readFile } from "node:fs/promises";
import { expect, test } from "@playwright/test";
import { syntheticInvoice } from "./synthetic-invoice.mjs";

async function signIn(page, role) {
  const password = process.env.DEMO_PASSWORD;
  if (!password) throw new Error("Set DEMO_PASSWORD to the password used by the Compose demo accounts.");
  await page.goto("/");
  await page.getByLabel("Email", { exact: true }).fill(`${role}@example.test`);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

async function openUpload(page, file) {
  await page.getByRole("link", { name: "Invoices", exact: true }).first().click();
  await page.getByRole("link", { name: /Upload invoice/ }).click();
  await page.getByLabel("Invoice document").setInputFiles(file);
  await page.getByRole("button", { name: "Upload invoice", exact: true }).click();
}

function invoicePath(page) {
  const id = new URL(page.url()).hash.match(/^#\/invoices\/([0-9a-f-]{36})$/i)?.[1];
  if (!id) throw new Error("Expected the invoice detail route.");
  return `/api/invoices/${id}`;
}

async function expectProblem(response, status, code) {
  expect(response.status()).toBe(status);
  expect(await response.json()).toMatchObject({ code });
}

test("operator corrects an extracted invoice, approver returns and approves it, and both exports download", async ({ page, browser, baseURL }) => {
  const suffix = randomUUID().slice(0, 12);
  const supplier = `Synthetic Supplies ${suffix}`;
  const number = `E2E-${suffix}`;
  const file = syntheticInvoice(suffix);

  await signIn(page, "operator");
  await page.getByRole("link", { name: "Suppliers", exact: true }).click();
  await page.getByRole("button", { name: /Add supplier/ }).click();
  await page.getByLabel("Supplier name").fill(supplier);
  await page.getByLabel("Country code").fill("IL");
  await page.getByRole("button", { name: "Save supplier" }).click();
  await expect(page.getByText(supplier, { exact: true })).toBeVisible();

  await openUpload(page, file);
  await expect(page.getByRole("heading", { name: "Extracted suggestion" })).toBeVisible();
  await expect(page.getByRole("img", { name: "Original PDF page 1" })).toBeVisible();
  const address = page.url();
  const submit = page.getByRole("button", { name: "Submit for approval" });
  await submit.click();
  await expect(page.getByRole("alert")).toContainText("Review the invoice validation issues.");

  await page.getByRole("button", { name: "Apply suggested fields" }).click();
  await page.getByLabel("Supplier", { exact: true }).selectOption({ label: supplier });
  await page.getByLabel(/Invoice number/).fill(number);
  // Vary the date to keep reruns on the same stack independent of likely-duplicate matching.
  const date = new Date(Date.UTC(2016, 0, 1 + parseInt(suffix.slice(0, 8), 16) % 3660));
  await page.getByLabel(/Invoice date/).fill(date.toISOString().slice(0, 10));
  await page.getByRole("button", { name: "Save changes" }).click();
  await expect(page.getByRole("heading", { name: number, exact: true })).toBeVisible();
  await submit.click();
  await expect(page.getByText("Pending approval", { exact: true })).toBeVisible();

  await openUpload(page, file);
  await page.getByRole("link", { name: /Open the existing invoice/ }).click();
  await expect(page).toHaveURL(address);

  const approver = await browser.newPage({ baseURL });
  try {
    await signIn(approver, "approver");
    await approver.getByRole("link", { name: "Approvals", exact: true }).click();
    await approver.getByRole("link", { name: number, exact: true }).click();
    const comment = "Please add the corrected reference.";
    await approver.getByLabel("Return comment").fill(comment);
    await approver.getByRole("button", { name: "Return to operator" }).click();
    await expect(approver.getByText(comment, { exact: true })).toBeVisible();

    const corrected = number + "-R";
    await page.reload();
    await expect(page.getByText("Needs review", { exact: true })).toBeVisible();
    await page.getByLabel(/Invoice number/).fill(corrected);
    await page.getByRole("button", { name: "Save changes" }).click();
    await expect(page.getByRole("heading", { name: corrected, exact: true })).toBeVisible();
    await submit.click();
    await expect(page.getByText("Pending approval", { exact: true })).toBeVisible();
    await approver.reload();
    await approver.getByRole("button", { name: "Approve invoice" }).click();
    await expect(approver.getByText("Approved", { exact: true }).first()).toBeVisible();
    await expect(approver.getByLabel(/Invoice number/)).toBeDisabled();

    await approver.getByRole("link", { name: "Invoices", exact: true }).first().click();
    await approver.getByRole("checkbox", { name: `Select invoice ${corrected}` }).check();
    for (const format of ["CSV", "XLSX"]) {
      const [download] = await Promise.all([
        approver.waitForEvent("download"),
        approver.getByRole("button", { name: `Export ${format}` }).click(),
      ]);
      expect(download.suggestedFilename()).toMatch(new RegExp(`\\.${format.toLowerCase()}$`));
      const bytes = await readFile(await download.path());
      if (format === "CSV") {
        expect(bytes.toString("utf8")).toContain(corrected);
        expect(bytes.toString("utf8")).toContain("118.00");
      } else {
        expect(bytes.subarray(0, 4)).toEqual(Buffer.from([0x50, 0x4b, 0x03, 0x04]));
      }
    }
  } finally {
    await approver.close();
  }
});

test("failed extraction can be retried and followed by manual entry with the original intact", async ({ page }) => {
  const suffix = randomUUID();
  const file = syntheticInvoice(suffix, "fake-invalid.pdf");
  await signIn(page, "operator");
  await openUpload(page, file);
  const failure = page.getByRole("heading", { name: "Extraction failed" });
  await expect(failure).toBeVisible();
  const [retry] = await Promise.all([
    page.waitForResponse((response) => response.url().endsWith("/retry")),
    page.getByRole("button", { name: "Retry extraction" }).click(),
  ]);
  expect(retry.status()).toBe(202);
  expect(await retry.json()).toMatchObject({ status: "Uploaded" });
  await expect(failure).toBeVisible();
  await page.getByRole("button", { name: "Start manual review" }).click();
  await expect(page.getByText("Needs review", { exact: true })).toBeVisible();
  const number = `MANUAL-${suffix}`;
  await page.getByLabel(/Invoice number/).fill(number);
  await page.getByRole("button", { name: "Save changes" }).click();
  await expect(page.getByRole("heading", { name: number, exact: true })).toBeVisible();
  await page.reload();
  await expect(page.getByRole("heading", { name: number, exact: true })).toBeVisible();
  await expect(page.getByRole("img", { name: "Original PDF page 1" })).toBeVisible();
  const original = await page.request.get(invoicePath(page) + "/file?download=true");
  expect(original.ok()).toBe(true);
  expect(await original.body()).toEqual(file.buffer);
});

test("direct API calls enforce the session, antiforgery and role permissions", async ({ page, request }) => {
  const file = syntheticInvoice(randomUUID());
  await signIn(page, "operator");
  await openUpload(page, file);
  await expect(page.getByRole("heading", { name: "Extracted suggestion" })).toBeVisible();
  const path = invoicePath(page);
  await expectProblem(await request.get(path + "/file"), 401, "authentication_required");
  const original = await page.request.get(path + "/file?download=true");
  expect(original.ok()).toBe(true);
  expect(original.headers()["content-disposition"]).toContain("attachment");
  expect(original.headers()["x-content-type-options"]).toBe("nosniff");
  expect(await original.body()).toEqual(file.buffer);

  const detail = await page.request.get(path);
  expect(detail.ok()).toBe(true);
  const { version } = await detail.json();
  const data = { version, invoiceNumber: "UNAUTHORIZED CHANGE" };
  await expectProblem(await page.request.patch(path, { data }), 400, "invalid_csrf");

  const token = await page.request.get("/api/auth/csrf");
  expect(token.ok()).toBe(true);
  const { requestToken, headerName } = await token.json();
  await expectProblem(await page.request.post(path + "/approve", {
    headers: { [headerName]: requestToken }, data: { version },
  }), 403, "forbidden");
  await expectProblem(await page.request.get("/api/audit"), 403, "forbidden");
  expect(await (await page.request.get(path)).json()).toMatchObject({ version, invoiceNumber: null });
});
