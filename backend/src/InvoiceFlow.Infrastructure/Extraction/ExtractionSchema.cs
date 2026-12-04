using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InvoiceFlow.Application.Extraction;
using Json.Schema;

namespace InvoiceFlow.Infrastructure.Extraction;

public sealed class ExtractionSchema : IExtractionValidator
{
    private static readonly string[] TextFields = ["supplierName", "supplierTaxId", "invoiceNumber", "currency"];
    private static readonly string[] DateFields = ["invoiceDate", "dueDate"];
    private static readonly string[] MoneyFields = ["netAmount", "taxAmount", "grossAmount"];
    private static readonly string[] LineAmounts = ["quantity", "unitPrice", "discountAmount", "netAmount", "taxAmount"];
    private static readonly string[] InvoiceFields = [.. TextFields, .. DateFields, .. MoneyFields];
    private static readonly string[] LineFields = ["description", .. LineAmounts];
    private readonly JsonSchema schema;

    public ExtractionSchema()
    {
        using var source = typeof(ExtractionSchema).Assembly.GetManifestResourceStream("InvoiceFlow.ExtractionSchema.json")
            ?? throw new InvalidOperationException("The embedded extraction schema is missing.");
        using var reader = new StreamReader(source);
        var fullSchema = reader.ReadToEnd();
        schema = JsonSchema.FromText(fullSchema);

        var requestSchema = JsonNode.Parse(fullSchema)!.AsObject();
        requestSchema.Remove("$schema");
        ProviderSchema = JsonSerializer.SerializeToElement(requestSchema);
    }

    public string SchemaVersion => "invoice-v1";
    public JsonElement ProviderSchema { get; }

    public string? Validate(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > 128 * 1024)
            return null;

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12, AllowDuplicateProperties = false });
            var invoice = document.RootElement;
            if (!schema.Evaluate(invoice).IsValid)
                return null;

            var lines = invoice.GetProperty("lines");
            var uncertainty = invoice.GetProperty("uncertainFields");
            if (lines.GetArrayLength() > 500 || uncertainty.GetArrayLength() > 3500
                || !TextFields.All(key => ValidText(invoice.GetProperty(key), key == "currency" ? 32 : 200))
                || !DateFields.All(key => ValidDate(invoice.GetProperty(key)))
                || !MoneyFields.All(key => ValidDecimal(invoice.GetProperty(key))))
                return null;

            foreach (var line in lines.EnumerateArray())
            {
                if (!ValidText(line.GetProperty("description"), 1000)
                    || !LineAmounts.All(key => ValidDecimal(line.GetProperty(key))))
                    return null;
            }

            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in uncertainty.EnumerateArray())
            {
                var path = field.GetString()!;
                if (path.Length > 64 || !paths.Add(path) || !ValidPointer(path, lines.GetArrayLength()))
                    return null;
            }

            return invoice.GetRawText();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool ValidText(JsonElement value, int maxLength) =>
        value.ValueKind == JsonValueKind.Null
        || (value.GetString() is { } text && text.Length <= maxLength && !text.Contains('\0'));

    private static bool ValidDate(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null
        || DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool ValidDecimal(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null)
            return true;

        var literal = value.GetRawText().TrimStart('-');
        var exponentIndex = literal.IndexOfAny(['e', 'E']);
        var exponent = 0;
        if (exponentIndex >= 0)
        {
            if (!int.TryParse(literal.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out exponent) || exponent is < -128 or > 128)
                return false;
            literal = literal[..exponentIndex];
        }

        var point = literal.IndexOf('.');
        var scale = (point < 0 ? 0 : literal.Length - point - 1) - exponent;
        var digits = literal.Replace(".", "").AsSpan().TrimStart('0');
        if (digits.Length == 0)
            return true;

        var trailingZeros = digits.Length - digits.TrimEnd('0').Length;
        var trim = Math.Min(Math.Max(scale, 0), trailingZeros);
        digits = digits[..(digits.Length - trim)];
        scale -= trim;

        return scale <= 28 && digits.Length + Math.Max(0, -scale) <= 29
            && UInt128.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var coefficient)
            && coefficient < (UInt128.One << 96) && value.TryGetDecimal(out _);
    }

    private static bool ValidPointer(string path, int lineCount)
    {
        var parts = path.Split('/');
        if (parts is ["", var field])
            return InvoiceFields.Contains(field, StringComparer.Ordinal);
        return parts is ["", "lines", var index, var lineField]
            && int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed >= 0 && parsed < lineCount && parsed.ToString(CultureInfo.InvariantCulture) == index
            && LineFields.Contains(lineField, StringComparer.Ordinal);
    }
}
