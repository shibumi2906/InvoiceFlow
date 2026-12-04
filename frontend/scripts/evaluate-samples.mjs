import { readFile, writeFile } from "node:fs/promises";
import { setTimeout as delay } from "node:timers/promises";
import { request } from "@playwright/test";

const root = new URL("../../samples/", import.meta.url);
const { cases, expectedPairs } = JSON.parse(await readFile(new URL("ground-truth.json", root), "utf8"));
const baseURL = new URL(process.env.INVOICEFLOW_EVAL_URL ?? "http://127.0.0.1:8080");
const provider = process.env.INVOICEFLOW_EVAL_PROVIDER;
const password = process.env.DEMO_PASSWORD;
if (!["127.0.0.1", "localhost", "[::1]"].includes(baseURL.hostname) || baseURL.protocol !== "http:") {
  throw new Error("Use a local HTTP Compose instance dedicated to evaluation.");
}
if (!password || !["Fake", "OpenAI"].includes(provider) || !process.argv[2]) {
  throw new Error("Set DEMO_PASSWORD and INVOICEFLOW_EVAL_PROVIDER, then pass the report output path.");
}
if (provider === "OpenAI" && !process.env.INVOICEFLOW_EVAL_MODEL) {
  throw new Error("Set INVOICEFLOW_EVAL_MODEL to the model configured in the evaluation stack.");
}

const mime = { pdf: "application/pdf", jpg: "image/jpeg", png: "image/png" };
const draftKeys = ["invoiceNumber", "invoiceDate", "dueDate", "currency", "netAmount", "taxAmount", "grossAmount"];
const transport = await request.newContext({ baseURL: baseURL.href });
let csrf;
const round = (number) => Math.round(number * 100) / 100;
const elapsed = (start) => Math.round(performance.now() - start);
const terminal = new Set(["NeedsReview", "ExtractionFailed"]);

async function call(method, path, options = {}) {
  const response = await transport.fetch(path, { method, ...options,
    headers: method === "GET" || !csrf ? {} : { [csrf.headerName]: csrf.requestToken } });
  return { status: response.status(), data: await response.json(), headers: response.headers() };
}

async function requireStatus(method, path, status, options) {
  const result = await call(method, path, options);
  if (result.status !== status) {
    throw new Error(`${method} ${path} returned ${result.status} ${result.data.code ?? ""}.`);
  }
  return result.data;
}

async function upload(sample) {
  const buffer = await readFile(new URL(`invoices/${sample.file}`, root));
  const options = { multipart: { file: { name: sample.file, mimeType: mime[sample.file.split(".").at(-1)], buffer } } };
  let response = await call("POST", "/api/invoices", options);
  if (response.status === 429) {
    const seconds = Number(response.headers["retry-after"]);
    await delay((Number.isFinite(seconds) ? seconds + 1 : 61) * 1000);
    response = await call("POST", "/api/invoices", options);
  }
  return response;
}

async function waitForExtraction(invoice) {
  const deadline = Date.now() + 600_000;
  while (!terminal.has(invoice.status) && Date.now() < deadline) {
    await delay(500);
    invoice = await requireStatus("GET", `/api/invoices/${invoice.id}`, 200);
  }
  if (!terminal.has(invoice.status)) throw new Error(`Extraction timed out for ${invoice.id}.`);
  return invoice;
}

function compareFields(expected, actual) {
  return Object.fromEntries(Object.entries(expected).map(([field, value]) => [
    field, actual != null && Object.hasOwn(actual, field) && actual[field] === value,
  ]));
}

function scoreFields(results) {
  return Object.fromEntries(Object.keys(cases[0].fields).map((field) => {
    const present = results.filter(({ file }) => cases.find((sample) => sample.file === file).fields[field] != null);
    const missing = results.filter((result) => !present.includes(result));
    const score = (rows) => {
      const correct = rows.filter((result) => result.correct[field]).length;
      return { correct, total: rows.length, rate: rows.length ? round(correct / rows.length) : null };
    };
    return [field, { present: score(present), missing: score(missing) }];
  }));
}

