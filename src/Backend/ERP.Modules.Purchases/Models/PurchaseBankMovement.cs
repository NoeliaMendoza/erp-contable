using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Purchases.Models;

public sealed class PurchaseBankMovement : ITenantOwned
{
    internal const int DescriptionMaxLength = 200;
    internal const int DiscardReasonMaxLength = 250;

    private PurchaseBankMovement() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid BankAccountId { get; private set; }
    public DateOnly Date { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public string ReferenceKey { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public DateTimeOffset ImportedAtUtc { get; private set; }
    public Guid? ImportedBy { get; private set; }
    public Guid? PurchasePaymentId { get; private set; }
    public Guid? JournalEntryId { get; private set; }
    public int? JournalLineNumber { get; private set; }
    public DateTimeOffset? ReconciledAtUtc { get; private set; }
    public Guid? ReconciledBy { get; private set; }
    public string? DiscardReason { get; private set; }
    public DateTimeOffset? DiscardedAtUtc { get; private set; }
    public Guid? DiscardedBy { get; private set; }

    internal void Discard(string reason, DateTimeOffset now, Guid? userId)
    {
        DiscardReason = reason;
        DiscardedAtUtc = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        DiscardedBy = userId;
    }

    internal void Reconcile(PurchasePayment payment, DateTimeOffset now, Guid? userId)
    {
        if (payment.TenantId != TenantId || payment.BankAccountId != BankAccountId
            || payment.Method != PurchasePaymentMethod.BankTransfer || Amount != -payment.Amount)
            throw new DomainException("bank_reconciliation_payment_mismatch",
                "El pago debe ser una transferencia de la misma cuenta bancaria y coincidir con el importe del débito.");

        PurchasePaymentId = payment.Id;
        SetReconciliationAudit(now, userId);
    }

    internal void ReconcileJournalLine(Guid journalEntryId, int lineNumber, DateTimeOffset now, Guid? userId)
    {
        JournalEntryId = journalEntryId;
        JournalLineNumber = lineNumber;
        SetReconciliationAudit(now, userId);
    }

    private void SetReconciliationAudit(DateTimeOffset now, Guid? userId)
    {
        ReconciledAtUtc = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        ReconciledBy = userId;
    }

    internal static PurchaseBankMovement Create(Guid tenantId, Guid bankAccountId, DateOnly date, string reference,
        decimal amount, string description, DateTimeOffset importedAtUtc, Guid? importedBy) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            BankAccountId = bankAccountId,
            Date = date,
            Reference = reference,
            ReferenceKey = reference.ToUpperInvariant(),
            Amount = amount,
            Description = description,
            ImportedAtUtc = importedAtUtc,
            ImportedBy = importedBy,
        };
}
