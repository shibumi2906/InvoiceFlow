using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Invoicing;
using InvoiceFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace InvoiceFlow.IntegrationTests;

public sealed class ManagementTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateOnly September = new(2026, 9, 1);
    private const string SyntheticPassword = "Test-fixture-Only37!";

    [Fact]
    public async Task ExportIsAtomicAuditedAndPreservesSortDatesTextAndExactAmounts()
    {
        using var operatorClient = await SignInAsync("operator@example.test");
        using var approver = await SignInAsync("approver@example.test");
        using var admin = await SignInAsync("admin@example.test");
        var actor = Text(await ExpectAsync(operatorClient.GetAsync("/api/auth/me", Ct), 200), "id");
        var later = await SeedAsync(Guid.Parse(actor), "Example, \"Quoted\"", "0007", September.AddDays(1),
            September.AddDays(10), true, 999_999_999_999_999_999.98m, 0);
        var early = await SeedAsync(Guid.Parse(actor), "  =1+1", "@example", September, null, true, 100, 18);
        var draft = await SeedAsync(Guid.Parse(actor), "Other", "DRAFT", September.AddDays(2), null, false, 100, 0);
        var sameDay = await SeedAsync(Guid.Parse(actor), "'Ridge", "0008", September.AddDays(1), null, true, 10, 0);

        await ExpectAsync(admin.PostAsJsonAsync("/api/exports", new { format = "csv", invoiceIds = new[] { early } }, Ct), 403);
        await ExpectAsync(operatorClient.PostAsJsonAsync("/api/exports", new { format = "csv", invoiceIds = new[] { early, draft } }, Ct),
            409, "invoice_not_approved");
        await ExpectAsync(operatorClient.PostAsJsonAsync("/api/exports", new { format = "csv", invoiceIds = new[] { early, Guid.NewGuid() } }, Ct),
            404, "not_found");
        await ExpectAsync(operatorClient.PostAsJsonAsync("/api/exports", new { format = "csv", invoiceIds = new[] { early, early } }, Ct),
            400, "invalid_request");

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InvoiceFlowDbContext>();
        Assert.Empty(await db.ExportBatches.ToListAsync(Ct));
        Assert.False(await db.AuditEvents.AnyAsync(item => item.Action == "InvoicesExported", Ct));

        var ids = new[] { later, early, sameDay };
        using var csv = await operatorClient.PostAsJsonAsync("/api/exports", new { format = "csv", invoiceIds = ids }, Ct);
        var csvId = Batch(csv, "text/csv");
        var text = await csv.Content.ReadAsStringAsync(Ct);
        var rows = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("SupplierName,InvoiceNumber,InvoiceDate,DueDate,Currency,NetAmount,TaxAmount,GrossAmount", rows[0]);
        Assert.Equal("\"'  =1+1\",\"'@example\",2026-09-01,,\"ILS\",100.00,18.00,118.00", rows[1]);
        var laterIndex = later.CompareTo(sameDay) < 0 ? 2 : 3;
        var sameIndex = laterIndex == 2 ? 3 : 2;
        Assert.Equal("\"Example, \"\"Quoted\"\"\",\"0007\",2026-09-02,2026-09-11,\"ILS\",999999999999999999.98,0.00,999999999999999999.98",
            rows[laterIndex]);
        Assert.StartsWith("\"'Ridge\",\"0008\",2026-09-02,", rows[sameIndex]);

        using var xlsx = await approver.PostAsJsonAsync("/api/exports", new { format = "xlsx", invoiceIds = ids }, Ct);
        var xlsxId = Batch(xlsx, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        Assert.NotEqual(csvId, xlsxId);
        var bytes = await xlsx.Content.ReadAsByteArrayAsync(Ct);
        using (var exported = new XLWorkbook(new MemoryStream(bytes)))
        {
            var sheet = exported.Worksheet("Invoices");
            Assert.Equal("  =1+1", sheet.Cell("A2").GetString());
            Assert.Equal("@example", sheet.Cell("B2").GetString());
            Assert.False(sheet.Cell("A2").HasFormula);
            Assert.False(sheet.Cell("B2").HasFormula);
            Assert.Equal(new DateTime(2026, 9, 1), sheet.Cell("C2").GetDateTime());
            Assert.True(sheet.Cell("D2").IsEmpty());
            Assert.Equal(XLDataType.Number, sheet.Cell("F2").DataType);
            Assert.Equal(118, sheet.Cell("H2").GetDouble());
            Assert.Equal("0007", sheet.Cell(laterIndex + 1, 2).GetString());
            Assert.Equal("'Ridge", sheet.Cell(sameIndex + 1, 1).GetString());
            Assert.Equal(new DateTime(2026, 9, 11), sheet.Cell(laterIndex + 1, 4).GetDateTime());
        }
        using (var document = SpreadsheetDocument.Open(new MemoryStream(bytes), false))
        {
            var sheet = document.WorkbookPart!.WorksheetParts.Single().Worksheet;
            var amount = sheet.Descendants<Cell>().Single(cell => cell.CellReference?.Value == $"F{laterIndex + 1}");
            Assert.Equal("999999999999999999.98", amount.CellValue?.Text);
            Assert.Empty(sheet.Descendants<CellFormula>());
        }

        Assert.Equal(2, await db.ExportBatches.CountAsync(Ct));
        Assert.Equal(6, await db.ExportBatchInvoices.CountAsync(Ct));
        Assert.Equal(2, await db.AuditEvents.CountAsync(item => item.Action == "InvoicesExported", Ct));
    }

    [Fact]
    public async Task AdministrationChangesExistingSessionsAndProtectsTheLastAdministrator()
    {
        using var admin = await SignInAsync("admin@example.test");
        using var operatorClient = await SignInAsync("operator@example.test");
        const string email = "managed@example.test";
        await ExpectAsync(operatorClient.GetAsync("/api/admin/users", Ct), 403);
        await ExpectAsync(admin.PostAsJsonAsync("/api/admin/users",
            new { email, initialPassword = "weak", roles = new[] { "Operator" } }, Ct), 422, "user_validation_failed");
        var created = await ExpectAsync(admin.PostAsJsonAsync("/api/admin/users",
            new { email, initialPassword = SyntheticPassword, roles = new[] { "Operator" } }, Ct), 201);
        var id = Text(created, "id");
        Assert.False(created.TryGetProperty("initialPassword", out _));
        await ExpectAsync(admin.PostAsJsonAsync("/api/admin/users",
            new { email = email.ToUpperInvariant(), initialPassword = SyntheticPassword, roles = new[] { "Operator" } }, Ct), 409, "email_in_use");

        using var old = await SignInAsync(email, SyntheticPassword);
        await ExpectAsync(old.GetAsync("/api/invoices", Ct), 200);
        var changed = await ExpectAsync(admin.PatchAsJsonAsync("/api/admin/users/" + id, new { roles = new[] { "Approver" } }, Ct), 200);
        Assert.Equal("Approver", Assert.Single(changed.GetProperty("roles").EnumerateArray()).GetString());
        await ExpectAsync(old.GetAsync("/api/dashboard", Ct), 401, "authentication_required");

        using var newer = await SignInAsync(email, SyntheticPassword);
        await ExpectAsync(newer.PostAsJsonAsync("/api/suppliers", new { name = "Forbidden supplier" }, Ct), 403);
        await ExpectAsync(admin.PatchAsJsonAsync("/api/admin/users/" + id, new { isActive = false }, Ct), 200);
        await ExpectAsync(newer.GetAsync("/api/invoices", Ct), 401, "authentication_required");
        var inactive = await ExpectAsync(admin.GetAsync("/api/admin/users?isActive=false&q=managed", Ct), 200);
        Assert.False(Assert.Single(inactive.GetProperty("items").EnumerateArray()).GetProperty("isActive").GetBoolean());
        await ExpectAsync(admin.PatchAsJsonAsync("/api/admin/users/" + id, new { isActive = true }, Ct), 200);
        using var reactivated = await SignInAsync(email, SyntheticPassword);
        await ExpectAsync(reactivated.GetAsync("/api/invoices", Ct), 200);

        var adminId = Text(await ExpectAsync(admin.GetAsync("/api/auth/me", Ct), 200), "id");
        await ExpectAsync(admin.PatchAsJsonAsync("/api/admin/users/" + adminId, new { isActive = false }, Ct),
            409, "last_active_admin");
        await ExpectAsync(admin.PatchAsJsonAsync("/api/admin/users/" + adminId, new { roles = new[] { "Approver" } }, Ct),
            409, "last_active_admin");
        var audit = await ExpectAsync(admin.GetAsync("/api/audit?entityType=User&entityId=" + id, Ct), 200);
        Assert.Equal(4, audit.GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain(SyntheticPassword, audit.GetRawText());
    }

    [Fact]
    public async Task DashboardUsesUploadDatesAndCountsOnlyInvoicesInsideThePeriod()
    {
        using var operatorClient = await SignInAsync("operator@example.test");
        var user = await ExpectAsync(operatorClient.GetAsync("/api/auth/me", Ct), 200);
        var actor = Guid.Parse(Text(user, "id"));
        var start = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
        var invoiceDate = new DateOnly(2026, 3, 1);
        await SeedAsync(actor, "Spring", "FIRST", invoiceDate, null, false, 100, 19, start,
            grossOverride: 119);
        await SeedAsync(actor, "Spring", "SECOND", invoiceDate, null, false, 100, 18, start.AddDays(1),
            grossOverride: 119);
        await SeedAsync(actor, "Other", "END", invoiceDate.AddDays(5), null, true, 100, 0, start.AddDays(2));

        var totals = await ExpectAsync(operatorClient.GetAsync("/api/dashboard?uploadedFrom=2026-05-01&uploadedTo=2026-05-03", Ct), 200);
        Assert.Equal(2, totals.GetProperty("total").GetInt32());
        Assert.Equal(2, totals.GetProperty("byStatus").GetProperty("NeedsReview").GetInt32());
        Assert.Equal(0, totals.GetProperty("byStatus").GetProperty("Approved").GetInt32());
        Assert.Equal(2, totals.GetProperty("withUnresolvedDuplicates").GetInt32());
        Assert.Equal(1, totals.GetProperty("withBlockingIssues").GetInt32());
        var empty = await ExpectAsync(operatorClient.GetAsync("/api/dashboard?uploadedFrom=2026-05-09&uploadedTo=2026-05-10", Ct), 200);
        Assert.Equal(0, empty.GetProperty("total").GetInt32());
        Assert.Equal(6, empty.GetProperty("byStatus").EnumerateObject().Count());
    }

    private async Task<Guid> SeedAsync(Guid actor, string name, string number, DateOnly date, DateOnly? due, bool approved,
        decimal net, decimal tax, DateTimeOffset? uploaded = null, decimal? grossOverride = null)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InvoiceFlowDbContext>();
        var supplier = new Supplier { Name = approved ? "Directory name changed later" : name };
        var file = new DocumentFile(Guid.NewGuid(), "synthetic.pdf", "application/pdf", 1, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"));
        var invoice = new Invoice(file.Id, actor, uploaded ?? new DateTimeOffset(2026, 9, 5, 0, 0, 0, TimeSpan.Zero));
        invoice.StartExtraction();
        invoice.FinishExtraction(true);
        invoice.Edit(new(supplier.Id, number, date, due, "ILS", net, tax, grossOverride ?? net + tax, [], false, null));
        if (approved)
        {
            invoice.Submit();
            invoice.Approve(name);
        }
        db.Suppliers.Add(supplier);
        db.DocumentFiles.Add(file);
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync(Ct);
        return invoice.Id;
    }

    private async Task<HttpClient> SignInAsync(string email, string password = PostgresFixture.DemoPassword)
    {
        var client = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await TokenAsync());
        await ExpectAsync(client.PostAsJsonAsync("/api/auth/login", new { email, password }, Ct), 200);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await TokenAsync());
        return client;

        async Task<string> TokenAsync() => Text(await ExpectAsync(client.GetAsync("/api/auth/csrf", Ct), 200), "requestToken");
    }

    private static Guid Batch(HttpResponseMessage response, string mime)
    {
        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(mime, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        return Guid.Parse(Assert.Single(response.Headers.GetValues("X-Export-Batch-Id")), CultureInfo.InvariantCulture);
    }

    private static async Task<JsonElement> ExpectAsync(Task<HttpResponseMessage> request, int status, string? code = null)
    {
        using var response = await request;
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        var json = JsonSerializer.Deserialize<JsonElement>(body);
        if (code is not null)
            Assert.Equal(code, Text(json, "code"));
        return json;
    }

    private static string Text(JsonElement value, string key) => value.GetProperty(key).GetString()!;
}
