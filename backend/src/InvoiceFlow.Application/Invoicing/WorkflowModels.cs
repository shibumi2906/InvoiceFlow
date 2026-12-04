using InvoiceFlow.Domain.Invoicing;
using InvoiceFlow.Application.Extraction;

namespace InvoiceFlow.Application.Invoicing;

public sealed class Supplier
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? Country { get; set; }
    public string? TaxId { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public long Version { get; set; } = 1;
}

public sealed record DocumentFile(Guid Id, string Name, string ContentType, long SizeBytes, string Sha256);
public sealed record ApprovalDecision(Guid Id, Guid InvoiceId, string Decision, Guid ActorId,
    string? Comment, DateTimeOffset OccurredAt);
public sealed record AuditEvent(Guid Id, DateTimeOffset OccurredAt, Guid? ActorId, string ActorType,
    string Action, string EntityType, Guid EntityId, string Changes);
public sealed record DuplicateResolution(Guid Id, Guid FirstInvoiceId, Guid SecondInvoiceId,
    long FirstRevision, long SecondRevision, string Comment);
public sealed record DuplicateMatch(Guid Id, Guid OtherInvoiceId, string MatchType,
    string Status, string? Comment, bool BlocksSubmission);
public sealed record InvoiceRecord(Invoice Invoice, string? SupplierName, DocumentFile File);
public sealed record InvoiceView(InvoiceRecord Record, IReadOnlyList<ValidationIssue> ValidationIssues,
    IReadOnlyList<DuplicateMatch> DuplicateCandidates, IReadOnlyList<ApprovalDecision> ApprovalHistory,
    ExtractionDetails? LatestExtraction = null);
public sealed record PageRequest(int Page, int PageSize)
{
    public int Offset => (Page - 1) * PageSize;
}
public sealed record Page<T>(IReadOnlyList<T> Items, int PageNumber, int PageSize, int TotalCount);
public sealed record InvoiceFilter(InvoiceStatus? Status, Guid? SupplierId, string? Number,
    DateOnly? InvoiceDateFrom, DateOnly? InvoiceDateTo);
public sealed record AuditFilter(DateTimeOffset? From, DateTimeOffset? To, Guid? ActorId,
    string? EntityType, Guid? EntityId);
public sealed record DashboardTotals(int Total, IReadOnlyDictionary<string, int> ByStatus,
    int WithBlockingIssues, int WithUnresolvedDuplicates);

public enum WorkflowFailure { Invalid, Forbidden, Missing, Conflict, Validation, TooLarge, Unsupported, Unavailable }
public sealed class WorkflowException(WorkflowFailure failure, string code, string message) : Exception(message)
{
    public WorkflowFailure Failure { get; } = failure;
    public string Code { get; } = code;
    public IReadOnlyDictionary<string, object?> Extensions { get; init; } = new Dictionary<string, object?>();
}

public interface IWorkflowTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

public interface IWorkflowStore
{
    Task<IWorkflowTransaction> LockAsync(CancellationToken cancellationToken);
    Task<IWorkflowTransaction> ReadSnapshotAsync(CancellationToken cancellationToken);
    Task SaveAsync(CancellationToken cancellationToken);
    Task<InvoiceRecord?> FindInvoiceAsync(Guid id, bool track, CancellationToken cancellationToken);
    Task<Guid?> FindInvoiceByHashAsync(string hash, CancellationToken cancellationToken);
    Task<Page<InvoiceRecord>> ListInvoicesAsync(InvoiceFilter filter, PageRequest page, CancellationToken cancellationToken);
    Task<Invoice[]> ListUploadedAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken);
    Task<IReadOnlyList<(Guid InvoiceId, Invoice Other)>> FindMatchesAsync(Guid[] ids, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, DuplicateResolution>> FindResolutionsAsync(Guid[] ids, CancellationToken cancellationToken);
    Task<IReadOnlyList<ApprovalDecision>> FindApprovalsAsync(Guid id, CancellationToken cancellationToken);
    Task<ExtractionDetails?> FindLatestExtractionAsync(Guid id, CancellationToken cancellationToken);
    Task<Supplier?> FindSupplierAsync(Guid id, bool track, CancellationToken cancellationToken);
    Task<Page<Supplier>> ListSuppliersAsync(string? search, PageRequest page, CancellationToken cancellationToken);
    Task<Page<AuditEvent>> ListAuditAsync(AuditFilter filter, PageRequest page, CancellationToken cancellationToken);
    void AddDocument(DocumentFile file, Invoice invoice);
    void EnqueueExtraction(Guid invoiceId);
    void AddApproval(ApprovalDecision decision);
    void AddResolution(DuplicateResolution resolution);
    void AddSupplier(Supplier supplier);
    void AddAudit(AuditEvent audit);
}

public interface IStagedDocument : IAsyncDisposable
{
    DocumentFile File { get; }
    void Publish();
}

public interface IDocumentStorage
{
    Task<IStagedDocument> StageAsync(Stream source, string name, CancellationToken cancellationToken);
    Stream Open(DocumentFile file);
}
