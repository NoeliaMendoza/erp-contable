using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Purchases;

public sealed record CreatePurchaseBankAccount(string Name, string LastFour, string LedgerAccountCode);
public sealed record StatementRow(int RowNumber, DateOnly Date, string Reference, decimal Amount, string Description);
public sealed record StatementIssue(int RowNumber, string Code, string Message);
public sealed record StatementPreview(int TotalRows, IReadOnlyList<StatementRow> AcceptedRows, IReadOnlyList<StatementIssue> Issues);
public sealed record StatementImport(int ImportedCount, int DuplicateCount);
public sealed record BankMovement(Guid Id, DateOnly Date, string Reference, decimal Amount, string Description,
    Guid? PurchasePaymentId, DateTimeOffset? ReconciledAtUtc, string? DiscardReason = null, DateTimeOffset? DiscardedAtUtc = null,
    Guid? JournalEntryId = null, int? JournalLineNumber = null, Guid? CollectionId = null)
{
    public string? JournalLinkLabel => JournalEntryId is { } id ? $"Asiento {id:D}, línea {JournalLineNumber}" : null;

    public bool IsReconciled => ReconciledAtUtc is not null;
    public string KindLabel => Amount > 0 ? "Ingreso" : "Egreso";
}
public sealed record BankJournalCandidate(Guid JournalEntryId, int LineNumber, DateOnly AccountingDate, decimal Amount,
    string Description, string? Memo, string SourceModule, string SourceDocumentType, Guid SourceDocumentId);
public sealed record BankCollectionCandidate(Guid Id, Guid BankAccountId, Guid JournalEntryId, DateOnly Date, decimal Amount, string Reference);
public sealed record PendingBankPayment(Guid Id, Guid PurchaseId, string PurchaseNumber, string SupplierName,
    DateOnly PaymentDate, decimal Amount, string? Reference);
public sealed record TreasuryAccountBalance(Guid? BankId, string Name, string AccountCode, decimal ClosingBalance);
public sealed record BankReconciliationSummary(DateOnly From, DateOnly To, string AccountCode, decimal LedgerOpeningBalance,
    decimal LedgerClosingBalance, decimal LedgerNetMovement, decimal StatementNetMovement, decimal Difference,
    int ReconciledCount, int PendingCount, int DiscardedCount = 0);

public sealed class BankTreasuryApi(ErpApiClient api)
{
    private const string Route = "api/v1/purchase-bank-accounts";

    public Task<IReadOnlyList<PurchaseBankAccount>> ListBanksAsync() =>
        api.GetAsync<IReadOnlyList<PurchaseBankAccount>>($"{Route}/reconciliation");

    public Task<PurchaseBankAccount> CreateBankAsync(CreatePurchaseBankAccount request) =>
        api.SendJsonAsync<PurchaseBankAccount>(HttpMethod.Post, Route, request);

    public Task<StatementPreview> PreviewAsync(Guid bankId, string csv) =>
        api.SendJsonAsync<StatementPreview>(HttpMethod.Post, $"{Route}/{bankId:D}/statements/preview", new { csv });

    public Task<StatementImport> ImportAsync(Guid bankId, string csv) =>
        api.SendJsonAsync<StatementImport>(HttpMethod.Post, $"{Route}/{bankId:D}/statements/import", new { csv });

    public Task<PagedResult<BankMovement>> ListMovementsAsync(Guid bankId, int page, bool reconciled,
        (DateOnly From, DateOnly To)? period = null, bool discarded = false)
    {
        var path = $"{Route}/{bankId:D}/reconciliation/movements?page={page}&reconciled={reconciled.ToString().ToLowerInvariant()}";
        if (discarded) path += "&discarded=true";
        if (period is { } dates) path += FormattableString.Invariant($"&from={dates.From:yyyy-MM-dd}&to={dates.To:yyyy-MM-dd}");
        return api.GetAsync<PagedResult<BankMovement>>(path);
    }

    public Task<IReadOnlyList<TreasuryAccountBalance>> ListBalancesAsync(DateOnly asOf) =>
        api.GetAsync<IReadOnlyList<TreasuryAccountBalance>>(
            FormattableString.Invariant($"api/v1/treasury/account-balances?asOf={asOf:yyyy-MM-dd}"));

    public Task<BankReconciliationSummary> GetSummaryAsync(Guid bankId, DateOnly from, DateOnly to) =>
        api.GetAsync<BankReconciliationSummary>(FormattableString.Invariant(
            $"{Route}/{bankId:D}/reconciliation/summary?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}"));

    public Task<PagedResult<PendingBankPayment>> ListPaymentsAsync(Guid bankId, int page, Guid? movementId = null)
    {
        var path = $"{Route}/{bankId:D}/reconciliation/payments?page={page}";
        if (movementId is { } id) path += $"&movementId={id:D}";
        return api.GetAsync<PagedResult<PendingBankPayment>>(path);
    }

    public Task<BankMovement> MatchAsync(Guid bankId, Guid movementId, Guid paymentId) =>
        api.SendJsonAsync<BankMovement>(HttpMethod.Post,
            $"{Route}/{bankId:D}/reconciliation/movements/{movementId:D}/match", new { paymentId });

    public Task<BankMovement> DiscardAsync(Guid bankId, Guid movementId, string reason) =>
        api.SendJsonAsync<BankMovement>(HttpMethod.Post,
            $"{Route}/{bankId:D}/reconciliation/movements/{movementId:D}/discard", new { reason });

    public Task<PagedResult<BankJournalCandidate>> ListJournalCandidatesAsync(Guid bankId, Guid movementId, int page) =>
        api.GetAsync<PagedResult<BankJournalCandidate>>(
            $"{Route}/{bankId:D}/reconciliation/movements/{movementId:D}/journal-candidates?page={page}");

    public Task<BankMovement> MatchJournalLineAsync(Guid bankId, Guid movementId, Guid journalEntryId, int lineNumber) =>
        api.SendJsonAsync<BankMovement>(HttpMethod.Post,
            $"{Route}/{bankId:D}/reconciliation/movements/{movementId:D}/match-journal-line", new { journalEntryId, lineNumber });

    public Task<PagedResult<BankCollectionCandidate>> ListCollectionCandidatesAsync(Guid bankId, Guid movementId, int page) =>
        api.GetAsync<PagedResult<BankCollectionCandidate>>(
            $"{Route}/{bankId:D}/reconciliation/movements/{movementId:D}/collection-candidates?page={page}");

    public Task<BankMovement> MatchCollectionAsync(Guid bankId, Guid movementId, Guid collectionId) =>
        api.SendJsonAsync<BankMovement>(HttpMethod.Post,
            $"{Route}/{bankId:D}/reconciliation/movements/{movementId:D}/match-collection", new { collectionId });
}
