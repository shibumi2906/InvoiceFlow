import { useCallback, useEffect, useState } from "react";
import type { ReactNode } from "react";
import { ApiError, query, read } from "./api";
import { statusTitles } from "./types";
import type { Page, Status, Supplier } from "./types";

export function useResource<T>(path: string, enabled = true) {
  const [value, setValue] = useState<T | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [revision, setRevision] = useState(0);
  const [loading, setLoading] = useState(enabled);
  const reload = useCallback(() => setRevision((previous) => previous + 1), []);

  useEffect(() => {
    setValue(null);
  }, [path]);

  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    setError(null);
    setLoading(true);
    read<T>(path, controller.signal).then(
      (result) => { if (!controller.signal.aborted) setValue(result); },
      (reason) => { if (!controller.signal.aborted) setError(reason); },
    ).finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, [path, revision, enabled]);

  return { value, error, setValue, reload, loading };
}

export function Alert({ error, retry }: { error: unknown; retry?: () => void }) {
  if (!error) return null;
  const problem = error instanceof ApiError ? error.problem : undefined;
  const message = error instanceof TypeError ? "Could not reach InvoiceFlow. Try again."
    : error instanceof Error ? error.message : "The request could not be completed.";
  return <div className="alert" role="alert">
    <strong>{message}</strong>
    {problem?.errors?.length ? <ul>{problem.errors.map((item, index) =>
      <li key={index}>{fieldName(item.path)} · {item.message}</li>)}</ul> : null}
    {problem?.existingInvoiceId && <p><a href={invoiceUrl(problem.existingInvoiceId)}>Open the existing invoice →</a></p>}
    {problem?.code === "version_conflict" && <p>{problem.currentVersion && `Current version: ${problem.currentVersion}. `}
      Reload the record before retrying.</p>}
    {retry && <button className="secondary small" type="button" onClick={retry}>
      {problem?.code === "version_conflict" ? "Reload latest" : "Try again"}
    </button>}
  </div>;
}

export function Heading({ title, children }: { title: string; children?: ReactNode }) {
  return <div className="page-heading"><h1>{title}</h1>{children && <div className="actions">{children}</div>}</div>;
}

export function StatusPill({ status }: { status: Status }) {
  return <span className={`pill status-${status}`}><span aria-hidden="true" />{statusTitles[status]}</span>;
}

export function Pagination({ page, onPage }: { page: Page<unknown>; onPage: (page: number) => void }) {
  const pages = Math.max(1, Math.ceil(page.totalCount / page.pageSize));
  const start = page.totalCount ? Math.min((page.page - 1) * page.pageSize + 1, page.totalCount) : 0;
  const end = Math.min(page.page * page.pageSize, page.totalCount);
  return <div className="pagination">
    <span>{start}–{end} of {page.totalCount}</span>
    <div className="actions">
      <button className="secondary small" disabled={page.page <= 1} onClick={() => onPage(page.page - 1)}>Previous</button>
      <button className="secondary small" disabled={page.page >= pages} onClick={() => onPage(page.page + 1)}>Next</button>
    </div>
  </div>;
}

export function SupplierPicker({ id, value, label, selectedName, onChange, empty = "Choose a supplier" }: {
  id: string; value: string; label: string; selectedName?: string | null;
  onChange: (value: string) => void; empty?: string;
}) {
  const [search, setSearch] = useState("");
  const [names, setNames] = useState<Record<string, string>>({});
  const suppliers = useResource<Page<Supplier>>(query("/api/suppliers", { q: search, pageSize: 30 }));
  const items = suppliers.value?.items ?? [];
  return <div className="supplier-picker">
    <label htmlFor={id}>{label}</label>
    <input type="search" value={search} onChange={(event) => setSearch(event.target.value)}
      placeholder="Search suppliers" aria-label={`Search ${label.toLowerCase()}`} />
    <select id={id} value={value} onChange={(event) => {
      const selected = items.find((item) => item.id === event.target.value);
      if (selected) setNames((previous) => ({ ...previous, [selected.id]: selected.name }));
      onChange(event.target.value);
    }}>
      <option value="">{empty}</option>
      {value && !items.some((item) => item.id === value) &&
        <option value={value}>{names[value] ?? selectedName ?? "Selected supplier"}</option>}
      {items.map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}
    </select>
    {suppliers.error ? <span className="field-error" role="status">Could not load suppliers.</span> : null}
  </div>;
}

export function invoiceUrl(id: string) { return "#/invoices/" + id; }
export function originalUrl(id: string) { return "/api/invoices/" + encodeURIComponent(id) + "/file"; }
export const utcDay = (date = new Date()) => date.toISOString().slice(0, 10);
export function addDays(day: string, days: number) {
  if (!day) return "";
  const date = new Date(day + "T00:00:00Z");
  date.setUTCDate(date.getUTCDate() + days);
  return utcDay(date);
}

export function fieldName(path: string) {
  return path.replace(/^\//, "").split("/").map((part) =>
    /^\d+$/.test(part) ? String(Number(part) + 1) : part.replace(/([a-z])([A-Z])/g, "$1 $2")).join(" · ");
}

export function displayTimestamp(value: string) {
  return new Intl.DateTimeFormat("en", { dateStyle: "medium", timeStyle: "short" }).format(new Date(value));
}

export const brief = (id: string) => id.slice(0, 8);
