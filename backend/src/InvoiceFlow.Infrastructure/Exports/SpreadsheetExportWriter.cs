using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using InvoiceFlow.Application.Exports;

namespace InvoiceFlow.Infrastructure.Exports;

public sealed class SpreadsheetExportWriter : IExportWriter
{
    private static readonly string[] Columns =
        ["SupplierName", "InvoiceNumber", "InvoiceDate", "DueDate", "Currency", "NetAmount", "TaxAmount", "GrossAmount"];

    public byte[] Write(ExportFormat format, IReadOnlyList<ExportRow> rows) =>
        format == ExportFormat.Csv ? Csv(rows) : Xlsx(rows);

    private static byte[] Csv(IReadOnlyList<ExportRow> rows)
    {
        var content = new StringBuilder().AppendJoin(',', Columns).Append("\r\n");
        foreach (var row in rows)
        {
            content.AppendJoin(',', CsvText(row.SupplierName), CsvText(row.InvoiceNumber), Date(row.InvoiceDate),
                row.DueDate is { } due ? Date(due) : "", CsvText(row.Currency), Money(row.NetAmount),
                Money(row.TaxAmount), Money(row.GrossAmount)).Append("\r\n");
        }

        return Encoding.UTF8.GetBytes(content.ToString());
    }

    private static string CsvText(string value)
    {
        var index = 0;
        var hasControlPrefix = false;
        while (index < value.Length && (char.IsWhiteSpace(value[index])
               || char.GetUnicodeCategory(value[index]) == UnicodeCategory.Format))
        {
            hasControlPrefix |= value[index] is '\t' or '\r' or '\n';
            index++;
        }

        if (hasControlPrefix || (index < value.Length && value[index] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠'))
            value = "'" + value;

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static byte[] Xlsx(IReadOnlyList<ExportRow> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Invoices");
        for (var column = 0; column < Columns.Length; column++)
            sheet.Cell(1, column + 1).Value = Columns[column];
        sheet.Range(1, 1, 1, Columns.Length).Style.Font.Bold = true;
        sheet.SheetView.FreezeRows(1);
        sheet.Columns(3, 4).Style.DateFormat.Format = "yyyy-mm-dd";
        sheet.Columns(6, 8).Style.NumberFormat.Format = "0.00";

        var exactMoney = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var line = index + 2;
            sheet.Cell(line, 1).Value = CellText(row.SupplierName);
            sheet.Cell(line, 2).Value = CellText(row.InvoiceNumber);
            sheet.Cell(line, 3).Value = row.InvoiceDate.ToDateTime(TimeOnly.MinValue);
            if (row.DueDate is { } due)
                sheet.Cell(line, 4).Value = due.ToDateTime(TimeOnly.MinValue);
            sheet.Cell(line, 5).Value = CellText(row.Currency);
            sheet.Cell(line, 6).Value = (double)row.NetAmount;
            sheet.Cell(line, 7).Value = (double)row.TaxAmount;
            sheet.Cell(line, 8).Value = (double)row.GrossAmount;
            exactMoney[$"F{line}"] = Money(row.NetAmount);
            exactMoney[$"G{line}"] = Money(row.TaxAmount);
            exactMoney[$"H{line}"] = Money(row.GrossAmount);
        }
        sheet.Column(1).Width = 32;
        sheet.Column(2).Width = 22;
        sheet.Columns(3, 8).Width = 16;

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        output.Position = 0;
        // ClosedXML uses doubles. Write the original decimal representation into the typed numeric cells.
        using (var document = SpreadsheetDocument.Open(output, true))
        {
            var worksheet = document.WorkbookPart!.WorksheetParts.Single().Worksheet;
            foreach (var cell in worksheet.Descendants<Cell>())
            {
                if (cell.CellReference?.Value is { } reference && exactMoney.TryGetValue(reference, out var amount))
                    cell.CellValue = new CellValue(amount);
            }
            worksheet.Save();
        }

        return output.ToArray();
    }

    // ClosedXML treats a leading apostrophe as the quote-prefix marker when assigning a value.
    private static string CellText(string value) => value.StartsWith('\'') ? "'" + value : value;
    private static string Date(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}
