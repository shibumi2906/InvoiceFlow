import { useState } from "react";
import { query } from "./api";
import { StatusPill, Heading, Alert, addDays, utcDay, useResource } from "./ui";
import { statuses } from "./types";
import type { DashboardTotals } from "./types";

export function Dashboard({ canUpload }: { canUpload: boolean }) {
  const [from, setFrom] = useState(() => addDays(utcDay(), -29));
  const [through, setThrough] = useState(utcDay);
  const [period, setPeriod] = useState({ from, through });
  const data = useResource<DashboardTotals>(query("/api/dashboard", {
    uploadedFrom: period.from, uploadedTo: addDays(period.through, 1),
  }));
  const totals = data.value;
  const metric = (label: string, count: number | undefined, href: string, color: string) =>
    <a href={href} className="metric" style={{ "--metric-color": color } as React.CSSProperties}>
      <span className="metric-label"><span className="metric-dot" />{label}</span>
      <strong>{count?.toLocaleString("en") ?? "–"}</strong>
      <span className="metric-arrow" aria-hidden="true">↗</span>
    </a>;

  return <>
    <Heading title="Overview">{canUpload && <a className="button primary" href="#/upload">＋ Upload invoice</a>}</Heading>
    <form className="surface filter-bar" onSubmit={(event) => {
      event.preventDefault();
      setPeriod({ from, through });
    }}>
      <div className="filter-caption">Upload period <small>UTC dates</small></div>
      <label>From <input type="date" value={from} max={through || undefined} onChange={(event) => setFrom(event.target.value)} required /></label>
      <label>Through <input type="date" value={through} min={from || undefined} onChange={(event) => setThrough(event.target.value)} required /></label>
      <button className="secondary" type="submit">Apply period</button>
    </form>
    <Alert error={data.error} retry={data.reload} />
    <div className="metrics">
      {metric("Invoices received", totals?.total, "#/invoices", "#546870")}
      {metric("Needs review", totals?.byStatus.NeedsReview, "#/invoices?status=NeedsReview", "#c07b30")}
      {metric("Pending approval", totals?.byStatus.PendingApproval, "#/invoices?status=PendingApproval", "#6466a4")}
      {metric("Approved", totals?.byStatus.Approved, "#/invoices?status=Approved", "#25745f")}
    </div>
    <div className="dashboard-grid">
      <section className="surface dashboard-card">
        <h2>Invoice status</h2>
        {!totals && !data.error ? <p role="status">Loading totals…</p> : null}
        {totals && <div className="status-chart">
          {statuses.map((status) => {
            const value = totals.byStatus[status];
            return <a key={status} href={`#/invoices?status=${status}`} className="chart-row">
              <StatusPill status={status} />
              <span className={`chart-track status-${status}`} aria-hidden="true">
                <span style={{ width: `${totals.total === 0 ? 0 : value * 100 / totals.total}%` }} />
              </span>
              <strong>{value.toLocaleString("en")}</strong>
            </a>;
          })}
        </div>}
      </section>
      <section className="surface dashboard-card">
        <h2>Needs attention</h2>
        <dl className="attention">
          <div><dt><a href="#/invoices?status=ExtractionFailed">Extraction failures</a></dt><dd>{totals?.byStatus.ExtractionFailed ?? "–"}</dd></div>
          <div><dt>Invoices with validation errors</dt><dd>{totals?.withBlockingIssues ?? "–"}</dd></div>
          <div><dt>Invoices with unresolved duplicates</dt><dd>{totals?.withUnresolvedDuplicates ?? "–"}</dd></div>
        </dl>
      </section>
    </div>
  </>;
}
