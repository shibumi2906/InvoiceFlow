using System.Net.Mail;
using System.Security.Claims;
using System.Text.Json;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Access;

namespace InvoiceFlow.Api;

internal static class SupplierAuditEndpoints
{
    internal static void MapSupplierAuditEndpoints(this WebApplication app)
    {
        var suppliers = app.MapGroup("/api/suppliers").RequireAuthorization(InvoiceEndpoints.ReadWorkflow);
        suppliers.MapGet("", ListSuppliersAsync);
        suppliers.MapPost("", (JsonElement body, ClaimsPrincipal user, InvoiceWorkflow workflow, CancellationToken ct) =>
            SaveAsync(null, body, user, workflow, ct)).RequireAuthorization(policy => policy.RequireRole(RoleNames.Operator));
        suppliers.MapPatch("/{id:guid}", (Guid id, JsonElement body, ClaimsPrincipal user, InvoiceWorkflow workflow, CancellationToken ct) =>
            SaveAsync(id, body, user, workflow, ct)).RequireAuthorization(policy => policy.RequireRole(RoleNames.Operator));
        app.MapGet("/api/audit", ListAuditAsync).RequireAuthorization(policy => policy.RequireRole(RoleNames.Administrator));
    }

    private static async Task<IResult> ListSuppliersAsync(string? q, int? page, int? pageSize, IWorkflowStore store, CancellationToken ct)
    {
        if (q?.Length > 200 || q?.Any(char.IsControl) == true)
            throw WorkflowInput.Invalid("Search must contain at most 200 characters without control characters.");

        return Results.Ok(InvoiceEndpoints.Page(await store.ListSuppliersAsync(q?.Trim(), WorkflowInput.Page(page, pageSize), ct), SupplierDto));
    }

    private static async Task<IResult> SaveAsync(Guid? id, JsonElement body, ClaimsPrincipal user,
        InvoiceWorkflow workflow, CancellationToken ct)
    {
        var input = id is null ? new WorkflowInput(body, "name", "country", "taxId", "email", "phone")
            : new WorkflowInput(body, "version", "name", "country", "taxId", "email", "phone");
        long? version = id.HasValue ? input.Version() : null;
        input.RequireChanges(id.HasValue);
        var supplier = await workflow.SaveSupplierAsync(id, version, Edit, WorkflowInput.Actor(user), ct);
        return id is null ? Results.Json(SupplierDto(supplier), statusCode: StatusCodes.Status201Created) : Results.Ok(SupplierDto(supplier));

        void Edit(Supplier supplier)
        {
            supplier.Name = input.Text("name", supplier.Name, 200) is { Length: > 0 } name
                ? name : throw WorkflowInput.Invalid("'name' is required.");
            if (input.Value("country", false, _ => true))
            {
                var country = input.Text("country", null, 2);
                if (country is not null && (country.Length != 2 || country.Any(character => !char.IsAsciiLetter(character))))
                    throw WorkflowInput.Invalid("'country' must be a two-letter country code.");
                supplier.Country = country?.ToUpperInvariant();
            }
            supplier.TaxId = input.Text("taxId", supplier.TaxId, 100);
            supplier.Email = input.Text("email", supplier.Email, 256);
            if (supplier.Email is { } email && (!MailAddress.TryCreate(email, out var address) || address.Address != email))
                throw WorkflowInput.Invalid("'email' must be an email address.");
            supplier.Phone = input.Text("phone", supplier.Phone, 100);
        }
    }

    private static async Task<IResult> ListAuditAsync(string? from, string? to, string? actorId, string? entityType,
        string? entityId, int? page, int? pageSize, IWorkflowStore store, CancellationToken ct)
    {
        var lower = WorkflowInput.ParseUtc(from, "from");
        var upper = WorkflowInput.ParseUtc(to, "to");
        if (lower >= upper || entityType?.Length > 32 || entityType?.Any(char.IsControl) == true)
            throw WorkflowInput.Invalid("Check the audit date range and entity type.");

        var filter = new AuditFilter(lower, upper, WorkflowInput.ParseId(actorId, "actorId"), entityType,
            WorkflowInput.ParseId(entityId, "entityId"));
        return Results.Ok(InvoiceEndpoints.Page(await store.ListAuditAsync(filter, WorkflowInput.Page(page, pageSize), ct), AuditDto));
    }

    private static object SupplierDto(Supplier supplier) => new
    {
        supplier.Id, supplier.Name, supplier.Country, supplier.TaxId, supplier.Email, supplier.Phone,
        version = InvoiceEndpoints.Version(supplier.Version)
    };

    private static object AuditDto(AuditEvent entry) => new
    {
        entry.Id, entry.OccurredAt, entry.ActorId, entry.ActorType, entry.Action, entry.EntityType, entry.EntityId,
        changes = JsonSerializer.Deserialize<JsonElement>(entry.Changes)
    };
}
