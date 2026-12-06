using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Purchases.Models;

public sealed class PurchaseBankAccount : ITenantOwned
{
    public const int NameMaxLength = 100;
    public const int LedgerCodeMaxLength = 40;

    private PurchaseBankAccount() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string LastFour { get; private set; } = string.Empty;
    public string LedgerAccountCode { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }

    internal static PurchaseBankAccount Create(Guid tenantId, string? name, string? lastFour, string? ledgerAccountCode)
    {
        name = name?.Trim();
        lastFour = lastFour?.Trim();
        ledgerAccountCode = ledgerAccountCode?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(name) || name.Length > NameMaxLength)
            throw new DomainException("purchase_bank_name_invalid", "Indique el nombre de la cuenta bancaria, de hasta 100 caracteres.");
        if (lastFour is not { Length: 4 } || !lastFour.All(char.IsAsciiDigit))
            throw new DomainException("purchase_bank_last_four_invalid", "Indique los últimos cuatro dígitos de la cuenta.");
        if (string.IsNullOrWhiteSpace(ledgerAccountCode) || ledgerAccountCode.Length > LedgerCodeMaxLength)
            throw new DomainException("purchase_bank_ledger_code_invalid", "Indique el código de la cuenta contable del banco.");

        return new PurchaseBankAccount
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Name = name,
            LastFour = lastFour,
            LedgerAccountCode = ledgerAccountCode,
            IsActive = true,
        };
    }

    internal void SetActive(bool isActive) => IsActive = isActive;
}
