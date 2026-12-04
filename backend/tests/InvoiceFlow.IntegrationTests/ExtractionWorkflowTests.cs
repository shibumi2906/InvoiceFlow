using System.Net.Http.Json;
using System.Text.Json;
using InvoiceFlow.Application.Extraction;
using InvoiceFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Content;
using Xunit;

namespace InvoiceFlow.IntegrationTests;

public sealed class ExtractionWorkflowTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DefaultFakePersistsFullPartialAndInvalidResults()
    {
        await using var fixture = new PostgresFixture();
        await fixture.InitializeAsync();
        using var client = await SignInAsync(fixture);
        var supplier = await ExpectAsync(client.PostAsJsonAsync("/api/suppliers",
            new { name = "Example Supplies" }, Ct), 201);

        var full = await UploadAsync(client, "full.pdf", 1);
        Assert.Equal("Uploaded", Text(full, "status"));
        Assert.Equal(0, Latest(full).GetProperty("attemptCount").GetInt32());
        var fullReview = await WaitForAsync(client, full, "NeedsReview");
        Assert.Equal(JsonValueKind.Null, fullReview.GetProperty("supplierId").ValueKind);
        Assert.Equal(JsonValueKind.Null, fullReview.GetProperty("netAmount").ValueKind);
        var extraction = Latest(fullReview);
        Assert.Equal(100m, extraction.GetProperty("suggestion").GetProperty("netAmount").GetDecimal());
        Assert.Equal(Text(supplier, "id"), Text(Assert.Single(extraction.GetProperty("supplierSuggestions").EnumerateArray()), "id"));

        var partial = await WaitForAsync(client, await UploadAsync(client, "fake-partial.pdf", 2), "NeedsReview");
        Assert.Equal(JsonValueKind.Null, Latest(partial).GetProperty("suggestion").GetProperty("invoiceNumber").ValueKind);

        var invalid = await WaitForAsync(client, await UploadAsync(client, "fake-invalid.pdf", 3), "ExtractionFailed");
        Assert.Equal("invalid_extraction_response", Text(Latest(invalid), "failureCode"));
        Assert.Equal(JsonValueKind.Null, Latest(invalid).GetProperty("suggestion").ValueKind);
        using var original = await client.GetAsync(Url(invalid) + "/file", Ct);
        Assert.Equal(200, (int)original.StatusCode);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InvoiceFlowDbContext>();
        Assert.Equal(3, await db.ExtractionJobs.CountAsync(Ct));
        Assert.Equal(2, await db.ExtractionResults.CountAsync(Ct));
        Assert.Equal(3, await db.AuditEvents.CountAsync(item => item.Action == "ExtractionStarted"
            && item.ActorType == "Service" && item.ActorId == null, Ct));
    }

    [Fact]
    public async Task RestartRecoversAnExpiredLeaseAndRejectsAnOldWorkerResult()
    {
        await using var fixture = new ControlledFixture();
        await fixture.InitializeAsync();
        using var originalClient = await SignInAsync(fixture);
        var uploaded = await UploadAsync(originalClient, "restart.pdf", 1);

        var stale = Assert.IsType<ExtractionLease>(await ClaimAsync(fixture));
        var staleResult = await ProcessAsync(fixture, stale);
        await WithDbAsync(fixture, db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE extraction_jobs SET lease_until = clock_timestamp() - interval '1 second' WHERE id = {stale.JobId}", Ct));
        Assert.False(await CompleteAsync(fixture, stale, staleResult));
        Assert.Null(await ClaimAsync(fixture));

        await WithDbAsync(fixture, db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE extraction_jobs SET lease_until = clock_timestamp() - interval '12 seconds' WHERE id = {stale.JobId}", Ct));
        await fixture.RestartAsync(workerEnabled: true);
        using var restartedClient = await SignInAsync(fixture);
        var review = await WaitForAsync(restartedClient, uploaded, "NeedsReview");
        Assert.Equal(2, Latest(review).GetProperty("attemptCount").GetInt32());
        Assert.False(await CompleteAsync(fixture, stale, staleResult));

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InvoiceFlowDbContext>();
        var result = await db.ExtractionResults.SingleAsync(Ct);
        Assert.Equal(stale.JobId, result.JobId);
        Assert.NotEqual(stale.AttemptToken, result.AttemptToken);
    }

    [Fact]
    public async Task RetryHonorsBackoffAndBoundedAttemptsAndUnrecoverableLeaseFails()
    {
        await using var fixture = new ControlledFixture();
        await fixture.InitializeAsync();
        using var client = await SignInAsync(fixture);
        var uploaded = await UploadAsync(client, "backoff.pdf", 1);
        var first = Assert.IsType<ExtractionLease>(await ClaimAsync(fixture));
        var unavailable = ExtractionOutcome.Failed(new("provider_unavailable", Retryable: true, TimeSpan.FromMinutes(3)));
        Assert.True(await CompleteAsync(fixture, first, unavailable));
        Assert.Null(await ClaimAsync(fixture));
        await WithDbAsync(fixture, async db =>
        {
            var job = await db.ExtractionJobs.SingleAsync(Ct);
            Assert.InRange(job.AvailableAt - DateTimeOffset.UtcNow, TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(120));
            return await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE extraction_jobs SET available_at = clock_timestamp() - interval '1 second' WHERE id = {job.Id}", Ct);
        });
        var second = Assert.IsType<ExtractionLease>(await ClaimAsync(fixture));
        Assert.Equal(2, second.AttemptCount);
        Assert.False(await CompleteAsync(fixture, first, unavailable));
        var lateSuccess = await ProcessAsync(fixture, first);
        Assert.NotNull(lateSuccess.Result);
        Assert.False(await CompleteAsync(fixture, first, lateSuccess));
        var stillExtracting = await ExpectAsync(client.GetAsync(Url(uploaded), Ct), 200);
        Assert.Equal("Extracting", Text(stillExtracting, "status"));
        Assert.Equal(JsonValueKind.Null, Latest(stillExtracting).GetProperty("suggestion").ValueKind);
        Assert.True(await CompleteAsync(fixture, second, unavailable));
        await WithDbAsync(fixture, db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE extraction_jobs SET available_at = clock_timestamp() - interval '1 second' WHERE id = {second.JobId}", Ct));
        var third = Assert.IsType<ExtractionLease>(await ClaimAsync(fixture));
        Assert.Equal(3, third.AttemptCount);

        await WithDbAsync(fixture, db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE extraction_jobs SET lease_until = clock_timestamp() - interval '1 second' WHERE id = {third.JobId}", Ct));
        Assert.Null(await ClaimAsync(fixture));
        Assert.Null(await ClaimAsync(fixture));
        var failed = await ExpectAsync(client.GetAsync(Url(uploaded), Ct), 200);
        Assert.Equal("ExtractionFailed", Text(failed, "status"));
        Assert.Equal("lease_expired", Text(Latest(failed), "failureCode"));
        Assert.False(await CompleteAsync(fixture, third, unavailable));
    }

    [Fact]
    public async Task OperatorCanRetryOrSwitchToManualReviewAndConcurrentCommandsUseOneVersion()
    {
        await using var fixture = new ControlledFixture();
        await fixture.InitializeAsync();
        using var client = await SignInAsync(fixture);
        var invoice = await UploadAsync(client, "fake-invalid.pdf", 1);
        var oldLease = Assert.IsType<ExtractionLease>(await ClaimAsync(fixture));
        Assert.True(await CompleteAsync(fixture, oldLease, await ProcessAsync(fixture, oldLease)));
        var failed = await ExpectAsync(client.GetAsync(Url(invoice), Ct), 200);
        Assert.Equal("ExtractionFailed", Text(failed, "status"));
        var failedVersion = Text(failed, "version");
        var retry = await ExpectAsync(client.PostAsJsonAsync(Url(invoice) + "/retry", new { version = failedVersion }, Ct), 202);
        Assert.Equal("Uploaded", Text(retry, "status"));
        Assert.Equal(0, Latest(retry).GetProperty("attemptCount").GetInt32());
        failed = await FailAsync(fixture, client, invoice);

        var body = new { version = Text(failed, "version") };
        var requests = await Task.WhenAll(client.PostAsJsonAsync(Url(invoice) + "/retry", body, Ct),
            client.PostAsJsonAsync(Url(invoice) + "/manual-review", body, Ct));
        var rejected = Assert.Single(requests, response => (int)response.StatusCode == 409);
        Assert.Equal("version_conflict", Text(await ExpectAsync(Task.FromResult(rejected), 409), "code"));
        var accepted = Assert.Single(requests, response => response.IsSuccessStatusCode);
        var state = await ExpectAsync(Task.FromResult(accepted), (int)accepted.StatusCode);
        if (Text(state, "status") == "Uploaded")
        {
            failed = await FailAsync(fixture, client, invoice);
            state = await ExpectAsync(client.PostAsJsonAsync(Url(invoice) + "/manual-review",
                new { version = Text(failed, "version") }, Ct), 200);
        }
        Assert.Equal("NeedsReview", Text(state, "status"));
        Assert.Equal("invalid_extraction_response", Text(Latest(state), "failureCode"));
        var edited = await ExpectAsync(client.PatchAsJsonAsync(Url(invoice),
            new { version = Text(state, "version"), invoiceNumber = "MANUAL-1" }, Ct), 200);
        Assert.Equal("MANUAL-1", Text(edited, "invoiceNumber"));
        // A valid late response from an earlier lease still cannot replace the manual review.
        var valid = await ProcessAsync(fixture, oldLease with { File = oldLease.File with { Name = "valid.pdf" } });
        Assert.NotNull(valid.Result);
        Assert.False(await CompleteAsync(fixture, oldLease, valid));
        var preserved = await ExpectAsync(client.GetAsync(Url(invoice), Ct), 200);
        Assert.Equal("MANUAL-1", Text(preserved, "invoiceNumber"));
        Assert.Equal(Text(edited, "version"), Text(preserved, "version"));
        Assert.Null(await ClaimAsync(fixture));

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InvoiceFlowDbContext>();
        Assert.InRange(await db.ExtractionJobs.CountAsync(Ct), 2, 3);
        Assert.All(await db.ExtractionJobs.ToListAsync(Ct), job => Assert.Equal(ExtractionJobState.Failed, job.State));
        Assert.Empty(await db.ExtractionResults.ToListAsync(Ct));
    }

    private static async Task<JsonElement> FailAsync(PostgresFixture fixture, HttpClient client, JsonElement invoice)
    {
        var lease = Assert.IsType<ExtractionLease>(await ClaimAsync(fixture));
        Assert.True(await CompleteAsync(fixture, lease, await ProcessAsync(fixture, lease)));
        var failed = await ExpectAsync(client.GetAsync(Url(invoice), Ct), 200);
        Assert.Equal("ExtractionFailed", Text(failed, "status"));
        return failed;
    }

    private static async Task<ExtractionLease?> ClaimAsync(PostgresFixture fixture)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IExtractionQueue>().ClaimAsync(Ct);
    }

    private static async Task<ExtractionOutcome> ProcessAsync(PostgresFixture fixture, ExtractionLease lease)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ExtractDocument>().RunAsync(lease, Ct);
    }

    private static async Task<bool> CompleteAsync(PostgresFixture fixture, ExtractionLease lease, ExtractionOutcome outcome)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IExtractionQueue>().CompleteAsync(lease, outcome, Ct);
    }

    private static async Task WithDbAsync(PostgresFixture fixture, Func<InvoiceFlowDbContext, Task<int>> action)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        Assert.Equal(1, await action(scope.ServiceProvider.GetRequiredService<InvoiceFlowDbContext>()));
    }

    private static async Task<HttpClient> SignInAsync(PostgresFixture fixture)
    {
        var client = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await CsrfAsync());
        await ExpectAsync(client.PostAsJsonAsync("/api/auth/login", new
        {
            email = "operator@example.test", password = PostgresFixture.DemoPassword
        }, Ct), 200);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await CsrfAsync());
        return client;

        async Task<string> CsrfAsync() => Text(await ExpectAsync(client.GetAsync("/api/auth/csrf", Ct), 200), "requestToken");
    }

    private static async Task<JsonElement> UploadAsync(HttpClient client, string name, int pages)
    {
        using var builder = new PdfDocumentBuilder();
        for (var index = 0; index < pages; index++)
            builder.AddPage(PageSize.A4);
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new ByteArrayContent(builder.Build()), "file", name);
        return await ExpectAsync(client.PostAsync("/api/invoices", multipart, Ct), 201);
    }

    private static async Task<JsonElement> WaitForAsync(HttpClient client, JsonElement invoice, string status)
    {
        var url = Url(invoice);
        for (var attempt = 0; attempt < 120 && Text(invoice, "status") is "Uploaded" or "Extracting"; attempt++)
        {
            await Task.Delay(100, Ct);
            invoice = await ExpectAsync(client.GetAsync(url, Ct), 200);
        }
        Assert.Equal(status, Text(invoice, "status"));
        return invoice;
    }

    private static async Task<JsonElement> ExpectAsync(Task<HttpResponseMessage> request, int status)
    {
        using var response = await request;
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<JsonElement>(body);
    }

    private static JsonElement Latest(JsonElement invoice) => invoice.GetProperty("latestExtraction");
    private static string Text(JsonElement json, string key) => json.GetProperty(key).GetString()!;
    private static string Url(JsonElement invoice) => "/api/invoices/" + Text(invoice, "id");

    private sealed class ControlledFixture : PostgresFixture
    {
        protected override bool ExtractionWorkerEnabled => false;
    }
}
