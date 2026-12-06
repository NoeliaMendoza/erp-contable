using System.Text.Json.Serialization;

namespace ERP.Modules.Purchases.Dtos;

public sealed record BankMovementResponse(
    Guid Id, DateOnly Date, string Reference, decimal Amount, string Description,
    Guid? PurchasePaymentId, DateTimeOffset? ReconciledAtUtc, string? DiscardReason = null, DateTimeOffset? DiscardedAtUtc = null,
    Guid? JournalEntryId = null, int? JournalLineNumber = null, Guid? CollectionId = null);

public sealed record PendingBankPaymentResponse(
    Guid Id, Guid PurchaseId, string PurchaseNumber, string SupplierName,
    DateOnly PaymentDate, decimal Amount, string? Reference);

public sealed record ReconcileBankMovementRequest([property: JsonRequired] Guid PaymentId);
public sealed record ReconcileBankJournalLineRequest([property: JsonRequired] Guid JournalEntryId, [property: JsonRequired] int LineNumber);
public sealed record ReconcileBankCollectionRequest([property: JsonRequired] Guid CollectionId);
public sealed record DiscardBankMovementRequest([property: JsonRequired] string Reason);

public sealed record TreasuryAccountBalanceResponse(Guid? BankId, string Name, string AccountCode, decimal ClosingBalance);

public sealed record BankReconciliationSummaryResponse(
    DateOnly From, DateOnly To, string AccountCode, decimal LedgerOpeningBalance, decimal LedgerClosingBalance,
    decimal LedgerNetMovement, decimal StatementNetMovement, decimal Difference, int ReconciledCount, int PendingCount,
    int DiscardedCount = 0);
