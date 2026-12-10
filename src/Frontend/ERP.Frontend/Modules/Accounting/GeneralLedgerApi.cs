using System.Globalization;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Accounting;

// Espejo del contrato HTTP del libro mayor (#55); no referencia la implementación del backend.

public sealed record GeneralLedgerMovementItem(
    Guid JournalEntryId,
    DateOnly AccountingDate,
    DateTimeOffset PostedAtUtc,
    string Description,
    string Status,
    string SourceModule,
    string SourceDocumentType,
    Guid SourceDocumentId,
    int LineNumber,
    decimal Debit,
    decimal Credit,
    string? Memo,
    decimal RunningBalance)
{
    public string DateLabel => AccountingDate.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture);

    public string SourceLabel => $"{SourceModule}, {SourceDocumentType}";

    public string OriginLabel => JournalSourceText.Describe(SourceModule, SourceDocumentType);

    public string DebitLabel => Debit == 0m ? string.Empty : Debit.ToString("N2", CultureInfo.CurrentCulture);

    public string CreditLabel => Credit == 0m ? string.Empty : Credit.ToString("N2", CultureInfo.CurrentCulture);

    public string RunningBalanceLabel => RunningBalance.ToString("N2", CultureInfo.CurrentCulture);

    public string MemoLabel => Memo ?? string.Empty;

    /// <summary>Detalle del libro: la glosa del asiento y, si la línea tiene una nota propia, esa nota.</summary>
    public string DetailText => string.IsNullOrWhiteSpace(Memo) || Memo == Description ? Description : $"{Description}, {Memo}";
}

public sealed record GeneralLedgerItem(
    Guid AccountId,
    string Code,
    string Name,
    string Kind,
    string NormalBalance,
    bool AllowsPosting,
    bool IsActive,
    DateOnly From,
    DateOnly To,
    decimal OpeningDebit,
    decimal OpeningCredit,
    decimal OpeningBalance,
    decimal PeriodDebit,
    decimal PeriodCredit,
    decimal ClosingDebit,
    decimal ClosingCredit,
    decimal ClosingBalance,
    PagedResult<GeneralLedgerMovementItem> Movements)
{
    public string AccountHeader => IsActive ? $"{Code} - {Name}" : $"{Code} - {Name} [Inactiva]";

    public string NatureLabel => NormalBalance == "Debit" ? "Deudora" : "Acreedora";

    public string AccountTitle => IsActive ? Name : $"{Name} (inactiva)";

    public string OpeningDateLabel => From.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture);

    public string OpeningBalanceLabel => OpeningBalance.ToString("N2", CultureInfo.CurrentCulture);

    public string PeriodDebitLabel => PeriodDebit.ToString("N2", CultureInfo.CurrentCulture);

    public string PeriodCreditLabel => PeriodCredit.ToString("N2", CultureInfo.CurrentCulture);

    public string ClosingBalanceLabel => ClosingBalance.ToString("N2", CultureInfo.CurrentCulture);
}

public sealed record SourceSaleSummary(Guid Id, string Number, string CustomerName, DateOnly SaleDate, string Status, decimal Total);

public sealed record SourcePurchaseSummary(Guid Id, string Number, string SupplierName, DateOnly PurchaseDate, string Status, decimal TotalCost);

public sealed class GeneralLedgerApi(ErpApiClient api)
{
    public Task<GeneralLedgerItem> GetAsync(
        Guid accountId, DateOnly from, DateOnly to, int page, int pageSize, CancellationToken ct = default)
    {
        var query = $"accountId={accountId:D}"
            + $"&from={from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            + $"&to={to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            + $"&page={page}&pageSize={pageSize}";

        return api.GetAsync<GeneralLedgerItem>("api/v1/accounting/ledger?" + query, ct);
    }

    public Task<SourceSaleSummary> GetSaleSourceAsync(Guid saleId, CancellationToken ct = default) =>
        api.GetAsync<SourceSaleSummary>($"api/v1/sales/{saleId:D}", ct);

    public Task<SourcePurchaseSummary> GetPurchaseSourceAsync(Guid purchaseId, CancellationToken ct = default) =>
        api.GetAsync<SourcePurchaseSummary>($"api/v1/purchases/{purchaseId:D}", ct);
}
