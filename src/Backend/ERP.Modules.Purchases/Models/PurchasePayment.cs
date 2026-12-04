using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Purchases.Models;

public sealed class PurchasePayment : ITenantOwned
{
    private PurchasePayment() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid PurchaseId { get; private set; }
    public Guid IdempotencyKey { get; private set; }
    public DateOnly PaymentDate { get; private set; }
    public decimal Amount { get; private set; }
    public decimal BalanceAfter { get; private set; }
    public Guid JournalEntryId { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }

    internal static PurchasePayment Create(Guid id, Purchase purchase, Guid key, DateOnly date, decimal amount,
        decimal balanceAfter, Guid journalEntryId, DateTimeOffset now, Guid? userId) =>
        new()
        {
            Id = id,
            TenantId = purchase.TenantId,
            PurchaseId = purchase.Id,
            IdempotencyKey = key,
            PaymentDate = date,
            Amount = amount,
            BalanceAfter = balanceAfter,
            JournalEntryId = journalEntryId,
            CreatedAtUtc = now,
            CreatedBy = userId,
        };
}
