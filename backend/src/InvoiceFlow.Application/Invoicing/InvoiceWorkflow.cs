using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceFlow.Application.Extraction;
using InvoiceFlow.Domain.Invoicing;

namespace InvoiceFlow.Application.Invoicing;

public enum InvoiceAction { Submit, Approve, Return, Resolve }

public sealed class InvoiceWorkflow(IWorkflowStore store, IDocumentStorage documents, TimeProvider clock)
{
    private static readonly JsonSerializerOptions AuditJson = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.WriteAsString
    };

    public async Task<InvoiceView> UploadAsync(IStagedDocument staged, Guid actor, CancellationToken ct)
    {
        await using var transaction = await store.LockAsync(ct);
        if (await store.FindInvoiceByHashAsync(staged.File.Sha256, ct) is { } existingId)
            throw Conflict("duplicate_file", "This file was already uploaded.", "existingInvoiceId", existingId);

        var invoice = new Invoice(staged.File.Id, actor, clock.GetUtcNow());
        store.AddDocument(staged.File, invoice);
        store.EnqueueExtraction(invoice.Id);
        Audit(actor, "InvoiceUploaded", "Invoice", invoice.Id, new { status = invoice.Status.ToString() });
        await store.SaveAsync(ct);
        staged.Publish();
        // If the commit outcome is unknown, cleanup checks the database before deleting the file.
        await transaction.CommitAsync(ct);
        return View(new InvoiceRecord(invoice, null, staged.File), []) with { LatestExtraction = QueuedExtraction() };
    }

    public async Task<InvoiceView> GetAsync(Guid id, CancellationToken ct)
    {
        var record = await GetRecordAsync(id, false, ct);
        return await DetailAsync(record, ct);
    }

    public async Task<(DocumentFile File, Stream Content)> OpenAsync(Guid id, CancellationToken ct)
    {
        var record = await GetRecordAsync(id, false, ct);
        return (record.File, documents.Open(record.File));
    }

    public async Task<InvoiceView> RecoverExtractionAsync(Guid id, long version, Guid actor, bool retry,
        CancellationToken ct)
    {
        await using var transaction = await store.LockAsync(ct);
        var record = await GetRecordAsync(id, true, ct);
        var invoice = record.Invoice;
        CheckVersion(version, invoice.Version);
        RequireState(invoice, InvoiceStatus.ExtractionFailed);
        if (retry)
        {
            invoice.RetryExtraction();
            store.EnqueueExtraction(id);
        }
        else
        {
            invoice.BeginManualReview();
        }

        Audit(actor, retry ? "ExtractionRetried" : "ManualReviewStarted", "Invoice", id, new
        {
            before = new { status = "ExtractionFailed" },
            after = new { status = invoice.Status.ToString() }
        });
        var view = await DetailAsync(record, ct);
        await transaction.CommitAsync(ct);
        return retry ? view with { LatestExtraction = QueuedExtraction() } : view;
    }

    public async Task<Page<InvoiceView>> ListAsync(InvoiceFilter filter, PageRequest page, CancellationToken ct)
    {
        var records = await store.ListInvoicesAsync(filter, page, ct);
        var matches = await CandidatesAsync(records.Items.Select(item => item.Invoice).ToArray(), ct);
        return new(records.Items.Select(item => View(item, matches[item.Invoice.Id])).ToArray(),
            records.PageNumber, records.PageSize, records.TotalCount);
    }

    public async Task<DashboardTotals> DashboardAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        if (from is null && to is null)
        {
            var today = new DateTimeOffset(clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
            from = today.AddDays(-29);
            to = today.AddDays(1);
        }

        await using var snapshot = await store.ReadSnapshotAsync(ct);
        var invoices = await store.ListUploadedAsync(from, to, ct);
        var counts = Enum.GetValues<InvoiceStatus>().ToDictionary(status => status.ToString(), _ => 0);
        var blocking = 0;
        var unresolved = 0;
        foreach (var batch in invoices.Chunk(100))
        {
            var candidates = await CandidatesAsync(batch, ct);
            foreach (var invoice in batch)
            {
                counts[invoice.Status.ToString()]++;
                if (InvoiceValidation.Check(invoice.Draft()).Any(issue => issue.Severity == "error"))
                    blocking++;
                if (candidates[invoice.Id].Any(candidate => candidate.Status == "Unresolved"))
                    unresolved++;
            }
        }
        return new(invoices.Length, counts, blocking, unresolved);
    }

    public async Task<InvoiceView> EditAsync(Guid id, long version, Func<InvoiceDraft, InvoiceDraft> edit,
        Guid actor, CancellationToken ct)
    {
        await using var transaction = await store.LockAsync(ct);
        var record = await GetRecordAsync(id, true, ct);
        var invoice = record.Invoice;
        CheckVersion(version, invoice.Version);
        RequireState(invoice, InvoiceStatus.NeedsReview);

        var before = invoice.Draft();
        var after = edit(before);
        var issues = InvoiceValidation.StorageIssues(after);
        var supplier = after.SupplierId is { } supplierId ? await store.FindSupplierAsync(supplierId, false, ct) : null;
        if (after.SupplierId is not null && supplier is null)
            issues.Add(new("/supplierId", "supplier_not_found", "Select an existing supplier."));

        RequireValid(issues);
        invoice.Edit(after);
        Audit(actor, "InvoiceEdited", "Invoice", id, new { before, after });
        await store.SaveAsync(ct);
        var result = await DetailAsync(record with { SupplierName = supplier?.Name }, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<InvoiceView> ChangeAsync(Guid id, long version, InvoiceAction action, Guid actor,
        string? comment, Guid? candidateId, CancellationToken ct)
    {
        await using var transaction = await store.LockAsync(ct);
        var record = await GetRecordAsync(id, true, ct);
        var invoice = record.Invoice;
        if ((action is InvoiceAction.Approve or InvoiceAction.Return) && invoice.UploadedBy == actor)
            throw new WorkflowException(WorkflowFailure.Forbidden, "self_approval_forbidden", "The uploader cannot approve or return this invoice.");

        CheckVersion(version, invoice.Version);
        RequireState(invoice, action is InvoiceAction.Approve or InvoiceAction.Return
            ? InvoiceStatus.PendingApproval : InvoiceStatus.NeedsReview);

        var before = invoice.Status.ToString();
        var approvals = (await store.FindApprovalsAsync(id, ct)).ToList();
        var candidates = (await CandidatesAsync([invoice], ct))[id];
        switch (action)
        {
            case InvoiceAction.Submit:
                CheckSubmission(invoice, candidates);
                invoice.Submit();
                break;
            case InvoiceAction.Approve:
                CheckSubmission(invoice, candidates);
                invoice.Approve(record.SupplierName!);
                AddApproval("Approved");
                break;
            case InvoiceAction.Return:
                invoice.Return();
                AddApproval("Returned");
                break;
            case InvoiceAction.Resolve:
                var candidate = candidates.SingleOrDefault(match => match.Id == candidateId);
                if (candidate is not { MatchType: "Likely", Status: "Unresolved" })
                    throw Conflict("duplicate_candidate_stale", "This likely duplicate is no longer unresolved.");

                var other = (await GetRecordAsync(candidate.OtherInvoiceId, false, ct)).Invoice;
                var (first, second) = Order(invoice, other);
                store.AddResolution(new(candidate.Id, first.Id, second.Id,
                    first.DuplicateRevision, second.DuplicateRevision, comment!));
                candidates = candidates.Select(match => match.Id == candidate.Id
                    ? match with { Status = "Distinct", Comment = comment, BlocksSubmission = false } : match).ToArray();
                invoice.RecordDuplicateDecision();
                Audit(actor, "DuplicateResolved", "Invoice", id, new
                {
                    candidate.Id, candidate.OtherInvoiceId,
                    before = new { candidate.Status, candidate.Comment },
                    after = new { status = "Distinct", comment }
                });
                break;
        }

        if (action != InvoiceAction.Resolve)
        {
            Audit(actor, $"Invoice{action}", "Invoice", id, new { before = new { status = before },
                after = new { status = invoice.Status.ToString() }, comment });
        }
        var latestExtraction = await store.FindLatestExtractionAsync(id, ct);
        await transaction.CommitAsync(ct);
        return View(record, candidates, approvals) with { LatestExtraction = latestExtraction };

        void AddApproval(string decision)
        {
            var entry = new ApprovalDecision(Guid.NewGuid(), id, decision, actor, comment, clock.GetUtcNow());
            store.AddApproval(entry);
            approvals.Add(entry);
        }
    }

    public async Task<Supplier> SaveSupplierAsync(Guid? id, long? version, Action<Supplier> edit, Guid actor,
        CancellationToken ct)
    {
        await using var transaction = await store.LockAsync(ct);
        var supplier = id is { } existing
            ? await store.FindSupplierAsync(existing, true, ct) ?? throw NotFound()
            : new Supplier();
        var before = id.HasValue ? SupplierValues(supplier) : null;
        if (version is { } expected)
        {
            CheckVersion(expected, supplier.Version);
            supplier.Version++;
        }

        edit(supplier);
        if (id is null)
            store.AddSupplier(supplier);
        Audit(actor, id is null ? "SupplierCreated" : "SupplierEdited", "Supplier", supplier.Id,
            new { before, after = SupplierValues(supplier) });
        await transaction.CommitAsync(ct);
        return supplier;
    }

    private async Task<InvoiceRecord> GetRecordAsync(Guid id, bool track, CancellationToken ct) =>
        await store.FindInvoiceAsync(id, track, ct) ?? throw NotFound();

    private async Task<InvoiceView> DetailAsync(InvoiceRecord record, CancellationToken ct)
    {
        var history = await store.FindApprovalsAsync(record.Invoice.Id, ct);
        var matches = await CandidatesAsync([record.Invoice], ct);
        var latestExtraction = await store.FindLatestExtractionAsync(record.Invoice.Id, ct);
        return View(record, matches[record.Invoice.Id], history) with { LatestExtraction = latestExtraction };
    }

    private static ExtractionDetails QueuedExtraction() => new(0, null, null, null, []);

    private async Task<Dictionary<Guid, IReadOnlyList<DuplicateMatch>>> CandidatesAsync(Invoice[] invoices,
        CancellationToken ct)
    {
        if (invoices.Length == 0)
            return [];

        var sources = invoices.ToDictionary(invoice => invoice.Id);
        var matches = await store.FindMatchesAsync(sources.Keys.ToArray(), ct);
        var candidates = matches.Select(pair => (pair.InvoiceId, Match: BuildCandidate(sources[pair.InvoiceId], pair.Other)))
            .Where(pair => pair.Match is not null).Select(pair => (pair.InvoiceId, Match: pair.Match!)).ToArray();
        var resolutions = await store.FindResolutionsAsync(candidates.Where(pair => pair.Match.MatchType == "Likely")
            .Select(pair => pair.Match.Id).Distinct().ToArray(), ct);

        return invoices.ToDictionary(invoice => invoice.Id, invoice => (IReadOnlyList<DuplicateMatch>)candidates
            .Where(pair => pair.InvoiceId == invoice.Id)
            .Select(pair => pair.Match)
            .Select(match => match.MatchType == "Likely" && resolutions.TryGetValue(match.Id, out var resolution)
                ? match with { Status = "Distinct", Comment = resolution.Comment, BlocksSubmission = false } : match)
            .OrderBy(match => match.OtherInvoiceId).ToArray());
    }

    private static DuplicateMatch? BuildCandidate(Invoice invoice, Invoice other)
    {
        var exact = invoice.SupplierId is not null && invoice.NormalizedInvoiceNumber is not null
            && invoice.SupplierId == other.SupplierId && invoice.NormalizedInvoiceNumber == other.NormalizedInvoiceNumber;
        var likely = invoice.InvoiceDate is not null && invoice.Currency is not null && invoice.GrossAmount is not null
            && (invoice.InvoiceDate, invoice.Currency, invoice.GrossAmount) == (other.InvoiceDate, other.Currency, other.GrossAmount);
        if (!exact && !likely)
            return null;

        var (first, second) = Order(invoice, other);
        Span<byte> key = stackalloc byte[49];
        first.Id.TryWriteBytes(key[..16]);
        second.Id.TryWriteBytes(key[16..32]);
        BinaryPrimitives.WriteInt64LittleEndian(key[32..40], first.DuplicateRevision);
        BinaryPrimitives.WriteInt64LittleEndian(key[40..48], second.DuplicateRevision);
        key[48] = exact ? (byte)1 : (byte)2;
        var id = new Guid(SHA256.HashData(key).AsSpan(0, 16));
        return new(id, other.Id, exact ? "SupplierAndNumber" : "Likely", "Unresolved", null,
            !exact || other.Status is InvoiceStatus.PendingApproval or InvoiceStatus.Approved);
    }

    private static (Invoice First, Invoice Second) Order(Invoice left, Invoice right) =>
        left.Id.CompareTo(right.Id) < 0 ? (left, right) : (right, left);

    private static InvoiceView View(InvoiceRecord record, IReadOnlyList<DuplicateMatch> candidates,
        IReadOnlyList<ApprovalDecision>? history = null) =>
        new(record, InvoiceValidation.Check(record.Invoice.Draft()), candidates, history ?? []);

    private static void CheckSubmission(Invoice invoice, IReadOnlyList<DuplicateMatch> candidates)
    {
        RequireValid(InvoiceValidation.Check(invoice.Draft()));
        if (candidates.Any(match => match is { MatchType: "SupplierAndNumber", BlocksSubmission: true }))
            throw Conflict("duplicate_invoice", "An invoice with this supplier and number is already submitted or approved.");

        var unresolved = candidates.Where(match => match is { MatchType: "Likely", BlocksSubmission: true })
            .Select(match => match.Id).ToArray();
        if (unresolved.Length != 0)
            throw Conflict("duplicates_unresolved", "Resolve the likely duplicates before proceeding.", "candidateIds", unresolved);
    }

    private static void RequireValid(IReadOnlyList<ValidationIssue> issues)
    {
        if (issues.Any(issue => issue.Severity == "error"))
            throw new WorkflowException(WorkflowFailure.Validation, "invoice_validation_failed", "Review the invoice validation issues.")
            {
                Extensions = new Dictionary<string, object?> { ["errors"] = issues }
            };
    }

    private static void RequireState(Invoice invoice, InvoiceStatus expected)
    {
        if (invoice.Status != expected)
            throw Conflict("invalid_state", "This action is unavailable in the current invoice status.");
    }

    private static void CheckVersion(long expected, long current)
    {
        if (expected != current)
            throw Conflict("version_conflict", "The record has changed.", "currentVersion", current.ToString(CultureInfo.InvariantCulture));
    }

    private static WorkflowException Conflict(string code, string message, string? field = null, object? value = null) =>
        new(WorkflowFailure.Conflict, code, message)
        {
            Extensions = field is null ? new Dictionary<string, object?>() : new Dictionary<string, object?> { [field] = value }
        };

    private static WorkflowException NotFound() => new(WorkflowFailure.Missing, "not_found", "Resource not found.");

    private void Audit(Guid actor, string action, string entityType, Guid entityId, object changes) =>
        store.AddAudit(new(Guid.NewGuid(), clock.GetUtcNow(), actor, "User", action, entityType, entityId,
            JsonSerializer.Serialize(changes, AuditJson)));

    private static object SupplierValues(Supplier supplier) =>
        new { supplier.Name, supplier.Country, supplier.TaxId, supplier.Email, supplier.Phone };
}
