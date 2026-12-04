using System.Text.Json;
using InvoiceFlow.Application.Extraction;
using InvoiceFlow.Application.Invoicing;

namespace InvoiceFlow.Infrastructure.Extraction;

public sealed class FakeExtractionProvider : IExtractionProvider
{
    public Task<ProviderResponse> ExtractAsync(DocumentFile file, Stream content, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var scenario = Path.GetFileNameWithoutExtension(file.Name);
        var partial = scenario.Equals("fake-partial", StringComparison.OrdinalIgnoreCase);
        var json = scenario.Equals("fake-invalid", StringComparison.OrdinalIgnoreCase)
            ? """{"invoiceNumber": 123}"""
            : JsonSerializer.Serialize(new
            {
                supplierName = partial ? null : "Example Supplies",
                supplierTaxId = (string?)null,
                invoiceNumber = partial ? null : $"FAKE-{file.Sha256[..12]}",
                invoiceDate = partial ? null : "2026-11-20",
                dueDate = (string?)null,
                currency = partial ? null : "ILS",
                netAmount = partial ? (decimal?)null : 100m,
                taxAmount = partial ? (decimal?)null : 18m,
                grossAmount = partial ? (decimal?)null : 118m,
                lines = Array.Empty<object>(),
                uncertainFields = partial ? new[] { "/invoiceNumber", "/grossAmount" } : new[] { "/supplierTaxId", "/dueDate" }
            });
        return Task.FromResult(new ProviderResponse(json, "invoiceflow-fake-v1", "fake-v1"));
    }
}
