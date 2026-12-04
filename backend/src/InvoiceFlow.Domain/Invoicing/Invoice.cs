using System.Text;

namespace InvoiceFlow.Domain.Invoicing;

public enum InvoiceStatus { Uploaded, Extracting, ExtractionFailed, NeedsReview, PendingApproval, Approved }

public sealed record InvoiceLine(string? Description, decimal? Quantity, decimal? UnitPrice,
    decimal? DiscountAmount, decimal? NetAmount, decimal? TaxAmount);

public sealed record InvoiceDraft(Guid? SupplierId, string? InvoiceNumber, DateOnly? InvoiceDate,
    DateOnly? DueDate, string? Currency, decimal? NetAmount, decimal? TaxAmount, decimal? GrossAmount,
    InvoiceLine[] Lines, bool ReconcileLineTotals, string? ReconciliationComment);

public sealed class Invoice
{
    private Invoice() { }

    public Invoice(Guid fileId, Guid actor, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        FileId = fileId;
        UploadedBy = actor;
        UploadedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid FileId { get; private set; }
    public Guid UploadedBy { get; private set; }
    public DateTimeOffset UploadedAt { get; private set; }
    public InvoiceStatus Status { get; private set; } = InvoiceStatus.Uploaded;
    public long Version { get; private set; } = 1;
    public long DuplicateRevision { get; private set; } = 1;
    public Guid? SupplierId { get; private set; }
    public string? ApprovedSupplierName { get; private set; }
    public string? InvoiceNumber { get; private set; }
    public string? NormalizedInvoiceNumber { get; private set; }
    public DateOnly? InvoiceDate { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public string? Currency { get; private set; }
    public decimal? NetAmount { get; private set; }
    public decimal? TaxAmount { get; private set; }
    public decimal? GrossAmount { get; private set; }
    public InvoiceLine[] Lines { get; private set; } = [];
    public bool ReconcileLineTotals { get; private set; }
    public string? ReconciliationComment { get; private set; }

    public InvoiceDraft Draft() => new(SupplierId, InvoiceNumber, InvoiceDate, DueDate, Currency,
        NetAmount, TaxAmount, GrossAmount, Lines, ReconcileLineTotals, ReconciliationComment);

    public void Edit(InvoiceDraft draft)
    {
        var normalized = draft.InvoiceNumber?.Normalize(NormalizationForm.FormC).Trim().ToUpperInvariant();
        if ((SupplierId, NormalizedInvoiceNumber, InvoiceDate, Currency, GrossAmount)
            != (draft.SupplierId, normalized, draft.InvoiceDate, draft.Currency, draft.GrossAmount))
        {
            DuplicateRevision++;
        }

        SupplierId = draft.SupplierId;
        InvoiceNumber = draft.InvoiceNumber;
        NormalizedInvoiceNumber = normalized;
        InvoiceDate = draft.InvoiceDate;
        DueDate = draft.DueDate;
        Currency = draft.Currency;
        NetAmount = draft.NetAmount;
        TaxAmount = draft.TaxAmount;
        GrossAmount = draft.GrossAmount;
        Lines = draft.Lines;
        ReconcileLineTotals = draft.ReconcileLineTotals;
        ReconciliationComment = draft.ReconciliationComment;
        Version++;
    }

    public void RecordDuplicateDecision() => Version++;

    public void StartExtraction() => TransitionExtraction(InvoiceStatus.Uploaded, InvoiceStatus.Extracting);

    public void RetryExtraction() => TransitionExtraction(InvoiceStatus.ExtractionFailed, InvoiceStatus.Uploaded);

    public void BeginManualReview() => TransitionExtraction(InvoiceStatus.ExtractionFailed, InvoiceStatus.NeedsReview);

    public void FinishExtraction(bool succeeded) =>
        TransitionExtraction(InvoiceStatus.Extracting, succeeded ? InvoiceStatus.NeedsReview : InvoiceStatus.ExtractionFailed);

    private void TransitionExtraction(InvoiceStatus expected, InvoiceStatus next)
    {
        if (Status != expected)
            throw new InvalidOperationException("Invalid extraction state transition.");
        Status = next;
        Version++;
    }

    public void Submit()
    {
        Status = InvoiceStatus.PendingApproval;
        Version++;
    }

    public void Return()
    {
        Status = InvoiceStatus.NeedsReview;
        Version++;
    }

    public void Approve(string supplierName)
    {
        ApprovedSupplierName = supplierName;
        Status = InvoiceStatus.Approved;
        Version++;
    }
}
