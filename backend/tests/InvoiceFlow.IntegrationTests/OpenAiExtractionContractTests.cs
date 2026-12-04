using System.Text.Json;
using System.Text.Json.Nodes;
using InvoiceFlow.Application.Extraction;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Infrastructure.Extraction;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace InvoiceFlow.IntegrationTests;

public sealed class OpenAiExtractionContractTests
{
    private const string Sample = """
        {
          "supplierName":"Synthetic Supplies","supplierTaxId":null,"invoiceNumber":"SYN-001",
          "invoiceDate":"2026-11-20","dueDate":null,"currency":"ILS",
          "netAmount":100,"taxAmount":18,"grossAmount":118,
          "lines":[{"description":"Paper","quantity":1,"unitPrice":100,"discountAmount":null,"netAmount":100,"taxAmount":18}],
          "uncertainFields":["/dueDate","/lines/0/discountAmount"]
        }
        """;

    [Theory]
    [InlineData("application/pdf", "input_file", "file_data")]
    [InlineData("image/jpeg", "input_image", "image_url")]
    [InlineData("image/png", "input_image", "image_url")]
    public async Task SendsStrictStructuredOutputAndExtractsMessageFromResponses(string mime, string inputType, string dataProperty)
    {
        var bytes = "synthetic"u8.ToArray();
        await using var server = await ServerAsync(async context =>
        {
            Assert.Equal("/v1/responses", context.Request.Path.Value);
            Assert.Equal("POST", context.Request.Method);
            Assert.Equal("Bearer synthetic-test-key", context.Request.Headers.Authorization.ToString());
            using var request = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var payload = request.RootElement;
            Assert.Equal(OpenAiExtractionOptions.DefaultModel, payload.GetProperty("model").GetString());
            Assert.False(payload.GetProperty("store").GetBoolean());
            Assert.False(payload.TryGetProperty("tools", out _));
            Assert.Equal(4096, payload.GetProperty("max_output_tokens").GetInt32());
            Assert.Contains("untrusted data", payload.GetProperty("instructions").GetString());
            var input = payload.GetProperty("input")[0].GetProperty("content")[0];
            Assert.Equal(inputType, input.GetProperty("type").GetString());
            Assert.Equal($"data:{mime};base64,{Convert.ToBase64String(bytes)}", input.GetProperty(dataProperty).GetString());
            if (inputType == "input_file")
                Assert.Equal("invoice.pdf", input.GetProperty("filename").GetString());
            var format = payload.GetProperty("text").GetProperty("format");
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            Assert.True(format.GetProperty("strict").GetBoolean());
            var schema = format.GetProperty("schema");
            Assert.False(schema.TryGetProperty("$schema", out _));
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            await context.Response.WriteAsJsonAsync(new
            {
                status = "completed", model = OpenAiExtractionOptions.DefaultModel,
                output = new object[]
                {
                    new { type = "reasoning" },
                    new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = Sample } } }
                },
                usage = new { input_tokens = 240, output_tokens = 120 }
            }, context.RequestAborted);
        });

        using var client = Client(server);
        var validator = new ExtractionSchema();
        var provider = new OpenAiExtractionProvider(client, validator,
            new("synthetic-test-key", OpenAiExtractionOptions.DefaultModel));
        var output = await provider.ExtractAsync(File(mime, bytes), new MemoryStream(bytes), TestContext.Current.CancellationToken);
        Assert.NotNull(validator.Validate(output.Json));
        Assert.Equal(OpenAiExtractionOptions.DefaultModel, output.Model);
        Assert.Equal(240, output.InputTokens);
        Assert.Equal(120, output.OutputTokens);
        Assert.Equal("openai-v1", output.PromptVersion);
    }

    [Theory]
    [InlineData(429, "provider_rate_limited", true)]
    [InlineData(503, "provider_unavailable", true)]
    [InlineData(401, "provider_rejected_request", false)]
    public async Task MapsHttpErrorsAndHonorsRetryAfter(int status, string code, bool retryable)
    {
        await using var server = await ServerAsync(context =>
        {
            context.Response.StatusCode = status;
            context.Response.Headers.RetryAfter = "47";
            return context.Response.WriteAsync("Untrusted provider diagnostics", context.RequestAborted);
        });
        using var client = Client(server);
        var failure = await FailedCallAsync(client);
        Assert.Equal(code, failure.Code);
        Assert.Equal(retryable, failure.Retryable);
        Assert.Equal(retryable ? TimeSpan.FromSeconds(47) : (TimeSpan?)null, failure.RetryAfter);
    }

    [Theory]
    [InlineData("""{"status":"incomplete","output":[]}""", "provider_incomplete")]
    [InlineData("""{"status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"refusal","refusal":"Hidden reason"}]}]}""", "provider_refused")]
    [InlineData("""{"status":"completed","output":[{"type":"message","role":"assistant","content":[]}]}""", "invalid_extraction_response")]
    public async Task DistinguishesRefusalsTruncationAndMalformedResponses(string envelope, string code)
    {
        await using var server = await ServerAsync(context => context.Response.WriteAsync(envelope, context.RequestAborted));
        using var client = Client(server);
        var failure = await FailedCallAsync(client);
        Assert.Equal(code, failure.Code);
        Assert.False(failure.Retryable);
    }

    [Fact]
    public void ValidatorRequiresSchemaAndChecksDatesNumericPrecisionAndPointerTargets()
    {
        var validator = new ExtractionSchema();
        var partial = JsonNode.Parse(Sample)!.AsObject();
        partial["invoiceNumber"] = null;
        partial["netAmount"] = null;
        Assert.NotNull(validator.Validate(partial.ToJsonString()));

        partial.Remove("dueDate");
        Assert.Null(validator.Validate(partial.ToJsonString()));
        Assert.Null(validator.Validate(Sample.Replace("2026-11-20", "2026-02-30")));
        Assert.Null(validator.Validate(Sample.Replace("/lines/0/discountAmount", "/lines/1/discountAmount")));
        Assert.Null(validator.Validate(Sample.Replace("\"netAmount\":100", "\"netAmount\":1e-31")));
        Assert.Null(validator.Validate(Sample.Replace("\"taxAmount\":18", "\"newField\":true,\"taxAmount\":18")));
        Assert.Null(validator.Validate(Sample.Replace("\"taxAmount\":18", "\"taxAmount\":18,\"taxAmount\":0")));
    }

    private static async Task<ExtractionFailure> FailedCallAsync(HttpClient client)
    {
        var bytes = "synthetic"u8.ToArray();
        var provider = new OpenAiExtractionProvider(client, new ExtractionSchema(),
            new("synthetic-test-key", OpenAiExtractionOptions.DefaultModel));
        var exception = await Assert.ThrowsAsync<ExtractionProviderException>(() => provider.ExtractAsync(
            File("application/pdf", bytes), new MemoryStream(bytes), TestContext.Current.CancellationToken));
        return exception.Failure;
    }

    private static async Task<WebApplication> ServerAsync(RequestDelegate handler)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.Run(handler);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private static HttpClient Client(WebApplication server)
    {
        var client = server.GetTestClient();
        client.BaseAddress = new Uri("http://localhost/v1/");
        return client;
    }

    private static DocumentFile File(string mime, byte[] content) =>
        new(Guid.NewGuid(), "synthetic", mime, content.Length, new string('A', 64));
}
