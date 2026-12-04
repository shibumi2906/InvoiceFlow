using System.Net.Mail;
using System.Security.Claims;
using System.Text.Json;
using InvoiceFlow.Application.Access;
using InvoiceFlow.Application.Exports;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Access;

namespace InvoiceFlow.Api;

internal static class ManagementEndpoints
{
    internal static void MapManagementEndpoints(this WebApplication app)
    {
        app.MapGet("/api/dashboard", DashboardAsync).RequireAuthorization(InvoiceEndpoints.ReadWorkflow);
        app.MapPost("/api/exports", ExportAsync)
            .RequireAuthorization(policy => policy.RequireRole(RoleNames.Operator, RoleNames.Approver));
        var users = app.MapGroup("/api/admin/users").RequireAuthorization(policy => policy.RequireRole(RoleNames.Administrator));
        users.MapGet("", ListUsersAsync);
        users.MapPost("", CreateUserAsync);
        users.MapPatch("/{id:guid}", ChangeUserAsync);
    }

    private static async Task<IResult> DashboardAsync(string? uploadedFrom, string? uploadedTo,
        InvoiceWorkflow workflow, CancellationToken ct)
    {
        var lower = WorkflowInput.ParseUtc(uploadedFrom, "uploadedFrom");
        var upper = WorkflowInput.ParseUtc(uploadedTo, "uploadedTo");
        if (lower >= upper)
            throw WorkflowInput.Invalid("The end of the period must be after the start.");
        return Results.Ok(await workflow.DashboardAsync(lower, upper, ct));
    }

    private static async Task<IResult> ExportAsync(JsonElement body, ClaimsPrincipal user, HttpContext context,
        InvoiceExports exports, CancellationToken ct)
    {
        var input = new WorkflowInput(body, "format", "invoiceIds");
        var format = input.RequiredText("format", 4) switch
        {
            "csv" => ExportFormat.Csv,
            "xlsx" => ExportFormat.Xlsx,
            _ => throw WorkflowInput.Invalid("'format' must be csv or xlsx.")
        };
        var ids = input.Value<Guid[]>("invoiceIds", [], field =>
        {
            if (field.ValueKind != JsonValueKind.Array || field.GetArrayLength() is < 1 or > 500)
                throw WorkflowInput.Invalid("Select between 1 and 500 invoice IDs.");
            return field.EnumerateArray().Select(item =>
                item.ValueKind == JsonValueKind.String && WorkflowInput.ParseId(item.GetString(), "invoiceIds") is { } id
                    ? id : throw WorkflowInput.Invalid("Every invoice ID must be a UUID.")).ToArray();
        });
        if (ids.Length == 0 || ids.Distinct().Count() != ids.Length)
            throw WorkflowInput.Invalid("Select between 1 and 500 unique invoice IDs.");

        var result = await exports.CreateAsync(format, ids, WorkflowInput.Actor(user), ct);
        context.Response.Headers["X-Export-Batch-Id"] = result.BatchId.ToString();
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(result.Bytes, result.ContentType, result.FileName);
    }

    private static async Task<IResult> ListUsersAsync(string? q, bool? isActive, int? page, int? pageSize,
        IUserDirectory users, CancellationToken ct)
    {
        if (q?.Length > 256 || q?.Any(char.IsControl) == true)
            throw WorkflowInput.Invalid("Search must contain at most 256 characters without control characters.");

        var result = await users.ListAsync(q?.Trim(), isActive, WorkflowInput.Page(page, pageSize), ct);
        return Results.Ok(InvoiceEndpoints.Page(result, user => user));
    }

    private static async Task<IResult> CreateUserAsync(JsonElement body, ClaimsPrincipal actor, IUserDirectory users,
        CancellationToken ct)
    {
        var input = new WorkflowInput(body, "email", "initialPassword", "roles");
        var email = input.RequiredText("email", 256);
        if (!MailAddress.TryCreate(email, out var address) || address.Address != email)
            throw WorkflowInput.Invalid("'email' must be an email address.");
        var password = input.Value<string?>("initialPassword", null,
            field => field.ValueKind == JsonValueKind.String && field.GetString() is { Length: <= 1024 } value
                ? value : throw WorkflowInput.Invalid("'initialPassword' must be a string up to 1024 characters."))
            ?? throw WorkflowInput.Invalid("'initialPassword' is required.");
        var roles = input.Value("roles", Array.Empty<string>(), ReadRoles);
        var created = await users.CreateAsync(email, password, roles, WorkflowInput.Actor(actor), ct);
        return Results.Json(created, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ChangeUserAsync(Guid id, JsonElement body, ClaimsPrincipal actor, IUserDirectory users,
        CancellationToken ct)
    {
        var input = new WorkflowInput(body, "isActive", "roles");
        input.RequireChanges(versioned: false);
        var active = input.Value<bool?>("isActive", null, value => value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw WorkflowInput.Invalid("'isActive' must be a boolean.")
        });
        var roles = input.Value<string[]?>("roles", null, ReadRoles);
        return Results.Ok(await users.ChangeAsync(id, active, roles, WorkflowInput.Actor(actor), ct));
    }

    private static string[] ReadRoles(JsonElement field)
    {
        if (field.ValueKind != JsonValueKind.Array || field.GetArrayLength() > 3)
            throw WorkflowInput.Invalid("'roles' must be an array with up to three role names.");
        return field.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: <= 32 } role ? role : throw WorkflowInput.Invalid("Every role must be a name.")).ToArray();
    }
}
