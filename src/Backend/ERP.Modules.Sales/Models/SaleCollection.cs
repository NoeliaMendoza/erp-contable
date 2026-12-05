using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Sales.Models;

public sealed class SaleCollection : ITenantOwned
{
    internal const int ReferenceMaxLength = 100;
    private SaleCollection() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid SaleId { get; private set; }
    public Guid IdempotencyKey { get; private set; }
    public Guid BankAccountId { get; private set; }
    public Guid JournalEntryId { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal Amount { get; private set; }
    public decimal BalanceAfter { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public Guid? RecordedBy { get; private set; }

    internal static SaleCollection Create(Guid id, Sale sale, Guid key, Guid bankId, DateOnly date, decimal amount,
        decimal balanceAfter, string reference, Guid journalEntryId, Guid? recordedBy) => new()
        {
            Id = id,
            TenantId = sale.TenantId,
            SaleId = sale.Id,
            IdempotencyKey = key,
            BankAccountId = bankId,
            JournalEntryId = journalEntryId,
            Date = date,
            Amount = amount,
            BalanceAfter = balanceAfter,
            Reference = reference,
            RecordedBy = recordedBy,
        };
}
