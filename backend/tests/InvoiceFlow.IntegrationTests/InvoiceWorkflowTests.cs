using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InvoiceFlow.Domain.Access;
using InvoiceFlow.Infrastructure.Documents;
using InvoiceFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace InvoiceFlow.IntegrationTests;

public sealed class InvoiceWorkflowTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OperatorEditsAndResubmitsAnInvoiceThatAnApproverReturnsAndApproves()
    {
        using var operatorClient = await SignInAsync("operator");
        using var approver = await SignInAsync("approver");
        using var admin = await SignInAsync("admin");
        using var guest = CreateClient();
        var supplier = await SupplierAsync(operatorClient, "Lifecycle Supplies");
        var pdf = Pdf();
        var invoice = await UploadAsync(operatorClient, pdf, "invoice.pdf");
        var url = Url(invoice);

        Assert.Equal("NeedsReview", Value(invoice, "status"));
        Assert.True(invoice.GetProperty("hasBlockingIssues").GetBoolean());
        await ExpectAsync(operatorClient.PostAsJsonAsync(url + "/submit", new { version = Version(invoice) }, Ct),
            422, "invoice_validation_failed");
        await ExpectAsync(guest.GetAsync(url + "/file", Ct), 401, "authentication_required");
        await ExpectAsync(approver.PatchAsJsonAsync(url, new { version = Version(invoice), invoiceNumber = "guess" }, Ct),
            403, "forbidden");

        using (var original = await approver.GetAsync(url + "/file?download=true", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, original.StatusCode);
            Assert.Equal("application/pdf", original.Content.Headers.ContentType!.MediaType);
            Assert.Equal("attachment", original.Content.Headers.ContentDisposition!.DispositionType);
            Assert.Equal("invoice.pdf", original.Content.Headers.ContentDisposition.FileNameStar);
            Assert.Equal("nosniff", Assert.Single(original.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal(pdf, await original.Content.ReadAsByteArrayAsync(Ct));
        }

        var invalid = await EditAsync(operatorClient, invoice, supplier, "FLOW-01", "2026-09-01", "117.99");
        Assert.Contains(invalid.GetProperty("validationIssues").EnumerateArray(), x => Value(x, "code") == "total_mismatch");
        await ExpectAsync(operatorClient.PostAsJsonAsync(url + "/submit", new { version = Version(invalid) }, Ct),
            422, "invoice_validation_failed");
        var stale = await ExpectAsync(operatorClient.PatchAsJsonAsync(url,
            new { version = Version(invoice), grossAmount = "118.00" }, Ct), 409, "version_conflict");
        Assert.Equal(Version(invalid), Value(stale, "currentVersion"));

        var valid = await ExpectAsync(operatorClient.PatchAsJsonAsync(url, new
        {
            version = Version(invalid), grossAmount = "118.00", reconcileLineTotals = true,
            lines = new[] { new { description = "Paper", quantity = "3", unitPrice = "33.335",
                discountAmount = "0.01", netAmount = "100.00", taxAmount = "18.00" } }
        }, Ct), 200);
        Assert.False(valid.GetProperty("hasBlockingIssues").GetBoolean());
        var submitted = await ActAsync(operatorClient, valid, "submit");
        Assert.Equal("PendingApproval", Value(submitted, "status"));
        await ExpectAsync(approver.PostAsJsonAsync(url + "/return", new { version = Version(submitted), comment = " " }, Ct),
            400, "invalid_request");

        var returned = await ActAsync(approver, submitted, "return", "Check the invoice reference.");
        Assert.Equal("NeedsReview", Value(returned, "status"));
        var updated = await ExpectAsync(operatorClient.PatchAsJsonAsync(url,
            new { version = Version(returned), invoiceNumber = "FLOW-02" }, Ct), 200);
        Assert.Single(updated.GetProperty("lines").EnumerateArray());
        var resubmitted = await ActAsync(operatorClient, updated, "submit");
        var approved = await ActAsync(approver, resubmitted, "approve");
        Assert.Equal("Approved", Value(approved, "status"));
        Assert.Collection(approved.GetProperty("approvalHistory").EnumerateArray(),
            decision => Assert.Equal("Check the invoice reference.", Value(decision, "comment")),
            decision => Assert.Equal("Approved", Value(decision, "decision")));

        await ExpectAsync(operatorClient.PatchAsJsonAsync(url, new { version = Version(approved), invoiceNumber = "CHANGED" }, Ct),
            409, "invalid_state");
        await ExpectAsync(operatorClient.GetAsync("/api/audit", Ct), 403, "forbidden");
        var audit = await ExpectAsync(admin.GetAsync("/api/audit?entityId=" + Value(invoice, "id"), Ct), 200);
        var events = audit.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, events.Count(entry => Value(entry, "action") == "InvoiceSubmit"));
        var returnChanges = Assert.Single(events, entry => Value(entry, "action") == "InvoiceReturn").GetProperty("changes");
        Assert.Equal("PendingApproval", Value(returnChanges.GetProperty("before"), "status"));
        Assert.Equal("NeedsReview", Value(returnChanges.GetProperty("after"), "status"));
        Assert.Equal("Check the invoice reference.", Value(returnChanges, "comment"));
        var approveChanges = Assert.Single(events, entry => Value(entry, "action") == "InvoiceApprove").GetProperty("changes");
        Assert.Equal("Approved", Value(approveChanges.GetProperty("after"), "status"));
        Assert.Contains(events.Where(entry => Value(entry, "action") == "InvoiceEdited").Select(entry => entry.GetProperty("changes")),
            changes => Value(changes.GetProperty("before"), "invoiceNumber") == "FLOW-01"
                && Value(changes.GetProperty("after"), "invoiceNumber") == "FLOW-02");
        await ExpectAsync(operatorClient.PatchAsJsonAsync("/api/suppliers/" + supplier, new { version = "1", name = "Renamed" }, Ct), 200);
        Assert.Equal("Lifecycle Supplies", Value(await ExpectAsync(admin.GetAsync(url, Ct), 200), "supplierName"));

        var filtered = await ExpectAsync(approver.GetAsync("/api/invoices?status=Approved&number=flow-02&pageSize=1", Ct), 200);
        Assert.Equal(Value(invoice, "id"), Value(Assert.Single(filtered.GetProperty("items").EnumerateArray()), "id"));
        var suppliers = await ExpectAsync(approver.GetAsync("/api/suppliers?q=renamed", Ct), 200);
        Assert.Equal(supplier, Value(Assert.Single(suppliers.GetProperty("items").EnumerateArray()), "id"));
    }

    [Fact]
    public async Task ConcurrentRequestsKeepOneOriginalAndReserveOneBusinessKey()
    {
        using var firstClient = await SignInAsync("operator");
        using var secondClient = await SignInAsync("operator");
        var root = Path.Combine(fixture.DocumentRoot, "originals");
        var originalCount = Directory.Exists(root) ? Directory.GetFiles(root).Length : 0;
        var image = Image(SKEncodedImageFormat.Png, 3);
        var uploadResponses = await Task.WhenAll(PostFileAsync(firstClient, image, "scan.png"),
            PostFileAsync(secondClient, image, "duplicate.png"));
        var winner = await ExpectAsync(Task.FromResult(Assert.Single(uploadResponses, response => (int)response.StatusCode == 201)), 201);
        var loser = await ExpectAsync(Task.FromResult(Assert.Single(uploadResponses, response => (int)response.StatusCode == 409)),
            409, "duplicate_file");
        Assert.Equal(Value(winner, "id"), Value(loser, "existingInvoiceId"));
        Assert.Equal(originalCount + 1, Directory.GetFiles(root).Length);
        Assert.Empty(Directory.GetFiles(Path.Combine(fixture.DocumentRoot, "staging")));

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<InvoiceFlowDbContext>();
            var id = Guid.Parse(Value(winner, "id"));
            var fileId = await db.Invoices.Where(invoice => invoice.Id == id).Select(invoice => invoice.FileId).SingleAsync(Ct);
            Assert.Equal(image, await File.ReadAllBytesAsync(Path.Combine(root, fileId.ToString("N")), Ct));
            Assert.Equal(await db.Invoices.CountAsync(Ct), await db.DocumentFiles.CountAsync(Ct));
        }

        var other = await UploadAsync(firstClient, Image(SKEncodedImageFormat.Jpeg, 5), "other.jpg");
        var supplier = await SupplierAsync(firstClient, "Business Key Supplies");
        var first = await EditAsync(firstClient, await ReadyAsync(firstClient, winner), supplier, "  inv-e\u0301-001  ", "2026-09-02");
        var second = await EditAsync(secondClient, other, supplier, "INV-É-001", "2026-09-03");
        var submissions = await Task.WhenAll(firstClient.PostAsJsonAsync(Url(first) + "/submit", new { version = Version(first) }, Ct),
            secondClient.PostAsJsonAsync(Url(second) + "/submit", new { version = Version(second) }, Ct));
        await ExpectAsync(Task.FromResult(Assert.Single(submissions, response => (int)response.StatusCode == 200)), 200);
        await ExpectAsync(Task.FromResult(Assert.Single(submissions, response => (int)response.StatusCode == 409)), 409, "duplicate_invoice");
    }

    [Fact]
    public async Task LikelyDuplicateDecisionsAreSharedAndBecomeStaleWhenEitherInvoiceChanges()
    {
        using var operatorClient = await SignInAsync("operator");
        using var approver = await SignInAsync("approver");
        using var admin = await SignInAsync("admin");
        var supplier = await SupplierAsync(operatorClient, "Likely Match Supplies");
        var first = await EditAsync(operatorClient, await UploadAsync(operatorClient, Pdf(2), "first.pdf"),
            supplier, "LIKELY-1", "2026-09-04");
        first = await ActAsync(operatorClient, first, "submit");
        var second = await EditAsync(operatorClient, await UploadAsync(operatorClient, Pdf(3), "second.pdf"),
            supplier, "LIKELY-2", "2026-09-04");
        var candidate = Assert.Single(second.GetProperty("duplicateCandidates").EnumerateArray());
        var candidateId = Value(candidate, "id");
        Assert.Equal("Likely", Value(candidate, "matchType"));
        await ExpectAsync(approver.PostAsJsonAsync(Url(first) + "/approve", new { version = Version(first) }, Ct),
            409, "duplicates_unresolved");
        await ExpectAsync(operatorClient.PostAsJsonAsync(Url(second) + "/submit", new { version = Version(second) }, Ct),
            409, "duplicates_unresolved");

        var resolve = Url(second) + "/duplicates/" + candidateId + "/resolve";
        await ExpectAsync(operatorClient.PostAsJsonAsync(resolve,
            new { version = Version(second), decision = "Distinct", comment = " " }, Ct), 400, "invalid_request");
        second = await ExpectAsync(operatorClient.PostAsJsonAsync(resolve,
            new { version = Version(second), decision = "Distinct", comment = "Separate deliveries." }, Ct), 200);
        var firstView = await ExpectAsync(approver.GetAsync(Url(first), Ct), 200);
        Assert.Equal("Distinct", Value(Assert.Single(firstView.GetProperty("duplicateCandidates").EnumerateArray()), "status"));
        var audit = await ExpectAsync(admin.GetAsync("/api/audit?entityId=" + Value(second, "id"), Ct), 200);
        var resolution = Assert.Single(audit.GetProperty("items").EnumerateArray(), entry => Value(entry, "action") == "DuplicateResolved");
        Assert.Equal("Separate deliveries.", Value(resolution.GetProperty("changes").GetProperty("after"), "comment"));

        second = await ExpectAsync(operatorClient.PatchAsJsonAsync(Url(second),
            new { version = Version(second), invoiceNumber = "LIKELY-2-amended" }, Ct), 200);
        await ExpectAsync(operatorClient.PostAsJsonAsync(resolve,
            new { version = Version(second), decision = "Distinct", comment = "Stale candidate." }, Ct),
            409, "duplicate_candidate_stale");
        await ExpectAsync(approver.PostAsJsonAsync(Url(first) + "/approve", new { version = Version(first) }, Ct),
            409, "duplicates_unresolved");
        candidateId = Value(Assert.Single(second.GetProperty("duplicateCandidates").EnumerateArray()), "id");
        second = await ExpectAsync(operatorClient.PostAsJsonAsync(Url(second) + "/duplicates/" + candidateId + "/resolve",
            new { version = Version(second), decision = "Distinct", comment = "Verified both references." }, Ct), 200);
        Assert.Equal("PendingApproval", Value(await ActAsync(operatorClient, second, "submit"), "status"));
        Assert.Equal("Approved", Value(await ActAsync(approver, first, "approve"), "status"));
    }

    [Fact]
    public async Task UploaderWithBothRolesCannotApproveOrReturnTheirInvoice()
    {
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<InvoiceFlowUser>>();
            var user = new InvoiceFlowUser { UserName = "dual@example.test", Email = "dual@example.test", IsActive = true };
            Assert.True((await users.CreateAsync(user, PostgresFixture.DemoPassword)).Succeeded);
            Assert.True((await users.AddToRolesAsync(user, [RoleNames.Operator, RoleNames.Approver])).Succeeded);
        }

        using var dual = await SignInAsync("dual");
        var supplier = await SupplierAsync(dual, "Independent Approval Supplies");
        var invoice = await EditAsync(dual, await UploadAsync(dual, Pdf(4), "self.pdf"), supplier, "SELF-1", "2026-09-05");
        invoice = await ActAsync(dual, invoice, "submit");
        await ExpectAsync(dual.PostAsJsonAsync(Url(invoice) + "/approve", new { version = Version(invoice) }, Ct),
            403, "self_approval_forbidden");
        await ExpectAsync(dual.PostAsJsonAsync(Url(invoice) + "/return", new { version = Version(invoice), comment = "Check." }, Ct),
            403, "self_approval_forbidden");
    }

    [Fact]
    public async Task MaintenanceRemovesOnlyOldAbandonedFiles()
    {
        using var client = await SignInAsync("operator");
        var invoice = await UploadAsync(client, Pdf(6), "keep.pdf");
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InvoiceFlowDbContext>();
        var id = Guid.Parse(Value(invoice, "id"));
        var fileId = await db.Invoices.Where(row => row.Id == id).Select(row => row.FileId).SingleAsync(Ct);
        var originals = Path.Combine(fixture.DocumentRoot, "originals");
        var staging = Path.Combine(fixture.DocumentRoot, "staging");
        var linked = Path.Combine(originals, fileId.ToString("N"));
        var orphan = Path.Combine(originals, Guid.NewGuid().ToString("N"));
        var abandoned = Path.Combine(staging, Guid.NewGuid().ToString("N"));
        var active = Path.Combine(staging, Guid.NewGuid().ToString("N"));
        var fresh = Path.Combine(originals, Guid.NewGuid().ToString("N"));
        var now = DateTime.UtcNow;
        foreach (var path in new[] { orphan, abandoned, active, fresh })
            await File.WriteAllTextAsync(path, "synthetic", Ct);
        foreach (var path in new[] { linked, orphan, abandoned, active })
            File.SetLastWriteTimeUtc(path, now.AddHours(-25));

        try
        {
            using var open = File.Open(active, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var maintenance = scope.ServiceProvider.GetRequiredService<DocumentMaintenance>();
            await maintenance.CleanAsync(now.AddHours(-24), Ct);
            Assert.True(File.Exists(linked));
            Assert.True(File.Exists(fresh));
            Assert.True(File.Exists(active));
            Assert.False(File.Exists(orphan));
            Assert.False(File.Exists(abandoned));
        }
        finally
        {
            File.Delete(active);
            File.Delete(fresh);
        }
    }

    [Fact]
    public async Task UploadEnforcesRoleAntiforgeryDocumentLimitsAndOriginalAvailability()
    {
        using var operatorClient = await SignInAsync("operator");
        using var approver = await SignInAsync("approver");
        var pdf = Pdf(5);
        await ExpectAsync(PostFileAsync(approver, pdf, "no.pdf"), 403, "forbidden");
        await ExpectAsync(PostFileAsync(operatorClient, "not a PDF"u8.ToArray(), "incorrect.pdf"), 415, "unsupported_file_type");
        await ExpectAsync(PostFileAsync(operatorClient, "%PDF-1.7\ninvalid"u8.ToArray(), "broken.pdf"), 422, "file_unreadable");
        await ExpectAsync(PostFileAsync(operatorClient, Pdf(21), "long.pdf"), 422, "file_limit_exceeded");
        await ExpectAsync(PostFileAsync(operatorClient, new byte[20 * 1024 * 1024 + 1], "large.pdf"), 413, "file_too_large");
        using (var multiple = new MultipartFormDataContent())
        {
            multiple.Add(new ByteArrayContent(pdf), "file", "first.pdf");
            multiple.Add(new ByteArrayContent(pdf), "file", "second.pdf");
            await ExpectAsync(operatorClient.PostAsync("/api/invoices", multiple, Ct), 400, "invalid_request");
        }

        operatorClient.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        await ExpectAsync(PostFileAsync(operatorClient, pdf, "no-token.pdf"), 400, "invalid_csrf");
        operatorClient.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await CsrfAsync(operatorClient));
        var invoice = await UploadAsync(operatorClient, pdf, "missing.pdf");
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InvoiceFlowDbContext>();
        var id = Guid.Parse(Value(invoice, "id"));
        var fileId = await db.Invoices.Where(row => row.Id == id).Select(row => row.FileId).SingleAsync(Ct);
        File.Delete(Path.Combine(fixture.DocumentRoot, "originals", fileId.ToString("N")));
        await ExpectAsync(operatorClient.GetAsync(Url(invoice) + "/file", Ct), 503, "file_unavailable");
    }

    private async Task<HttpClient> SignInAsync(string name)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await CsrfAsync(client));
        await ExpectAsync(client.PostAsJsonAsync("/api/auth/login",
            new { email = name + "@example.test", password = PostgresFixture.DemoPassword }, Ct), 200);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await CsrfAsync(client));
        return client;
    }

    private HttpClient CreateClient() => fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    private static async Task<string> CsrfAsync(HttpClient client) =>
        Value(await ExpectAsync(client.GetAsync("/api/auth/csrf", Ct), 200), "requestToken");

    private static async Task<string> SupplierAsync(HttpClient client, string name) =>
        Value(await ExpectAsync(client.PostAsJsonAsync("/api/suppliers", new { name }, Ct), 201), "id");

    private static async Task<JsonElement> UploadAsync(HttpClient client, byte[] bytes, string name) =>
        await ReadyAsync(client, await ExpectAsync(PostFileAsync(client, bytes, name), 201));

    private static async Task<JsonElement> ReadyAsync(HttpClient client, JsonElement invoice)
    {
        var url = Url(invoice);
        for (var attempt = 0; attempt < 60 && Value(invoice, "status") is "Uploaded" or "Extracting"; attempt++)
        {
            await Task.Delay(100, Ct);
            invoice = await ExpectAsync(client.GetAsync(url, Ct), 200);
        }
        Assert.Equal("NeedsReview", Value(invoice, "status"));
        return invoice;
    }

    private static async Task<HttpResponseMessage> PostFileAsync(HttpClient client, byte[] bytes, string name)
    {
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(bytes), "file", name);
        return await client.PostAsync("/api/invoices", body, Ct);
    }

    private static Task<JsonElement> EditAsync(HttpClient client, JsonElement invoice, string supplier, string number,
        string date, string gross = "118.00") =>
        ExpectAsync(client.PatchAsJsonAsync(Url(invoice), new
        {
            version = Version(invoice), supplierId = supplier, invoiceNumber = number, invoiceDate = date, currency = "ILS",
            netAmount = "100.00", taxAmount = "18.00", grossAmount = gross
        }, Ct), 200);

    private static Task<JsonElement> ActAsync(HttpClient client, JsonElement invoice, string action, string? comment = null) =>
        ExpectAsync(client.PostAsJsonAsync(Url(invoice) + "/" + action, comment is null
            ? (object)new { version = Version(invoice) } : new { version = Version(invoice), comment }, Ct), 200);

    private static async Task<JsonElement> ExpectAsync(Task<HttpResponseMessage> request, int status, string? code = null)
    {
        using var response = await request;
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        var json = JsonSerializer.Deserialize<JsonElement>(body);
        if (code is not null)
        {
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(code, Value(json, "code"));
            Assert.True(json.TryGetProperty("traceId", out _));
        }
        return json;
    }

    private static string Value(JsonElement json, string property) => json.GetProperty(property).GetString()!;
    private static string Version(JsonElement invoice) => Value(invoice, "version");
    private static string Url(JsonElement invoice) => "/api/invoices/" + Value(invoice, "id");

    private static byte[] Pdf(int pages = 1)
    {
        using var builder = new PdfDocumentBuilder();
        for (var index = 0; index < pages; index++)
            builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        return builder.Build();
    }

    private static byte[] Image(SKEncodedImageFormat format, int width)
    {
        using var bitmap = new SKBitmap(width, 2);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }
}