async function detectPairs(results, supplierIds, fieldsFor) {
  for (const result of results) {
    if (result.status !== "NeedsReview") {
      const current = await requireStatus("GET", `/api/invoices/${result.id}`, 200);
      if (current.status === "ExtractionFailed") {
        await requireStatus("POST", `/api/invoices/${result.id}/manual-review`, 200, { data: { version: current.version } });
      }
    }
    const invoice = await requireStatus("GET", `/api/invoices/${result.id}`, 200);
    const fields = fieldsFor(result);
    const data = { version: invoice.version, supplierId: supplierIds.get(fields?.supplierName) ?? null };
    for (const key of draftKeys) {
      const value = fields?.[key] ?? null;
      data[key] = typeof value === "number" ? String(value) : value;
    }
    await requireStatus("PATCH", `/api/invoices/${result.id}`, 200, { data });
  }

  const fileById = new Map(results.map((result) => [result.id, result.file]));
  const pairs = [];
  for (const result of results) {
    const invoice = await requireStatus("GET", `/api/invoices/${result.id}`, 200);
    for (const candidate of invoice.duplicateCandidates) {
      const other = fileById.get(candidate.otherInvoiceId);
      if (other && result.file < other) pairs.push({ left: result.file, right: other, kind: candidate.matchType });
    }
  }
  const matches = (pair, truth) => pair.left === truth.left && pair.right === truth.right;
  return {
    pairCount: pairs.length,
    missedTrueDuplicates: expectedPairs.filter((truth) => truth.sameInvoice && !pairs.some((pair) => matches(pair, truth))).length,
    alertsOnDistinctInvoices: pairs.filter((pair) => !expectedPairs.some((truth) => truth.sameInvoice && matches(pair, truth))).length,
    expectedPairKinds: expectedPairs.map((truth) => ({
      ...truth, observedKind: pairs.find((pair) => matches(pair, truth))?.kind ?? null,
    })),
  };
}

try {
  csrf = await requireStatus("GET", "/api/auth/csrf", 200);
  await requireStatus("POST", "/api/auth/login", 200, { data: { email: "operator@example.test", password } });
  csrf = await requireStatus("GET", "/api/auth/csrf", 200);
  const invoices = await requireStatus("GET", "/api/invoices", 200);
  if (invoices.totalCount !== 0) throw new Error("Use a fresh database for each evaluation.");

  const results = [];
  for (const sample of cases.filter((entry) => !entry.duplicateOf)) {
    const start = performance.now();
    const uploaded = await upload(sample);
    if (uploaded.status !== 201) throw new Error(`Upload failed for ${sample.file}: ${uploaded.status} ${uploaded.data.code ?? ""}.`);
    const invoice = await waitForExtraction(uploaded.data);
    const suggestion = invoice.latestExtraction?.suggestion ?? null;
    results.push({
      file: sample.file, id: invoice.id, tags: sample.tags, status: invoice.status,
      wallMs: elapsed(start), attempts: invoice.latestExtraction?.attemptCount ?? 0,
      failureCode: invoice.latestExtraction?.failureCode ?? null,
      correct: compareFields(sample.fields, suggestion), suggestion,
    });
    console.log(`${sample.file}: ${invoice.status}`);
  }
  const byteCopy = cases.find((sample) => sample.duplicateOf);
  const duplicate = await upload(byteCopy);
  const byteDuplicateDetected = duplicate.status === 409 && duplicate.data.code === "duplicate_file"
    && duplicate.data.existingInvoiceId === results.find(({ file }) => file === byteCopy.duplicateOf).id;

  const suppliers = new Map();
  for (const name of new Set(cases.map(({ fields }) => fields.supplierName))) {
    const supplier = await requireStatus("POST", "/api/suppliers", 201, { data: { name } });
    suppliers.set(name, supplier.id);
  }
  const extractionPairResults = await detectPairs(results, suppliers, ({ suggestion }) => suggestion);
  const groundTruthPairResults = await detectPairs(results, suppliers, ({ file }) => cases.find((sample) => sample.file === file).fields);
  const mismatches = results.flatMap((result) => Object.values(result.correct));
  const wallTimes = results.map(({ wallMs }) => wallMs).sort((a, b) => a - b);
  const report = {
    provider, model: provider === "Fake" ? "invoiceflow-fake-v1" : process.env.INVOICEFLOW_EVAL_MODEL,
    documentCount: cases.length, attemptedCount: results.length,
    successfulExtractions: results.filter((result) => result.suggestion != null).length,
    fieldScores: scoreFields(results),
    fieldsRequiringReview: { count: mismatches.filter((match) => !match).length, total: mismatches.length },
    byteDuplicateDetected, extractionPairResults, groundTruthPairResults,
    extractionWallMs: { median: wallTimes[Math.ceil(wallTimes.length * 0.5) - 1],
      p95: wallTimes[Math.ceil(wallTimes.length * 0.95) - 1] },
    externalAiCostUsd: provider === "Fake" ? 0 : null,
    humanReviewAndManualEntry: null,
    results: results.map(({ id, ...result }) => result),
  };
  await writeFile(process.argv[2], JSON.stringify(report, null, 2) + "\n");
  if (!byteDuplicateDetected || groundTruthPairResults.pairCount !== expectedPairs.length
    || groundTruthPairResults.expectedPairKinds.some((pair) => pair.observedKind !== pair.kind)) {
    throw new Error("The baseline duplicate scenarios did not match their expected results.");
  }
  console.log(`Scored ${results.length} extractions. Wrote ${process.argv[2]}.`);
} finally {
  await transport.dispose();
}
