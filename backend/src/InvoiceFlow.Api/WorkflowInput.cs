using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Invoicing;

namespace InvoiceFlow.Api;

internal sealed partial class WorkflowInput
{
    private readonly Dictionary<string, JsonElement> fields = new(StringComparer.Ordinal);

    internal WorkflowInput(JsonElement body, params string[] allowed)
    {
        if (body.ValueKind != JsonValueKind.Object)
            throw Invalid("A JSON object is required.");
        foreach (var property in body.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !fields.TryAdd(property.Name, property.Value))
                throw Invalid("The request contains an unknown or repeated field.");
        }
    }

    internal T Value<T>(string key, T fallback, Func<JsonElement, T> read) =>
        fields.TryGetValue(key, out var value) ? read(value) : fallback;

    internal string? Text(string key, string? fallback, int maxLength) =>
        Value(key, fallback, value => ReadText(value, key, maxLength));

    internal string RequiredText(string key, int maxLength) =>
        Text(key, null, maxLength) ?? throw Invalid($"'{key}' is required.");

    internal long Version()
    {
        if (!fields.TryGetValue("version", out var field) || field.ValueKind != JsonValueKind.String
            || field.GetString() is not { Length: <= 19 } text || text.Any(character => character is < '0' or > '9')
            || !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
            throw Invalid("'version' must be a positive integer string.");
        return version;
    }

    internal void RequireChanges(bool versioned)
    {
        if (fields.Count <= (versioned ? 1 : 0))
            throw Invalid("At least one editable field is required.");
    }

    internal static WorkflowInput InvoicePatch(JsonElement body) => new(body, "version", "supplierId", "invoiceNumber",
        "invoiceDate", "dueDate", "currency", "netAmount", "taxAmount", "grossAmount", "lines", "reconcileLineTotals",
        "reconciliationComment");

    internal InvoiceDraft EditInvoice(InvoiceDraft draft) => new(
        Value("supplierId", draft.SupplierId, value => ParseId(ReadScalar(value, "supplierId"), "supplierId")),
        Text("invoiceNumber", draft.InvoiceNumber, 200),
        Value("invoiceDate", draft.InvoiceDate, value => ParseDate(ReadScalar(value, "invoiceDate"), "invoiceDate")),
        Value("dueDate", draft.DueDate, value => ParseDate(ReadScalar(value, "dueDate"), "dueDate")),
        Text("currency", draft.Currency, 32),
        Amount("netAmount", draft.NetAmount), Amount("taxAmount", draft.TaxAmount), Amount("grossAmount", draft.GrossAmount),
        Value("lines", draft.Lines, ReadLines),
        Value("reconcileLineTotals", draft.ReconcileLineTotals, value => value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid("'reconcileLineTotals' must be a boolean.")
        }),
        Text("reconciliationComment", draft.ReconciliationComment, 1000));

    private static InvoiceLine[] ReadLines(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 500)
            throw Invalid("'lines' must be an array of up to 500 objects.");

        return value.EnumerateArray().Select((item, index) =>
        {
            var parsed = new WorkflowInput(item, "description", "quantity", "unitPrice", "discountAmount", "netAmount", "taxAmount");
            var path = $"/lines/{index}";
            return new InvoiceLine(parsed.Text("description", null, 1000), parsed.Amount("quantity", prefix: path),
                parsed.Amount("unitPrice", prefix: path), parsed.Amount("discountAmount", prefix: path),
                parsed.Amount("netAmount", prefix: path), parsed.Amount("taxAmount", prefix: path));
        }).ToArray();
    }

    private decimal? Amount(string key, decimal? fallback = null, string prefix = "") =>
        Value(key, fallback, value =>
        {
            if (value.ValueKind == JsonValueKind.Null)
                return null;
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text
                || text.Length > 100 || !DecimalSyntax().IsMatch(text))
                throw Invalid($"'{key}' must be a decimal string or null.");

            var parts = text.TrimStart('-').Split('.');
            var whole = parts[0].TrimStart('0');
            var fraction = parts.Length == 2 ? parts[1].TrimEnd('0') : "";
            if ((whole + fraction).TrimStart('0').Length > 28 || fraction.Length > 28
                || !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var parsed))
            {
                throw new WorkflowException(WorkflowFailure.Validation, "invoice_validation_failed", "Review the invoice validation issues.")
                {
                    Extensions = new Dictionary<string, object?>
                    {
                        ["errors"] = new[] { new ValidationIssue(prefix + "/" + key, "invalid_amount", "Amount is outside the allowed range or precision.") }
                    }
                };
            }

            return parsed;
        });

    private static string? ReadText(JsonElement value, string key, int maxLength)
    {
        if (value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text
            || text.Any(char.IsControl))
            throw Invalid($"'{key}' must be a text value without control characters.");

        text = text.Trim();
        if (text.Length > maxLength)
            throw Invalid($"'{key}' exceeds {maxLength} characters.");
        return text.Length == 0 ? null : text;
    }

    private static string? ReadScalar(JsonElement value, string key) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        _ => throw Invalid($"'{key}' must be a string or null.")
    };

    internal static Guid Actor(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    internal static Guid? ParseId(string? value, string name) => value is null ? null
        : Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty ? id : throw Invalid($"'{name}' must be a UUID.");

    internal static DateOnly? ParseDate(string? value, string name) => value is null ? null
        : DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : throw Invalid($"'{name}' must be a calendar date (YYYY-MM-DD).");

    internal static DateTimeOffset? ParseUtc(string? value, string name)
    {
        if (value is null)
            return null;
        if (DateTimeOffset.TryParseExact(value, ["yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant) && instant.Offset == TimeSpan.Zero)
            return instant;
        throw Invalid($"'{name}' must be a UTC date or timestamp.");
    }

    internal static PageRequest Page(int? page, int? pageSize)
    {
        var number = page ?? 1;
        var size = pageSize ?? 25;
        if (number < 1 || size is < 1 or > 100 || (long)number * size > int.MaxValue)
            throw Invalid("Use page >= 1 and pageSize from 1 to 100.");
        return new(number, size);
    }

    internal static WorkflowException Invalid(string message) => new(WorkflowFailure.Invalid, "invalid_request", message);

    [GeneratedRegex(@"\A-?[0-9]+(?:\.[0-9]+)?\z")]
    private static partial Regex DecimalSyntax();
}
