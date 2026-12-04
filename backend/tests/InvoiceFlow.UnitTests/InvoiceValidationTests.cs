using InvoiceFlow.Domain.Invoicing;
using Xunit;

namespace InvoiceFlow.UnitTests;

public sealed class InvoiceValidationTests
{
    private static readonly InvoiceDraft Complete = new(Guid.NewGuid(), "INV-1", new DateOnly(2026, 9, 1),
        new DateOnly(2026, 9, 10), "ILS", 100m, 18m, 118m, [], false, null);

    [Fact]
    public void MissingDiscountSkipsLineFormulaAndMissingTaxSkipsTaxReconciliation()
    {
        var draft = Complete with { ReconcileLineTotals = true, Lines = [new("Items", 1, 100, null, 100, null)] };
        var issues = InvoiceValidation.Check(draft);
        Assert.All(issues, issue => Assert.Equal("warning", issue.Severity));
        Assert.Contains(issues, issue => issue is { Path: "/lines/0", Code: "line_formula_skipped" });
        Assert.Contains(issues, issue => issue is { Path: "/taxAmount", Code: "line_reconciliation_skipped" });
    }

    [Fact]
    public void DueDateAndReconciliationErrorsBlockSubmission()
    {
        var draft = Complete with
        {
            DueDate = new DateOnly(2026, 8, 31),
            ReconcileLineTotals = true,
            Lines = [new("Items", 2, 10, 0, 20, 0)]
        };
        var issues = InvoiceValidation.Check(draft);
        Assert.Contains(issues, issue => issue is { Code: "due_date_before_invoice_date", Severity: "error" });
        Assert.Contains(issues, issue => issue is { Path: "/netAmount", Code: "line_reconciliation_mismatch", Severity: "error" });
        Assert.Contains(issues, issue => issue is { Path: "/taxAmount", Code: "line_reconciliation_mismatch", Severity: "error" });
        Assert.Contains(InvoiceValidation.Check(draft with { ReconcileLineTotals = false }),
            issue => issue is { Path: "/reconciliationComment", Code: "required" });
    }

    [Fact]
    public void ExcessPrecisionInvalidCurrencyAndNonpositiveQuantityCannotBeStored()
    {
        var draft = Complete with
        {
            Currency = "GBP", NetAmount = 100.001m,
            Lines = [new("Items", 0, 12.00001m, -1, 100, null)]
        };
        Assert.Equal(new[] { "/currency", "/netAmount", "/lines/0/quantity", "/lines/0/unitPrice", "/lines/0/discountAmount" },
            InvoiceValidation.StorageIssues(draft).Select(issue => issue.Path));
    }
}
