using System.Text.Json;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Invoicing;

namespace InvoiceFlow.Application.Exports;

public enum ExportFormat { Csv, Xlsx }

public sealed record ExportBatch(Guid Id, Guid ActorId, DateTimeOffset OccurredAt, string Format, int RowCount);
public sealed record ExportBatchInvoice(Guid BatchId, Guid InvoiceId);
public sealed record ExportRow(string SupplierName, string InvoiceNumber, DateOnly InvoiceDate, DateOnly? DueDate,
    string Currency, decimal NetAmount, decimal TaxAmount, decimal GrossAmount);
public sealed record ExportInvoice(Guid Id, InvoiceStatus Status, string? ApprovedSupplierName, string? InvoiceNumber,
    DateOnly? InvoiceDate, DateOnly? DueDate, string? Currency, decimal? NetAmount, decimal? TaxAmount, decimal? GrossAmount);
public sealed record ExportFile(Guid BatchId, string FileName, string ContentType, byte[] Bytes);

public interface IExportStore
{
    Task<IReadOnlyList<ExportInvoice>> ReadInvoicesAsync(Guid[] ids, CancellationToken ct);
    void AddBatch(ExportBatch batch, IEnumerable<Guid> invoiceIds);
}

public interface IExportWriter
{
    byte[] Write(ExportFormat format, IReadOnlyList<ExportRow> rows);
}

public sealed class InvoiceExports(IExportStore exports, IWorkflowStore workflow, IExportWriter writer, TimeProvider clock)
{
    public async Task<ExportFile> CreateAsync(ExportFormat format, Guid[] ids, Guid actor, CancellationToken ct)
    {
        await using var transaction = await workflow.ReadSnapshotAsync(ct);
        var invoices = await exports.ReadInvoicesAsync(ids, ct);
        if (invoices.Count != ids.Length)
            throw new WorkflowException(WorkflowFailure.Missing, "not_found", "One or more invoices could not be found.");
        if (invoices.Any(invoice => invoice.Status != InvoiceStatus.Approved))
            throw new WorkflowException(WorkflowFailure.Conflict, "invoice_not_approved", "Every selected invoice must be approved.");

        var rows = invoices.Select(invoice => new ExportRow(invoice.ApprovedSupplierName!, invoice.InvoiceNumber!,
            invoice.InvoiceDate!.Value, invoice.DueDate, invoice.Currency!, invoice.NetAmount!.Value,
            invoice.TaxAmount!.Value, invoice.GrossAmount!.Value)).ToArray();
        ct.ThrowIfCancellationRequested();
        var bytes = writer.Write(format, rows);
        ct.ThrowIfCancellationRequested();

        var extension = format == ExportFormat.Csv ? "csv" : "xlsx";
        var occurredAt = clock.GetUtcNow();
        var batch = new ExportBatch(Guid.NewGuid(), actor, occurredAt, extension, rows.Length);
        exports.AddBatch(batch, invoices.Select(invoice => invoice.Id));
        workflow.AddAudit(new(Guid.NewGuid(), occurredAt, actor, "User", "InvoicesExported", "ExportBatch", batch.Id,
            JsonSerializer.Serialize(new { format = extension, rowCount = rows.Length, invoiceIds = ids })));
        await transaction.CommitAsync(ct);

        var mime = format == ExportFormat.Csv ? "text/csv; charset=utf-8"
            : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        return new(batch.Id, $"invoices-{batch.Id:N}.{extension}", mime, bytes);
    }
}
