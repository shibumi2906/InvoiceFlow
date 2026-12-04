using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Access;
using InvoiceFlow.Domain.Invoicing;
using InvoiceFlow.Infrastructure.Documents;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace InvoiceFlow.Api;

internal static class InvoiceEndpoints
{
    internal const string ReadWorkflow = "ReadWorkflow";

    internal static void MapInvoiceEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/invoices").RequireAuthorization(ReadWorkflow);
        group.MapGet("", ListAsync);
        group.MapPost("", UploadAsync).RequireAuthorization(policy => policy.RequireRole(RoleNames.Operator))
            .RequireRateLimiting("upload");
        group.MapGet("/{id:guid}", async (Guid id, InvoiceWorkflow workflow, CancellationToken ct) =>
            Results.Ok(Detail(await workflow.GetAsync(id, ct))));
        group.MapGet("/{id:guid}/file", FileAsync);
        group.MapPatch("/{id:guid}", EditAsync).RequireAuthorization(policy => policy.RequireRole(RoleNames.Operator));
        MapRecovery("/retry", retry: true);
        MapRecovery("/manual-review", retry: false);
        MapAction("/submit", InvoiceAction.Submit, RoleNames.Operator);
        MapAction("/approve", InvoiceAction.Approve, RoleNames.Approver);
        MapAction("/return", InvoiceAction.Return, RoleNames.Approver);
        group.MapPost("/{id:guid}/duplicates/{candidateId:guid}/resolve",
            (Guid id, Guid candidateId, JsonElement body, ClaimsPrincipal user, InvoiceWorkflow workflow, CancellationToken ct) =>
                ChangeAsync(id, body, user, workflow, InvoiceAction.Resolve, ct, candidateId))
            .RequireAuthorization(policy => policy.RequireRole(RoleNames.Operator));

        void MapAction(string path, InvoiceAction action, string role) =>
            group.MapPost("/{id:guid}" + path,
                (Guid id, JsonElement body, ClaimsPrincipal user, InvoiceWorkflow workflow, CancellationToken ct) =>
                    ChangeAsync(id, body, user, workflow, action, ct))
            .RequireAuthorization(policy => policy.RequireRole(role));

