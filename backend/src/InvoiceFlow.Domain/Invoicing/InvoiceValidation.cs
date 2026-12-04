namespace InvoiceFlow.Domain.Invoicing;

public sealed record ValidationIssue(string Path, string Code, string Message, string Severity = "error");

public static class InvoiceValidation
{
    private const decimal MaxAmount = 999_999_999_999_999_999.99m;
    private const decimal MaxUnit = 999_999_999_999_999_999.9999m;

    public static List<ValidationIssue> StorageIssues(InvoiceDraft draft)
    {
        var issues = new List<ValidationIssue>();
        if (draft.Currency is not (null or "ILS" or "USD" or "EUR"))
            issues.Add(new("/currency", "unsupported_currency", "Select ILS, USD or EUR."));

        CheckAmount(issues, "/netAmount", draft.NetAmount);
        CheckAmount(issues, "/taxAmount", draft.TaxAmount);
        CheckAmount(issues, "/grossAmount", draft.GrossAmount);

        for (var index = 0; index < draft.Lines.Length; index++)
        {
            var line = draft.Lines[index];
            var path = $"/lines/{index}";
            CheckAmount(issues, path + "/quantity", line.Quantity, 4, positive: true);
            CheckAmount(issues, path + "/unitPrice", line.UnitPrice, 4);
            CheckAmount(issues, path + "/discountAmount", line.DiscountAmount);
            CheckAmount(issues, path + "/netAmount", line.NetAmount);
            CheckAmount(issues, path + "/taxAmount", line.TaxAmount);
        }

        return issues;
    }

    public static List<ValidationIssue> Check(InvoiceDraft draft)
    {
        var issues = StorageIssues(draft);
        Require("/supplierId", draft.SupplierId);
        Require("/invoiceNumber", draft.InvoiceNumber);
        Require("/invoiceDate", draft.InvoiceDate);
        Require("/currency", draft.Currency);
        Require("/netAmount", draft.NetAmount);
        Require("/taxAmount", draft.TaxAmount);
        Require("/grossAmount", draft.GrossAmount);

        if (issues.Any(issue => issue.Code == "invalid_amount"))
            return issues;

        if (draft.DueDate is null)
            issues.Add(new("/dueDate", "due_date_missing", "No due date was entered.", "warning"));
        if (draft.DueDate < draft.InvoiceDate)
            issues.Add(new("/dueDate", "due_date_before_invoice_date", "Due date must be on or after the invoice date."));
        if (draft.NetAmount is { } net && draft.TaxAmount is { } tax && draft.GrossAmount is { } gross
            && net + tax != gross)
            issues.Add(new("/grossAmount", "total_mismatch", "Net amount plus tax must equal the gross amount."));

        for (var index = 0; index < draft.Lines.Length; index++)
        {
            var line = draft.Lines[index];
            var path = $"/lines/{index}";
            if (line is { Quantity: { } quantity, UnitPrice: { } price })
            {
                // A product beyond decimal's range is also beyond any representable line total.
                if (price > 0 && quantity > (decimal.MaxValue / 10) / Math.Max(1, price))
                {
                    issues.Add(new(path + "/netAmount", "line_total_out_of_range", "The computed line total is too large."));
                    continue;
                }

                var baseAmount = decimal.Round(quantity * price, 2, MidpointRounding.AwayFromZero);
                if (line.DiscountAmount > baseAmount)
                    issues.Add(new(path + "/discountAmount", "discount_exceeds_line", "Discount exceeds the line subtotal."));
                if (line is { DiscountAmount: { } discount, NetAmount: { } lineNet })
                {
                    if (baseAmount - discount != lineNet)
                        issues.Add(new(path + "/netAmount", "line_total_mismatch", "Line net amount differs from quantity times price less discount."));
                    continue;
                }
            }

            issues.Add(new(path, "line_formula_skipped", "Line formula needs quantity, unit price, discount and net amount.", "warning"));
        }

        if (draft.Lines.Length == 0)
        {
            issues.Add(new("/lines", "lines_missing", "No invoice lines were entered.", "warning"));
        }
        else
        {
            if (draft.ReconcileLineTotals)
            {
                Reconcile("/netAmount", draft.NetAmount, draft.Lines.Select(line => line.NetAmount));
                Reconcile("/taxAmount", draft.TaxAmount, draft.Lines.Select(line => line.TaxAmount));
            }
            else if (draft.ReconciliationComment is null)
            {
                issues.Add(new("/reconciliationComment", "required", "Explain why lines cannot be reconciled."));
            }
        }

        return issues;

        void Require(string path, object? value)
        {
            if (value is null)
                issues.Add(new(path, "required", "This field is required."));
        }

        void Reconcile(string path, decimal? expected, IEnumerable<decimal?> amounts)
        {
            var values = amounts.ToArray();
            if (expected is null || values.Any(value => value is null))
                issues.Add(new(path, "line_reconciliation_skipped", "Some amounts are missing for reconciliation.", "warning"));
            else if (values.Sum() != expected)
                issues.Add(new(path, "line_reconciliation_mismatch", "The sum of the line amounts differs from the invoice amount."));
        }
    }

    private static void CheckAmount(List<ValidationIssue> issues, string path, decimal? value, int scale = 2,
        bool positive = false)
    {
        if (value is { } amount && (amount < 0 || (positive && amount == 0)
            || amount > (scale == 2 ? MaxAmount : MaxUnit) || decimal.Round(amount, scale) != amount))
        {
            issues.Add(new(path, "invalid_amount", "Amount is outside the allowed range or precision."));
        }
    }
}
