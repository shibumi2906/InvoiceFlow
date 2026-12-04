import type { Problem } from "./types";

interface CsrfToken {
  requestToken: string;
  headerName: string;
}

const decimalKeys = new Set(["netAmount", "taxAmount", "grossAmount", "quantity", "unitPrice", "discountAmount"]);

export class ApiError extends Error {
  constructor(readonly status: number, readonly problem: Problem) {
    super(problem.title ?? "The request could not be completed.");
  }
}

async function requireSuccess(response: Response, notify = true): Promise<Response> {
  if (response.ok) return response;
  const problem: Problem = (await response.json().catch(() => null)) ?? {};
  if (notify && response.status === 401 && problem.code !== "invalid_credentials") {
    window.dispatchEvent(new Event("invoiceflow:session-ended"));
  }
  throw new ApiError(response.status, problem);
}

export async function read<T>(path: string, signal?: AbortSignal, notify = true): Promise<T> {
  const response = await requireSuccess(await fetch(path, signal ? { cache: "no-store", signal } : { cache: "no-store" }), notify);
  return parseJson<T>(await response.text());
}

export function parseJson<T>(json: string): T {
  // JSON numbers in extracted suggestions need their source digits before they enter an editable money field.
  return JSON.parse(json, (key: string, value: unknown, context?: { source?: string }) =>
    typeof value === "number" && decimalKeys.has(key) && context?.source ? context.source : value) as T;
}

export async function write(path: string, method: "POST" | "PATCH", data?: object, notify = true): Promise<Response> {
  const response = await requireSuccess(await fetch("/api/auth/csrf", { cache: "no-store" }), notify);
  const token: CsrfToken = await response.json();
  const headers: Record<string, string> = { [token.headerName]: token.requestToken };
  const multipart = data instanceof FormData;
  if (data && !multipart) headers["Content-Type"] = "application/json";
  return requireSuccess(await fetch(path, {
    method,
    headers,
    body: multipart ? data : data ? JSON.stringify(data) : undefined,
  }), notify);
}

export async function writeJson<T>(path: string, method: "POST" | "PATCH", data?: object): Promise<T> {
  return parseJson<T>(await (await write(path, method, data)).text());
}

export function query(path: string, values: Record<string, string | number | boolean | undefined>): string {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(values)) {
    if (value !== undefined && value !== "") params.set(key, String(value));
  }
  return params.size ? path + "?" + params.toString() : path;
}

export async function exportSelected(format: "csv" | "xlsx", ids: string[]): Promise<string> {
  const response = await write("/api/exports", "POST", { format, invoiceIds: ids });
  const batch = response.headers.get("X-Export-Batch-Id");
  const href = URL.createObjectURL(await response.blob());
  const link = document.createElement("a");
  link.href = href;
  link.download = `invoices${batch ? "-" + batch.replaceAll("-", "") : ""}.${format}`;
  document.body.append(link);
  link.click();
  link.remove();
  window.setTimeout(() => URL.revokeObjectURL(href), 1000);
  return link.download;
}
