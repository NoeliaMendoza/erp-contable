using System.Globalization;
using ERP.BuildingBlocks.Domain;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Purchases.Models;
using Microsoft.VisualBasic.FileIO;

namespace ERP.Modules.Purchases.Services;

internal static class BankStatementCsv
{
    internal const int MaxLength = 256_000;
    internal const int MaxRows = 1_000;
    private const decimal MaxAmount = 9_999_999_999_999_999.99m;
    private static readonly string[] Header = ["date", "reference", "amount", "description"];

    internal static BankStatementPreview Parse(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv) || csv.Length > MaxLength)
            throw new DomainException("bank_statement_file_invalid", "Adjunte un extracto CSV de hasta 256 000 caracteres.");

        using var parser = new TextFieldParser(new StringReader(csv.TrimStart('\uFEFF')))
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
        };
        parser.SetDelimiters(",");
        ValidateHeader(parser);

        var rows = new List<BankStatementRow>();
        var issues = new List<BankStatementIssue>();
        var seen = new HashSet<(DateOnly Date, string Reference, decimal Amount)>();
        var total = 0;
        while (!parser.EndOfData)
        {
            if (++total > MaxRows)
                throw new DomainException("bank_statement_too_many_rows", "El extracto admite hasta 1000 movimientos.");

            var rowNumber = total + 1;
            var fields = ReadFields(parser);
            if (fields is null || !TryReadRow(fields, rowNumber, out var row))
            {
                issues.Add(new BankStatementIssue(rowNumber, "bank_statement_row_invalid",
                    "Indique fecha AAAA-MM-DD, referencia, monto distinto de cero con hasta dos decimales y descripción."));
                continue;
            }

            if (!seen.Add(Key(row)))
            {
                issues.Add(new BankStatementIssue(rowNumber, "bank_statement_duplicate_in_file",
                    "La fecha, referencia y monto ya aparecen en el extracto."));
                continue;
            }

            rows.Add(row);
        }

        if (total == 0)
            throw new DomainException("bank_statement_file_empty", "El extracto no contiene movimientos.");

        return new BankStatementPreview(total, rows, issues);
    }

    internal static (DateOnly Date, string Reference, decimal Amount) Key(BankStatementRow row) =>
        (row.Date, row.Reference.ToUpperInvariant(), row.Amount);

    private static void ValidateHeader(TextFieldParser parser)
    {
        if (ReadFields(parser) is not { } fields || !fields.SequenceEqual(Header, StringComparer.OrdinalIgnoreCase))
            throw new DomainException("bank_statement_header_invalid", "Use las columnas date,reference,amount,description en ese orden.");
    }

    private static string[]? ReadFields(TextFieldParser parser)
    {
        try
        {
            return parser.ReadFields();
        }
        catch (MalformedLineException)
        {
            return null;
        }
    }

    private static bool TryReadRow(string[] fields, int rowNumber, out BankStatementRow row)
    {
        row = null!;
        if (fields.Length != Header.Length ||
            !DateOnly.TryParseExact(fields[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
            !IsValidText(fields[1], PurchasePaymentDetails.ReferenceMaxLength) ||
            !decimal.TryParse(fields[2], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ||
            amount == 0m || Math.Abs(amount) > MaxAmount || decimal.Round(amount, 2) != amount ||
            !IsValidText(fields[3], PurchaseBankMovement.DescriptionMaxLength))
            return false;

        row = new BankStatementRow(rowNumber, date, fields[1], amount, fields[3]);
        return true;
    }

    private static bool IsValidText(string value, int maxLength) =>
        value.Length <= maxLength && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
}
