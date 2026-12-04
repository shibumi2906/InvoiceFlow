import { useEffect, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import { ApiError, writeJson } from "./api";
import type { Profile } from "./auth";
import { OriginalPreview } from "./preview";
import type { InvoiceDetail, InvoiceLine, Suggestion, ValidationIssue } from "./types";
import { Alert, brief, displayTimestamp, fieldName, Heading, invoiceUrl, originalUrl, StatusPill, SupplierPicker, useResource } from "./ui";

type Draft = Pick<InvoiceDetail, "supplierId" | "invoiceNumber" | "invoiceDate" | "dueDate" | "currency" |
  "netAmount" | "taxAmount" | "grossAmount" | "lines" | "reconcileLineTotals" | "reconciliationComment">;

const textFields = [
  ["invoiceNumber", "Invoice number"], ["invoiceDate", "Invoice date"], ["dueDate", "Due date"],
  ["netAmount", "Net amount"], ["taxAmount", "Tax amount"], ["grossAmount", "Gross amount"],
] as const;
const lineFields: Array<[keyof InvoiceLine, string]> = [
  ["description", "Description"], ["quantity", "Quantity"], ["unitPrice", "Unit price"],
  ["discountAmount", "Discount"], ["netAmount", "Line net"], ["taxAmount", "Line tax"],
];

const failureTitles: Record<string, string> = {
  invalid_extraction_response: "The extracted data did not match the invoice schema.",
  provider_refused: "The extraction provider could not process this document.",
  provider_incomplete: "The extraction provider returned an incomplete response.",
  provider_rate_limited: "The extraction provider rate limit was reached.",
  provider_timeout: "The extraction request timed out.",
  provider_unavailable: "The extraction provider was unavailable.",
  provider_rejected_request: "The extraction provider rejected the request.",
  lease_expired: "The extraction attempt expired.",
  file_unavailable: "The stored original is unavailable.",
};

function savedDraft(invoice: InvoiceDetail): Draft {
  return {
    supplierId: invoice.supplierId, invoiceNumber: invoice.invoiceNumber, invoiceDate: invoice.invoiceDate,
    dueDate: invoice.dueDate, currency: invoice.currency, netAmount: invoice.netAmount,
    taxAmount: invoice.taxAmount, grossAmount: invoice.grossAmount, lines: invoice.lines,
    reconcileLineTotals: invoice.reconcileLineTotals, reconciliationComment: invoice.reconciliationComment,
  };
}

function numericSuggestion(value: number | string | null): string | null {
  if (typeof value === "string" && /^-?\d+(?:\.\d+)?$/.test(value)) return value;
  if (typeof value === "number" && /^-?\d+(?:\.\d+)?$/.test(String(value)) && String(value).length <= 14)
    return String(value);
  return null;
}

export function applySuggestion(draft: Draft, suggestion: Suggestion): Draft {
  return {
    ...draft,
    invoiceNumber: suggestion.invoiceNumber ?? draft.invoiceNumber,
    invoiceDate: suggestion.invoiceDate ?? draft.invoiceDate,
    dueDate: suggestion.dueDate ?? draft.dueDate,
    currency: ["ILS", "USD", "EUR"].includes(suggestion.currency ?? "") ? suggestion.currency : draft.currency,
    netAmount: numericSuggestion(suggestion.netAmount) ?? draft.netAmount,
    taxAmount: numericSuggestion(suggestion.taxAmount) ?? draft.taxAmount,
    grossAmount: numericSuggestion(suggestion.grossAmount) ?? draft.grossAmount,
    lines: draft.lines.length || !suggestion.lines.length ? draft.lines : suggestion.lines.map((line) => ({
      description: typeof line.description === "string" ? line.description : null,
      quantity: numericSuggestion(line.quantity),
      unitPrice: numericSuggestion(line.unitPrice),
      discountAmount: numericSuggestion(line.discountAmount),
      netAmount: numericSuggestion(line.netAmount),
      taxAmount: numericSuggestion(line.taxAmount),
    })),
  };
}

export function Review({ id, profile }: { id: string; profile: Profile }) {
  const record = useResource<InvoiceDetail>("/api/invoices/" + encodeURIComponent(id));
  const invoice = record.value;
  const isProcessing = invoice?.status === "Uploaded" || invoice?.status === "Extracting";
  const reload = record.reload;
  useEffect(() => {
    if (!isProcessing || record.loading) return;
    const timer = window.setTimeout(reload, 1600);
    return () => window.clearTimeout(timer);
  }, [isProcessing, record.loading, reload]);
  return <>
    <a className="back-link" href={invoice?.status === "PendingApproval" && profile.roles.includes("Approver")
      ? "#/approvals" : "#/invoices"}>← {invoice?.status === "PendingApproval" && profile.roles.includes("Approver") ? "Approvals" : "Invoices"}</a>
    <Heading title={invoice?.invoiceNumber ?? (invoice ? "Invoice " + brief(invoice.id) : "Invoice")}>
      {invoice && <StatusPill status={invoice.status} />}
    </Heading>
    <Alert error={record.error} retry={reload} />
    {!invoice && !record.error ? <p role="status">Loading invoice…</p> : null}
    {invoice && <div className="review-layout">
      <aside className="surface original-card">
        <div className="card-header"><div><h2>Original</h2><span className="muted file-name">{invoice.file.name}</span></div>
          <a className="button secondary small" href={originalUrl(invoice.id) + "?download=true"}>Download original</a>
        </div>
        <OriginalPreview id={invoice.id} file={invoice.file} />
      </aside>
      <InvoiceEditor key={invoice.version} invoice={invoice} profile={profile} onUpdate={record.setValue} onReload={reload} />
    </div>}
  </>;
}

function InvoiceEditor({ invoice, profile, onUpdate, onReload }: {
  invoice: InvoiceDetail; profile: Profile; onUpdate: (invoice: InvoiceDetail) => void; onReload: () => void;
}) {
  const [draft, setDraft] = useState(() => savedDraft(invoice));
  const [error, setError] = useState<unknown>(null);
  const [working, setWorking] = useState(false);
  const [returnNote, setReturnNote] = useState("");
  const [selectedSupplierName, setSelectedSupplierName] = useState(invoice.supplierName);
  const operator = profile.roles.includes("Operator");
  const approver = profile.roles.includes("Approver");
  const editable = operator && invoice.status === "NeedsReview";
  const canDecide = approver && invoice.status === "PendingApproval" && invoice.uploadedBy !== profile.id;
  const dirty = JSON.stringify(savedDraft(invoice)) !== JSON.stringify(draft);
  const path = "/api/invoices/" + invoice.id;
  const conflicts = error instanceof ApiError && error.problem.code === "version_conflict";
  const extraction = invoice.latestExtraction;
  const uncertain = new Set(extraction?.suggestion?.uncertainFields ?? []);

  async function send(action: string, data: object = {}) {
    setError(null);
    setWorking(true);
    try {
      const saved = await writeJson<InvoiceDetail>(path + action, action ? "POST" : "PATCH", { ...data, version: invoice.version });
      onUpdate(saved);
    } catch (reason) {
      setError(reason);
    } finally {
      setWorking(false);
    }
  }

  function change<K extends keyof Draft>(key: K, value: Draft[K]) {
    setDraft((previous) => ({ ...previous, [key]: value }));
  }

  function check(name: string): ValidationIssue | undefined {
    return invoice.validationIssues.find((issue) => issue.path === name && issue.severity === "error");
  }

  function indication(name: string) {
    return uncertain.has(name) ? <span className="uncertain">Check suggestion</span> : null;
  }

  function inlineError(name: string) {
    const issue = !dirty && check(name);
    return issue ? <small className="field-error">{issue.message}</small> : null;
  }

  return <div className="review-form">
    <Alert error={error} retry={conflicts ? () => { setError(null); onReload(); } : undefined} />
    {(invoice.status === "Uploaded" || invoice.status === "Extracting") && <p className="notice" role="status">Extraction in progress. Results will appear here.</p>}
    {"ExtractionFailed" === invoice.status && <section className="surface card">
      <h2>Extraction failed</h2>
      <p>{failureTitles[extraction?.failureCode ?? ""] ?? "This document is available for manual review."}</p>
      {operator && <div className="actions">
        <button disabled={working} onClick={() => void send("/manual-review")}>Start manual review</button>
        <button className="secondary" disabled={working} onClick={() => void send("/retry")}>Retry extraction</button>
      </div>}
    </section>}
    {extraction?.suggestion && <section className="surface card suggestion-card">
      <div className="section-title"><h2>Extracted suggestion</h2>
        {editable && <button type="button" className="secondary small" disabled={working}
          onClick={() => setDraft((previous) => applySuggestion(previous, extraction.suggestion!))}>Apply suggested fields</button>}
      </div>
      <dl className="suggestion-values">
        <div><dt>Supplier name</dt><dd>{extraction.suggestion.supplierName ?? "—"}</dd></div>
        <div><dt>Invoice number</dt><dd>{extraction.suggestion.invoiceNumber ?? "—"}</dd></div>
        <div><dt>Gross amount</dt><dd>{[extraction.suggestion.currency, extraction.suggestion.grossAmount].filter((value) => value !== null).join(" ") || "—"}</dd></div>
      </dl>
      {uncertain.size > 0 && <p className="muted">Check {Array.from(uncertain, fieldName).join(", ")}.</p>}
      {editable && extraction.supplierSuggestions.length > 0 && <div className="suggested-suppliers">
        <span className="muted">Matching suppliers</span>
        {extraction.supplierSuggestions.map((supplier) => <button key={supplier.id} type="button" className="secondary small"
          onClick={() => { change("supplierId", supplier.id); setSelectedSupplierName(supplier.name); }}>{supplier.name}</button>)}
      </div>}
    </section>}
    <section className="surface card">
      <div className="section-title"><h2>Invoice details</h2>
        {editable && <span className="muted">{dirty ? "Unsaved changes" : "Version " + invoice.version}</span>}
      </div>
      <form onSubmit={(event) => { event.preventDefault(); if (editable) void send("", draft); }}>
        <fieldset disabled={!editable || working}>
          <legend className="sr-only">Invoice fields</legend>
          <div className="form-grid">
            {editable ? <div className="span-two">
              <SupplierPicker id="supplier" label="Supplier" value={draft.supplierId ?? ""} selectedName={selectedSupplierName}
                onChange={(value) => change("supplierId", value || null)} />
              {inlineError("/supplierId")}
            </div> : <label className="span-two">Supplier<input value={invoice.supplierName ?? ""} readOnly /></label>}
            {textFields.map(([key, label]) => <label key={key}>{label} {indication("/" + key)}
              <input type={key === "invoiceDate" || key === "dueDate" ? "date" : "text"}
                inputMode={key.endsWith("Amount") ? "decimal" : undefined} value={draft[key] ?? ""}
                aria-invalid={!dirty && Boolean(check("/" + key))}
                onChange={(event) => change(key, event.target.value || null)} />
              {inlineError("/" + key)}
            </label>)}
            <label>Currency {indication("/currency")}<select value={draft.currency ?? ""} onChange={(event) => change("currency", event.target.value || null)}>
              <option value="">Select currency</option><option>ILS</option><option>USD</option><option>EUR</option>
            </select>{inlineError("/currency")}</label>
          </div>
          <div className="section-title line-title"><h3>Line items</h3>
            {editable && <button type="button" className="secondary small" disabled={draft.lines.length >= 500}
              onClick={() => change("lines", [...draft.lines, { description: null, quantity: null, unitPrice: null, discountAmount: null, netAmount: null, taxAmount: null }])}>
              Add line
            </button>}
          </div>
          {draft.lines.length === 0 && <p className="muted">No line items entered.</p>}
          {draft.lines.map((line, index) => <section className="line-item" key={index}>
            <div className="section-title"><h4>Line {index + 1}</h4>
              {editable && <button type="button" className="text-button" aria-label={`Remove line ${index + 1}`}
                onClick={() => change("lines", draft.lines.filter((_, row) => row !== index))}>Remove</button>}
            </div>
            <div className="form-grid">{lineFields.map(([key, label]) => <label key={key}>{label} {indication(`/lines/${index}/${key}`)}
              <input value={line[key] ?? ""} inputMode={key === "description" ? undefined : "decimal"}
                aria-label={`Line ${index + 1} ${label.toLowerCase()}`}
                onChange={(event) => change("lines", draft.lines.map((existing, row) => row === index ? { ...existing, [key]: event.target.value || null } : existing))} />
              {inlineError(`/lines/${index}/${key}`)}
            </label>)}</div>
          </section>)}
          {draft.lines.length > 0 && <div className="form-grid">
            <label className="check-label span-two"><input type="checkbox" checked={draft.reconcileLineTotals}
              onChange={(event) => change("reconcileLineTotals", event.target.checked)} />Reconcile line amounts with invoice totals</label>
            {!draft.reconcileLineTotals && <label className="span-two">Reconciliation comment
              <textarea value={draft.reconciliationComment ?? ""} maxLength={1000}
                onChange={(event) => change("reconciliationComment", event.target.value || null)} />
              {inlineError("/reconciliationComment")}</label>}
          </div>}
        </fieldset>
        {editable && <div className="actions form-footer">
          <button type="submit" disabled={!dirty || working}>Save changes</button>
          <button type="button" className="secondary" disabled={dirty || working} onClick={() => void send("/submit")}>Submit for approval</button>
        </div>}
      </form>
    </section>
    {invoice.validationIssues.length > 0 && invoice.status === "NeedsReview" && <section className="surface card">
      <h2>Validation</h2>
      <ul className="validation-list">{invoice.validationIssues.map((issue, index) => <li key={index} className={issue.severity}>
        <strong>{issue.severity === "error" ? "Error" : "Warning"} · {fieldName(issue.path)}</strong>
        <span>{issue.message}</span>
      </li>)}</ul>
    </section>}
    {invoice.duplicateCandidates.length > 0 && <section className="surface card">
      <h2>Duplicate candidates</h2>
      {invoice.duplicateCandidates.map((candidate) => <div key={candidate.id} className="duplicate">
        <div className="section-title"><strong>{candidate.matchType === "Likely" ? "Likely duplicate" : "Same supplier and number"}</strong>
          <span className={candidate.blocksSubmission ? "field-error" : "muted"}>
            {candidate.status === "Distinct" ? "Marked distinct" : candidate.blocksSubmission ? "Blocks approval" : "Reference match"}
          </span></div>
        <a href={invoiceUrl(candidate.otherInvoiceId)}>View invoice {brief(candidate.otherInvoiceId)} →</a>
        {candidate.comment && <p>{candidate.comment}</p>}
        {editable && !dirty && candidate.matchType === "Likely" && candidate.status === "Unresolved" &&
          <CommentForm label="Reason these are distinct" button="Mark as distinct" working={working}
            submit={(comment) => void send(`/duplicates/${candidate.id}/resolve`, { decision: "Distinct", comment })} />}
      </div>)}
      {editable && dirty && <p className="muted">Save changes to refresh duplicate candidates.</p>}
    </section>}
    {approver && invoice.status === "PendingApproval" && <section className="surface card">
      <h2>Approval decision</h2>
      {canDecide ? <>
        <div className="actions"><button disabled={working} onClick={() => void send("/approve")}>Approve invoice</button></div>
        <form className="decision-form" onSubmit={(event) => {
          event.preventDefault();
          if (returnNote.trim()) void send("/return", { comment: returnNote.trim() });
        }}>
          <label>Return comment<textarea required maxLength={1000} value={returnNote} onChange={(event) => setReturnNote(event.target.value)} /></label>
          <button type="submit" className="secondary" disabled={working || !returnNote.trim()}>Return to operator</button>
        </form>
      </> : <p>The uploader needs a different approver.</p>}
    </section>}
    {invoice.approvalHistory.length > 0 && <section className="surface card">
      <h2>Approval history</h2>
      <ul className="timeline">{invoice.approvalHistory.map((entry, index) => <li key={index}>
        <strong>{entry.decision}</strong> <span className="muted">{displayTimestamp(entry.occurredAt)}</span>
        {entry.comment && <p>{entry.comment}</p>}
      </li>)}</ul>
    </section>}
  </div>;
}

function CommentForm({ label, button, working, submit, children }: {
  label: string; button: string; working: boolean; submit: (comment: string) => void; children?: ReactNode;
}) {
  const [comment, setComment] = useState("");
  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (comment.trim()) submit(comment.trim());
  }
  return <form className="decision-form" onSubmit={handleSubmit}>
    <label>{label}<textarea required maxLength={1000} value={comment} onChange={(event) => setComment(event.target.value)} /></label>
    {children}<button type="submit" className="secondary small" disabled={working || !comment.trim()}>{button}</button>
  </form>;
}
