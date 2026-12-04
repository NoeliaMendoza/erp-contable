namespace ERP.Modules.Purchases.Dtos;

public sealed record BankStatementCsvRequest(string Csv);

public sealed record BankStatementRow(int RowNumber, DateOnly Date, string Reference, decimal Amount, string Description);

public sealed record BankStatementIssue(int RowNumber, string Code, string Message);

public sealed record BankStatementPreview(
    int TotalRows, IReadOnlyList<BankStatementRow> AcceptedRows, IReadOnlyList<BankStatementIssue> Issues);

public sealed record BankStatementImportResponse(int ImportedCount, int DuplicateCount);
