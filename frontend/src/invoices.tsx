import { useState } from "react";
import type { FormEvent } from "react";
import { exportSelected, query, writeJson } from "./api";
import { addDays, Alert, brief, Heading, invoiceUrl, Pagination, StatusPill, SupplierPicker, useResource } from "./ui";
import { statuses, statusTitles } from "./types";
import type { InvoiceDetail, InvoiceSummary, Page } from "./types";

export function Invoices({ approval, canUpload, canExport, initialStatus }: {
  approval?: boolean; canUpload: boolean; canExport: boolean; initialStatus?: string | null;
}) {
  const [page, setPage] = useState(1);
  const [status, setStatus] = useState(approval ? "PendingApproval" : initialStatus ?? "");
  const [number, setNumber] = useState("");
  const [supplier, setSupplier] = useState("");
  const [from, setFrom] = useState("");
  const [through, setThrough] = useState("");
  const [selected, setSelected] = useState(new Set<string>());
  const [error, setError] = useState<unknown>(null);
  const [message, setMessage] = useState("");
  const [working, setWorking] = useState(false);

  const invoices = useResource<Page<InvoiceSummary>>(query("/api/invoices", {
    status, number, supplierId: supplier, invoiceDateFrom: from, invoiceDateTo: addDays(through, 1), page,
  }));

  function update<T>(set: (value: T) => void, value: T) {
    setPage(1);
    set(value);
  }

  async function runExport(format: "csv" | "xlsx") {
    setWorking(true);
    setError(null);
    setMessage("");
    try {
      await exportSelected(format, Array.from(selected));
      setMessage(`Exported ${selected.size} ${selected.size === 1 ? "invoice" : "invoices"} as ${format.toUpperCase()}.`);
    } catch (reason) {
      setError(reason);
    } finally {
      setWorking(false);
    }
  }

  return <>
    <Heading title={approval ? "Approvals" : "Invoices"}>
      {canUpload && !approval && <a className="button primary" href="#/upload">＋ Upload invoice</a>}
    </Heading>
    <section className="surface filters" aria-label="Invoice filters">
      {!approval && <label>Status<select value={status} onChange={(event) => update(setStatus, event.target.value)}>
        <option value="">All statuses</option>
        {statuses.map((name) => <option key={name} value={name}>{statusTitles[name]}</option>)}
      </select></label>}
      <label>Invoice number<input type="search" value={number} placeholder="Search by number" maxLength={200}
        onChange={(event) => update(setNumber, event.target.value)} /></label>
      <SupplierPicker id="invoice-supplier-filter" label="Supplier" value={supplier} empty="All suppliers"
        onChange={(value) => update(setSupplier, value)} />
      <label>Invoice date from<input type="date" value={from} onChange={(event) => update(setFrom, event.target.value)} /></label>
      <label>Invoice date through<input type="date" value={through} min={from || undefined}
        onChange={(event) => update(setThrough, event.target.value)} /></label>
    </section>
    <Alert error={error} />
    <Alert error={invoices.error} retry={invoices.reload} />
    {message && <p className="notice" role="status">{message}</p>}
    <section className="surface table-panel" aria-label={approval ? "Approval queue" : "Invoice results"}>
      {canExport && !approval && <div className="table-toolbar">
        <div><h2>Invoice register</h2><span className="muted">{selected.size} selected</span></div>
        <div className="actions">
          {selected.size > 0 && <button className="text-button" onClick={() => setSelected(new Set())}>Clear selection</button>}
          <button className="secondary" disabled={!selected.size || working} onClick={() => void runExport("csv")}>Export CSV</button>
          <button className="secondary" disabled={!selected.size || working} onClick={() => void runExport("xlsx")}>Export XLSX</button>
        </div>
      </div>}
      {!invoices.value && !invoices.error ? <p className="empty" role="status">Loading invoices…</p> : null}
      {invoices.value && invoices.value.items.length === 0 && <p className="empty">{approval ? "No invoices are awaiting approval." : "No invoices match these filters."}</p>}
      {invoices.value && invoices.value.items.length > 0 && <div className="table-scroll">
        <table>
          <thead><tr>
            {canExport && !approval && <th scope="col" className="selection-col"><span className="sr-only">Export selection</span></th>}
            <th scope="col">Invoice</th><th scope="col">Supplier</th><th scope="col">Invoice date</th>
            <th scope="col" className="numeric">Total</th><th scope="col">Status</th><th scope="col">Checks</th>
          </tr></thead>
          <tbody>{invoices.value.items.map((invoice) => <tr key={invoice.id}>
            {canExport && !approval && <td>{invoice.status === "Approved" && <input type="checkbox"
              aria-label={`Select invoice ${invoice.invoiceNumber ?? brief(invoice.id)}`} checked={selected.has(invoice.id)}
              disabled={!selected.has(invoice.id) && selected.size >= 500}
              onChange={(event) => {
                const checked = event.target.checked;
                setSelected((previous) => {
                  const next = new Set(previous);
                  if (checked) next.add(invoice.id);
                  else next.delete(invoice.id);
                  return next;
                });
              }} />}</td>}
            <td><a className="table-link" href={invoiceUrl(invoice.id)}>{invoice.invoiceNumber ?? "Draft " + brief(invoice.id)}</a></td>
            <td>{invoice.supplierName ?? "—"}</td><td>{invoice.invoiceDate ?? "—"}</td>
            <td className="numeric">{invoice.grossAmount ? `${invoice.currency ?? ""} ${invoice.grossAmount}` : "—"}</td>
            <td><StatusPill status={invoice.status} /></td>
            <td>{[invoice.hasBlockingIssues && "Validation", invoice.hasUnresolvedDuplicates && "Duplicate"].filter(Boolean).join(" · ") || "—"}</td>
          </tr>)}</tbody>
        </table>
      </div>}
      {invoices.value && <Pagination page={invoices.value} onPage={setPage} />}
    </section>
  </>;
}

export function Upload() {
  const [file, setFile] = useState<File | null>(null);
  const [working, setWorking] = useState(false);
  const [error, setError] = useState<unknown>(null);

  async function upload(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!file) return;
    setWorking(true);
    setError(null);
    const body = new FormData();
    body.set("file", file);
    try {
      const invoice = await writeJson<InvoiceDetail>("/api/invoices", "POST", body);
      window.location.hash = invoiceUrl(invoice.id);
    } catch (reason) {
      setError(reason);
    } finally {
      setWorking(false);
    }
  }

  return <>
    <a className="back-link" href="#/invoices">← Invoices</a>
    <Heading title="Upload invoice" />
    <form className="surface upload-card" onSubmit={upload}>
      <div className="upload-area" onDragOver={(event) => event.preventDefault()} onDrop={(event) => {
        event.preventDefault();
        if (!working) setFile(event.dataTransfer.files.item(0));
      }}>
        <span className="upload-icon" aria-hidden="true">↑</span>
        <label htmlFor="invoice-file">Invoice document</label>
        <p>PDF, JPG or PNG · Up to 20 MiB</p>
        <input id="invoice-file" type="file" accept=".pdf,.jpg,.jpeg,.png,application/pdf,image/jpeg,image/png"
          disabled={working} onChange={(event) => setFile(event.target.files?.item(0) ?? null)} />
        {file && <p role="status">{file.name} · {Math.max(1, Math.round(file.size / 1024)).toLocaleString("en")} KB</p>}
      </div>
      <Alert error={error} />
      <div className="actions"><button type="submit" disabled={working || !file}>{working ? "Uploading…" : "Upload invoice"}</button>
        <a className="button secondary" href="#/invoices">Cancel</a></div>
    </form>
  </>;
}