        void MapRecovery(string path, bool retry) =>
            group.MapPost("/{id:guid}" + path,
                (Guid id, JsonElement body, ClaimsPrincipal user, InvoiceWorkflow workflow, CancellationToken ct) =>
                    RecoverAsync(id, body, user, workflow, retry, ct))
            .RequireAuthorization(policy => policy.RequireRole(RoleNames.Operator));
    }

    private static async Task<IResult> ListAsync(string? status, string? supplierId, string? number,
        string? invoiceDateFrom, string? invoiceDateTo, int? page, int? pageSize, InvoiceWorkflow workflow, CancellationToken ct)
    {
        InvoiceStatus? parsedStatus = status is null ? null
            : Enum.TryParse<InvoiceStatus>(status, out var parsed) && parsed.ToString() == status
                ? parsed : throw WorkflowInput.Invalid("Unknown invoice status.");
        var from = WorkflowInput.ParseDate(invoiceDateFrom, "invoiceDateFrom");
        var to = WorkflowInput.ParseDate(invoiceDateTo, "invoiceDateTo");
        if (from >= to || number?.Length > 200 || number?.Any(char.IsControl) == true)
            throw WorkflowInput.Invalid("Check the invoice date range and number filter.");

        var filters = new InvoiceFilter(parsedStatus, WorkflowInput.ParseId(supplierId, "supplierId"), number?.Trim(), from, to);
        return Results.Ok(Page(await workflow.ListAsync(filters, WorkflowInput.Page(page, pageSize), ct), Summary));
    }

    private static async Task<IResult> UploadAsync(HttpContext context, IDocumentStorage documents, InvoiceWorkflow workflow,
        CancellationToken ct)
    {
        var request = context.Request;
        if (request.ContentLength > LocalDocumentStorage.MaxRequestBytes)
            return Problems.Create(413, "file_too_large", "The multipart request exceeds 21 MiB.");

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var media)
            || !string.Equals(media.MediaType.Value, "multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(media.Boundary).Value is not { Length: > 0 and <= 128 } boundary)
            throw WorkflowInput.Invalid("Send one file as multipart/form-data.");

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = LocalDocumentStorage.MaxRequestBytes;

        try
        {
            var reader = new MultipartReader(boundary, request.Body);
            var section = await reader.ReadNextSectionAsync(ct);
            if (section is null || !ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                || !disposition.IsFileDisposition() || HeaderUtilities.RemoveQuotes(disposition.Name).Value != "file")
                throw WorkflowInput.Invalid("The multipart request must contain one file part named 'file'.");

            var name = HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue
                ? disposition.FileNameStar : disposition.FileName).Value;
            await using var staged = await documents.StageAsync(section.Body, name ?? "", ct);
            if (await reader.ReadNextSectionAsync(ct) is not null)
                throw WorkflowInput.Invalid("The multipart request must contain exactly one file part.");

            var result = await workflow.UploadAsync(staged, WorkflowInput.Actor(context.User), ct);
            return Results.Created($"/api/invoices/{result.Record.Invoice.Id}", Detail(result));
        }
        catch (Exception exception) when (exception is InvalidDataException or (IOException and not BadHttpRequestException))
        {
            throw WorkflowInput.Invalid("The multipart body is invalid or incomplete.");
        }
    }

    private static async Task<IResult> FileAsync(Guid id, bool? download, HttpContext context,
        InvoiceWorkflow workflow, CancellationToken ct)
    {
        var (file, content) = await workflow.OpenAsync(id, ct);
        var disposition = new ContentDispositionHeaderValue(download == true ? "attachment" : "inline");
        disposition.SetHttpFileName(file.Name);
        context.Response.Headers.ContentDisposition = disposition.ToString();
        context.Response.Headers.XContentTypeOptions = "nosniff";
        // Apply a restricted document policy even if a browser renders the original inline.
        context.Response.Headers.ContentSecurityPolicy = "sandbox";
        return Results.Stream(content, file.ContentType, enableRangeProcessing: true);
    }

    private static async Task<IResult> EditAsync(Guid id, JsonElement body, ClaimsPrincipal user,
        InvoiceWorkflow workflow, CancellationToken ct)
    {
        var input = WorkflowInput.InvoicePatch(body);
        var version = input.Version();
        input.RequireChanges(versioned: true);
        return Results.Ok(Detail(await workflow.EditAsync(id, version, input.EditInvoice, WorkflowInput.Actor(user), ct)));
    }

    private static async Task<IResult> ChangeAsync(Guid id, JsonElement body, ClaimsPrincipal user,
        InvoiceWorkflow workflow, InvoiceAction action, CancellationToken ct, Guid? candidateId = null)
    {
        var input = action switch
        {
            InvoiceAction.Resolve => new WorkflowInput(body, "version", "decision", "comment"),
            InvoiceAction.Return => new WorkflowInput(body, "version", "comment"),
            _ => new WorkflowInput(body, "version")
        };

        var version = input.Version();
        var comment = action is InvoiceAction.Return or InvoiceAction.Resolve ? input.RequiredText("comment", 1000) : null;
        if (action == InvoiceAction.Resolve && input.RequiredText("decision", 16) != "Distinct")
            throw WorkflowInput.Invalid("'decision' must be 'Distinct'.");

        return Results.Ok(Detail(await workflow.ChangeAsync(id, version, action, WorkflowInput.Actor(user), comment, candidateId, ct)));
    }

    private static async Task<IResult> RecoverAsync(Guid id, JsonElement body, ClaimsPrincipal user,
        InvoiceWorkflow workflow, bool retry, CancellationToken ct)
    {
        var input = new WorkflowInput(body, "version");
        var detail = Detail(await workflow.RecoverExtractionAsync(id, input.Version(), WorkflowInput.Actor(user), retry, ct));
        return retry ? Results.Accepted($"/api/invoices/{id}", detail) : Results.Ok(detail);
    }

    internal static object Page<T>(Page<T> page, Func<T, object> project) =>
        new { items = page.Items.Select(project), page = page.PageNumber, page.PageSize, page.TotalCount };

    internal static string Version(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? Amount(decimal? value) => value?.ToString("0.00", CultureInfo.InvariantCulture);
    private static string? Units(decimal? value) => value?.ToString("0.####", CultureInfo.InvariantCulture);

    private static InvoiceSummary Summary(InvoiceView view)
    {
        var (invoice, supplierName, _) = view.Record;
        return new(invoice.Id, invoice.SupplierId, supplierName, invoice.InvoiceNumber, invoice.InvoiceDate,
            invoice.Currency, Amount(invoice.GrossAmount), invoice.Status.ToString(), invoice.UploadedAt,
            invoice.UploadedBy, Version(invoice.Version), view.ValidationIssues.Any(issue => issue.Severity == "error"),
            view.DuplicateCandidates.Any(candidate => candidate.Status == "Unresolved"));
    }

    private static object Detail(InvoiceView view)
    {
        var summary = Summary(view);
        var (invoice, _, file) = view.Record;
        return new
        {
            summary.Id, summary.SupplierId, summary.SupplierName, summary.InvoiceNumber, summary.InvoiceDate,
            summary.Currency, summary.GrossAmount, summary.Status, summary.UploadedAt, summary.UploadedBy,
            summary.Version, summary.HasBlockingIssues, summary.HasUnresolvedDuplicates,
            invoice.DueDate, netAmount = Amount(invoice.NetAmount), taxAmount = Amount(invoice.TaxAmount),
            lines = invoice.Lines.Select(line => new
            {
                line.Description, quantity = Units(line.Quantity), unitPrice = Units(line.UnitPrice),
                discountAmount = Amount(line.DiscountAmount), netAmount = Amount(line.NetAmount), taxAmount = Amount(line.TaxAmount)
            }),
            invoice.ReconcileLineTotals, invoice.ReconciliationComment,
            file = new { file.Name, file.ContentType, file.SizeBytes },
            view.ValidationIssues, view.DuplicateCandidates, view.LatestExtraction,
            approvalHistory = view.ApprovalHistory.Select(item => new { item.Decision, item.ActorId, item.Comment, item.OccurredAt })
        };
    }

    private sealed record InvoiceSummary(Guid Id, Guid? SupplierId, string? SupplierName, string? InvoiceNumber,
        DateOnly? InvoiceDate, string? Currency, string? GrossAmount, string Status, DateTimeOffset UploadedAt,
        Guid UploadedBy, string Version, bool HasBlockingIssues, bool HasUnresolvedDuplicates);
}
