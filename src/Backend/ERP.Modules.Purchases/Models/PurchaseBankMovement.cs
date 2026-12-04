using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Purchases.Models;

public sealed class PurchaseBankMovement : ITenantOwned
{
    internal const int DescriptionMaxLength = 200;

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
