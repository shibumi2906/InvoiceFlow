using InvoiceFlow.Application.Exports;
using Microsoft.EntityFrameworkCore;

namespace InvoiceFlow.Infrastructure.Persistence;

public sealed class PostgresExportStore(InvoiceFlowDbContext db) : IExportStore
{
    public async Task<IReadOnlyList<ExportInvoice>> ReadInvoicesAsync(Guid[] ids, CancellationToken ct) =>
        await db.Invoices.AsNoTracking().Where(invoice => ids.Contains(invoice.Id))
            .OrderBy(invoice => invoice.InvoiceDate).ThenBy(invoice => invoice.Id)
            .Select(invoice => new ExportInvoice(invoice.Id, invoice.Status, invoice.ApprovedSupplierName, invoice.InvoiceNumber,
                invoice.InvoiceDate, invoice.DueDate, invoice.Currency, invoice.NetAmount, invoice.TaxAmount, invoice.GrossAmount))
            .ToListAsync(ct);

    public void AddBatch(ExportBatch batch, IEnumerable<Guid> invoiceIds)
    {
        db.ExportBatches.Add(batch);
        db.ExportBatchInvoices.AddRange(invoiceIds.Select(id => new ExportBatchInvoice(batch.Id, id)));
    }
}
