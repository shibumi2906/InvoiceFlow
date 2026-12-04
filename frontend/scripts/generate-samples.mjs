import { copyFile, mkdir, writeFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";
import { chromium } from "@playwright/test";

const root = new URL("../../samples/", import.meta.url);
const formats = ["pdf", "png", "jpg"];
const cases = Array.from({ length: 30 }, (_, index) => {
  const id = String(index + 1).padStart(2, "0");
  const missing = new Map([[10, "invoiceNumber"], [13, "taxAmount"], [22, "invoiceDate"], [26, "grossAmount"]]);
  const arithmetic = [7, 16, 25].includes(index);
  const degraded = [2, 5, 8, 11, 14, 17, 20, 23].includes(index);
  const netAmount = index === 0 ? 100 : 80 + 3 * index;
  const taxAmount = index === 0 ? 18 : Number((netAmount * 0.15).toFixed(2));
  const fields = {
    supplierName: ["Example Supplies", "Synthetic Cedar Office", "Fictional Harbor Stationery"][index % 3],
    supplierTaxId: null,
    invoiceNumber: `DEMO-${id}`,
    invoiceDate: new Date(Date.UTC(2026, 10, 20 + index)).toISOString().slice(0, 10),
    dueDate: index === 0 ? null : new Date(Date.UTC(2026, 11, 20 + index)).toISOString().slice(0, 10),
    currency: index % 3 === 0 ? "ILS" : index % 3 === 1 ? "USD" : "EUR",
    netAmount,
    taxAmount,
    grossAmount: Number((netAmount + taxAmount - (arithmetic ? 1 : 0)).toFixed(2)),
  };
  if (missing.has(index)) fields[missing.get(index)] = null;
  const tags = [...(degraded ? ["degraded"] : []), ...(arithmetic ? ["arithmetic"] : []),
    ...(missing.has(index) ? ["missing"] : [])];
  return { file: `invoice-${id}.${formats[index % formats.length]}`, fields, tags };
});

// A reissued copy shares the business key but has a new due date and different bytes.
Object.assign(cases[28].fields, cases[4].fields, { dueDate: "2027-02-01" });
cases[28].tags.push("business_duplicate");
// These are distinct invoices. Their dates, currencies and totals deliberately collide.
const { invoiceDate, currency, netAmount, taxAmount, grossAmount } = cases[6].fields;
Object.assign(cases[29].fields, { invoiceDate, currency, netAmount, taxAmount, grossAmount });
cases[29].tags.push("likely_distinct");

function invoiceHtml({ fields, tags }, index) {
  const { supplierName, invoiceNumber, invoiceDate, dueDate, currency, netAmount, taxAmount, grossAmount } = fields;
  const row = (label, value) => value == null ? "" : `<tr><th>${label}</th><td>${value}</td></tr>`;
  const amount = (value) => value == null ? null : `${currency} ${value.toFixed(2)}`;
  const degraded = tags.includes("degraded");
  const alternate = index % 2 === 1;
  return `<!doctype html><html lang="en"><meta charset="utf-8"><style>
    @page { size: 640px 500px; margin: 0; }
    * { box-sizing: border-box; }
    body { margin: 0; font: 16px Arial, sans-serif; color: #263444; background: #fff; }
    article { height: 500px; padding: 38px 48px; border-top: 9px solid ${alternate ? "#126153" : "#243d67"}; }
    header { display: flex; justify-content: space-between; align-items: baseline; border-bottom: 1px solid; }
    h1 { margin: 0 0 12px; font-size: 29px; }
    header span { font-size: 12px; letter-spacing: .08em; }
    h2 { margin: 19px 0 12px; font-size: 22px; }
    table { width: 100%; border-collapse: collapse; }
    th, td { text-align: left; padding: 8px 0; border-bottom: 1px solid #d4d8dc; }
    td { text-align: right; }
    footer { margin-top: 22px; font-size: 12px; }
    ${degraded ? "article { transform: rotate(-1.4deg) scale(.94); filter: blur(1.4px) contrast(.67); background: #e6e4db; }" : ""}
  </style><article>
    <header><h1>Supplier invoice</h1><span>SYNTHETIC</span></header>
    <h2>${supplierName}</h2>
    <table>${row("Invoice number", invoiceNumber)}${row("Invoice date", invoiceDate)}
    ${row("Payment due", dueDate)}${row("Currency", currency)}${row("Subtotal", amount(netAmount))}
    ${row("Tax", amount(taxAmount))}${row("Total", amount(grossAmount))}</table>
    <footer>Office supplies · Fictional test document · Layout ${alternate ? "B" : "A"}</footer>
  </article></html>`;
}

const files = new URL("invoices/", root);
await mkdir(files, { recursive: true });
const browser = await chromium.launch();
try {
  const page = await browser.newPage({ viewport: { width: 640, height: 500 } });
  for (const [index, sample] of cases.entries()) {
    await page.setContent(invoiceHtml(sample, index));
    const path = fileURLToPath(new URL(sample.file, files));
    if (sample.file.endsWith(".pdf")) {
      await page.pdf({ path, preferCSSPageSize: true, printBackground: true });
    } else if (sample.file.endsWith(".jpg")) {
      await page.screenshot({ path, type: "jpeg", quality: sample.tags.includes("degraded") ? 28 : 85 });
    } else {
      await page.screenshot({ path });
    }
  }
  const duplicate = "invoice-31-copy.pdf";
  await copyFile(new URL(cases[0].file, files), new URL(duplicate, files));
  cases.push({ file: duplicate, fields: cases[0].fields, tags: ["byte_duplicate"], duplicateOf: cases[0].file });
  const expectedPairs = [
    { left: cases[4].file, right: cases[28].file, kind: "SupplierAndNumber", sameInvoice: true },
    { left: cases[6].file, right: cases[29].file, kind: "Likely", sameInvoice: false },
  ];
  await writeFile(new URL("ground-truth.json", root), JSON.stringify({ cases, expectedPairs }, null, 2) + "\n");
  console.log(`Wrote ${cases.length} synthetic invoices and their ground truth.`);
} finally {
  await browser.close();
}
