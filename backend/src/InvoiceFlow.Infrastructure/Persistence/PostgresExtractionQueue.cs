using System.Text.Json;
using InvoiceFlow.Application.Extraction;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Invoicing;
using Microsoft.EntityFrameworkCore;

namespace InvoiceFlow.Infrastructure.Persistence;

public sealed class PostgresExtractionQueue(InvoiceFlowDbContext db, IWorkflowStore workflow, TimeProvider clock)
    : IExtractionQueue
{
    public async Task<ExtractionLease?> ClaimAsync(CancellationToken ct)
    {
        await using var transaction = await workflow.LockAsync(ct);
        var jobs = await db.ExtractionJobs.FromSqlRaw(
            """
            SELECT * FROM extraction_jobs
            WHERE (state = 'Queued' AND available_at <= clock_timestamp())
               OR (state = 'Running' AND lease_until <= clock_timestamp() AND
                   (attempt_count = 3 OR lease_until +
                       CASE WHEN attempt_count = 1 THEN interval '10 seconds' ELSE interval '30 seconds' END
                       <= clock_timestamp()))
            ORDER BY CASE WHEN state = 'Queued' THEN available_at ELSE lease_until END, id
            LIMIT 1 FOR UPDATE SKIP LOCKED
            """).AsNoTracking().ToListAsync(ct);
        var job = jobs.SingleOrDefault();
        if (job is null)
            return null;

        var record = await workflow.FindInvoiceAsync(job.InvoiceId, true, ct)
            ?? throw new InvalidOperationException("Extraction job has no invoice.");
        var invoice = record.Invoice;
        if (job.AttemptCount >= 3)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE extraction_jobs SET state = 'Failed', lease_until = NULL,
                    failure_code = 'lease_expired', finished_at = clock_timestamp()
                WHERE id = {job.Id}
                """, ct);
            Finish(invoice, job.Id, job.AttemptCount, false, "lease_expired");
            await transaction.CommitAsync(ct);
            return null;
        }

        if (invoice.Status == InvoiceStatus.Uploaded)
        {
            invoice.StartExtraction();
            Audit(invoice.Id, "ExtractionStarted", new { jobId = job.Id, before = "Uploaded", after = "Extracting" });
        }

        var token = Guid.NewGuid();
        var attempt = job.AttemptCount + 1;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE extraction_jobs
            SET state = 'Running', attempt_count = {attempt}, attempt_token = {token},
                lease_until = clock_timestamp() + interval '120 seconds', failure_code = NULL
            WHERE id = {job.Id}
            """, ct);
        await transaction.CommitAsync(ct);
        return new(job.Id, invoice.Id, token, attempt, record.File);
    }

    public async Task<bool> CompleteAsync(ExtractionLease lease, ExtractionOutcome outcome, CancellationToken ct)
    {
        await using var transaction = await workflow.LockAsync(ct);
        var record = await workflow.FindInvoiceAsync(lease.InvoiceId, true, ct);
        if (record?.Invoice.Status != InvoiceStatus.Extracting)
            return false;

        var failure = outcome.Failure;
        var retry = failure?.Retryable == true && lease.AttemptCount < 3;
        var state = retry ? "Queued" : failure is null ? "Succeeded" : "Failed";
        var delay = retry ? RetryDelay(lease.AttemptCount, failure!.RetryAfter) : 0;

        if (!retry)
        {
            if (outcome.Result is { } result)
                db.ExtractionResults.Add(result);
            Finish(record.Invoice, lease.JobId, lease.AttemptCount, failure is null, failure?.Code);
            await workflow.SaveAsync(ct);
        }

        // Validate the lease at the last write, after the result and invoice changes are ready to commit.
        var affected = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE extraction_jobs
            SET state = {state}, lease_until = NULL, failure_code = {failure?.Code},
                attempt_token = CASE WHEN {retry} THEN NULL ELSE attempt_token END,
                available_at = CASE WHEN {retry} THEN clock_timestamp() + {delay} * interval '1 second' ELSE available_at END,
                finished_at = CASE WHEN {retry} THEN NULL ELSE clock_timestamp() END
            WHERE id = {lease.JobId} AND invoice_id = {lease.InvoiceId} AND state = 'Running'
                AND attempt_token = {lease.AttemptToken} AND attempt_count = {lease.AttemptCount}
                AND lease_until > clock_timestamp()
            """, ct);
        if (affected != 1)
            return false;

        await transaction.CommitAsync(ct);
        return true;
    }

    private static int RetryDelay(int attempt, TimeSpan? retryAfter) =>
        (int)Math.Ceiling(Math.Clamp(retryAfter?.TotalSeconds ?? 0, attempt == 1 ? 10 : 30, 120));

    private void Finish(Invoice invoice, Guid jobId, int attemptCount, bool succeeded, string? failureCode)
    {
        invoice.FinishExtraction(succeeded);
        Audit(invoice.Id, succeeded ? "ExtractionCompleted" : "ExtractionFailed",
            new { jobId, attemptCount, failureCode, before = "Extracting", after = invoice.Status.ToString() });
    }

    private void Audit(Guid id, string action, object changes) =>
        workflow.AddAudit(new(Guid.NewGuid(), clock.GetUtcNow(), null, "Service", action, "Invoice", id,
            JsonSerializer.Serialize(changes)));
}
