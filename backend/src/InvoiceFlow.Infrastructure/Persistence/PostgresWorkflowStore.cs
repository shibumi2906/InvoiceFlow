using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Application.Extraction;
using InvoiceFlow.Domain.Invoicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using System.Text.Json;
using System.Data;

namespace InvoiceFlow.Infrastructure.Persistence;

public sealed class PostgresWorkflowStore(InvoiceFlowDbContext db) : IWorkflowStore
{
    internal const string OrganizationLock = "SELECT id FROM organization_settings WHERE id = 1 FOR UPDATE";

    public async Task<IWorkflowTransaction> ReadSnapshotAsync(CancellationToken ct) =>
        new WorkflowTransaction(this, await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct));

    public async Task<IWorkflowTransaction> LockAsync(CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlRawAsync(OrganizationLock, ct);
            return new WorkflowTransaction(this, transaction);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    public async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: InvoiceWorkflowModel.BusinessKey })
        {
            throw new WorkflowException(WorkflowFailure.Conflict, "duplicate_invoice",
                "An invoice with this supplier and number is already submitted or approved.");
        }
    }

    public Task<InvoiceRecord?> FindInvoiceAsync(Guid id, bool track, CancellationToken ct) =>
        (track ? Records(db.Invoices.Where(x => x.Id == id)).AsTracking()
            : Records(db.Invoices.Where(x => x.Id == id)).AsNoTracking()).SingleOrDefaultAsync(ct);

    public Task<Guid?> FindInvoiceByHashAsync(string hash, CancellationToken ct) =>
        (from file in db.DocumentFiles
         join invoice in db.Invoices on file.Id equals invoice.FileId
         where file.Sha256 == hash
         select (Guid?)invoice.Id).SingleOrDefaultAsync(ct);

    public async Task<Page<InvoiceRecord>> ListInvoicesAsync(InvoiceFilter filter, PageRequest page, CancellationToken ct)
    {
        var query = db.Invoices.AsNoTracking();
        if (filter.Status is { } status)
            query = query.Where(x => x.Status == status);
        if (filter.SupplierId is { } supplierId)
            query = query.Where(x => x.SupplierId == supplierId);
        if (filter.Number is { } number)
            query = query.Where(x => EF.Functions.ILike(x.InvoiceNumber!, Pattern(number), "\\"));
        if (filter.InvoiceDateFrom is { } from)
            query = query.Where(x => x.InvoiceDate >= from);
        if (filter.InvoiceDateTo is { } to)
            query = query.Where(x => x.InvoiceDate < to);

        var total = await query.CountAsync(ct);
        var items = await Records(query, page).AsNoTracking().ToListAsync(ct);
        return new(items, page.Page, page.PageSize, total);
    }

    public async Task<Invoice[]> ListUploadedAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var query = db.Invoices.AsNoTracking();
        if (from is { } lower)
            query = query.Where(invoice => invoice.UploadedAt >= lower);
        if (to is { } upper)
            query = query.Where(invoice => invoice.UploadedAt < upper);
        return await query.ToArrayAsync(ct);
    }

    public async Task<IReadOnlyList<(Guid InvoiceId, Invoice Other)>> FindMatchesAsync(Guid[] ids, CancellationToken ct)
    {
        var rows = await (from invoice in db.Invoices.AsNoTracking()
                          from other in db.Invoices.AsNoTracking()
                          where ids.Contains(invoice.Id) && invoice.Id != other.Id
                          where (invoice.SupplierId != null && invoice.NormalizedInvoiceNumber != null
                              && invoice.SupplierId == other.SupplierId && invoice.NormalizedInvoiceNumber == other.NormalizedInvoiceNumber)
                              || (invoice.InvoiceDate != null && invoice.Currency != null && invoice.GrossAmount != null
                              && invoice.InvoiceDate == other.InvoiceDate && invoice.Currency == other.Currency
                              && invoice.GrossAmount == other.GrossAmount)
                          select new { invoice.Id, Other = other }).ToListAsync(ct);
        return rows.Select(row => (row.Id, row.Other)).ToArray();
    }

    public async Task<IReadOnlyDictionary<Guid, DuplicateResolution>> FindResolutionsAsync(Guid[] ids, CancellationToken ct) =>
        ids.Length == 0 ? new Dictionary<Guid, DuplicateResolution>()
            : await db.DuplicateResolutions.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);

    public async Task<IReadOnlyList<ApprovalDecision>> FindApprovalsAsync(Guid id, CancellationToken ct) =>
        await db.ApprovalDecisions.AsNoTracking().Where(x => x.InvoiceId == id)
            .OrderBy(x => x.OccurredAt).ThenBy(x => x.Id).ToListAsync(ct);

    public async Task<ExtractionDetails?> FindLatestExtractionAsync(Guid id, CancellationToken ct)
    {
        var latest = await (from job in db.ExtractionJobs.AsNoTracking()
                            join result in db.ExtractionResults on job.Id equals result.JobId into results
                            from result in results.DefaultIfEmpty()
                            where job.InvoiceId == id
                            orderby job.CreatedAt descending, job.Id descending
                            select new { job.AttemptCount, job.FailureCode, job.FinishedAt, result.SuggestionJson })
            .FirstOrDefaultAsync(ct);
        if (latest is null)
            return null;
        if (latest.SuggestionJson is null)
            return new(latest.AttemptCount, latest.FailureCode, latest.FinishedAt, null, []);

        var suggestion = JsonSerializer.Deserialize<JsonElement>(latest.SuggestionJson);
        var name = suggestion.GetProperty("supplierName").GetString()?.Trim();
        var taxId = suggestion.GetProperty("supplierTaxId").GetString()?.Trim();
        var suppliers = await SupplierSuggestionsAsync(name, taxId, ct);
        return new(latest.AttemptCount, latest.FailureCode, latest.FinishedAt, suggestion, suppliers);
    }

    private async Task<IReadOnlyList<SupplierSuggestion>> SupplierSuggestionsAsync(string? name, string? taxId, CancellationToken ct)
    {
        var namePattern = string.IsNullOrEmpty(name) ? null : EscapePattern(name);
        var taxPattern = string.IsNullOrEmpty(taxId) ? null : EscapePattern(taxId);
        if (namePattern is null && taxPattern is null)
            return [];

        var query = from supplier in db.Suppliers.AsNoTracking()
                    let taxMatch = taxPattern != null && supplier.TaxId != null
                        && EF.Functions.ILike(supplier.TaxId, taxPattern, "\\")
                    let nameMatch = namePattern != null && EF.Functions.ILike(supplier.Name, namePattern, "\\")
                    where taxMatch || nameMatch
                    orderby taxMatch descending, supplier.Name, supplier.Id
                    select new SupplierSuggestion(supplier.Id, supplier.Name, taxMatch ? "TaxId" : "Name");
        return await query.Take(5).ToListAsync(ct);
    }

    public Task<Supplier?> FindSupplierAsync(Guid id, bool track, CancellationToken ct) =>
        (track ? db.Suppliers : db.Suppliers.AsNoTracking()).SingleOrDefaultAsync(x => x.Id == id, ct);

    public async Task<Page<Supplier>> ListSuppliersAsync(string? search, PageRequest page, CancellationToken ct)
    {
        var query = db.Suppliers.AsNoTracking();
        if (search is not null)
        {
            var pattern = Pattern(search);
            query = query.Where(x => EF.Functions.ILike(x.Name, pattern, "\\")
                || EF.Functions.ILike(x.TaxId!, pattern, "\\"));
        }

        return await PaginateAsync(query, query.OrderBy(x => x.Name).ThenBy(x => x.Id), page, ct);
    }

    public async Task<Page<AuditEvent>> ListAuditAsync(AuditFilter filter, PageRequest page, CancellationToken ct)
    {
        var query = db.AuditEvents.AsNoTracking();
        if (filter.From is { } from)
            query = query.Where(x => x.OccurredAt >= from);
        if (filter.To is { } to)
            query = query.Where(x => x.OccurredAt < to);
        if (filter.ActorId is { } actor)
            query = query.Where(x => x.ActorId == actor);
        if (filter.EntityType is { } type)
            query = query.Where(x => x.EntityType == type);
        if (filter.EntityId is { } entityId)
            query = query.Where(x => x.EntityId == entityId);

        return await PaginateAsync(query, query.OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Id), page, ct);
    }

    public void AddDocument(DocumentFile file, Invoice invoice)
    {
        db.DocumentFiles.Add(file);
        db.Invoices.Add(invoice);
    }

    public void EnqueueExtraction(Guid invoiceId) => db.ExtractionJobs.Add(new(Guid.NewGuid(), invoiceId));

    public void AddApproval(ApprovalDecision decision) => db.ApprovalDecisions.Add(decision);
    public void AddResolution(DuplicateResolution resolution) => db.DuplicateResolutions.Add(resolution);
    public void AddSupplier(Supplier supplier) => db.Suppliers.Add(supplier);
    public void AddAudit(AuditEvent audit) => db.AuditEvents.Add(audit);

    private IQueryable<InvoiceRecord> Records(IQueryable<Invoice> invoices, PageRequest? page = null)
    {
        var rows = from invoice in invoices
                   join file in db.DocumentFiles on invoice.FileId equals file.Id
                   join supplier in db.Suppliers on invoice.SupplierId equals (Guid?)supplier.Id into suppliers
                   from supplier in suppliers.DefaultIfEmpty()
                   select new { Invoice = invoice, SupplierName = invoice.ApprovedSupplierName ?? supplier.Name, File = file };

        if (page is not null)
            rows = rows.OrderByDescending(row => row.Invoice.UploadedAt).ThenByDescending(row => row.Invoice.Id)
                .Skip(page.Offset).Take(page.PageSize);

        return rows.Select(row => new InvoiceRecord(row.Invoice, row.SupplierName, row.File));
    }

    private static string Pattern(string value) => "%" + EscapePattern(value) + "%";

    private static string EscapePattern(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static async Task<Page<T>> PaginateAsync<T>(IQueryable<T> query, IOrderedQueryable<T> order,
        PageRequest page, CancellationToken ct) =>
        new(await order.Skip(page.Offset).Take(page.PageSize).ToListAsync(ct), page.Page, page.PageSize,
            await query.CountAsync(ct));

    private sealed class WorkflowTransaction(PostgresWorkflowStore store, IDbContextTransaction transaction)
        : IWorkflowTransaction
    {
        public async Task CommitAsync(CancellationToken ct)
        {
            await store.SaveAsync(ct);
            await transaction.CommitAsync(ct);
        }

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
