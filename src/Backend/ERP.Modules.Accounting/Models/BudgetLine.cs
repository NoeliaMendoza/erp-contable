using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Accounting.Models;

/// <summary>Importe planificado por cuenta, mes y centro; null representa «sin centro».</summary>
public sealed class BudgetLine : ITenantOwned
{
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public int Year { get; private set; }
    public int Month { get; private set; }
    public Guid AccountId { get; private set; }
    public Guid? CostCenterId { get; private set; }
    public decimal Amount { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }
    public Guid? UpdatedBy { get; private set; }

    public static BudgetLine Create(Guid tenantId, int year, int month, Guid accountId, Guid? centerId,
        decimal amount, DateTimeOffset now, Guid? actor)
    {
        Validate(year, month, amount);
        return new BudgetLine
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Year = year,
            Month = month,
            AccountId = accountId,
            CostCenterId = centerId,
            Amount = amount,
            CreatedAtUtc = now,
            CreatedBy = actor,
        };
    }

    public void ChangeAmount(decimal amount, DateTimeOffset now, Guid? actor)
    {
        Validate(Year, Month, amount);
        Amount = amount;
        UpdatedAtUtc = now;
        UpdatedBy = actor;
    }

    public static void Validate(int year, int month, decimal amount)
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12)
        {
            throw new DomainException("budget_month_invalid", "Indique un año entre 2000 y 2100 y un mes entre 1 y 12.");
        }

        if (!AccountingMoney.HasValidScale(amount) || amount <= -10000000000000000m || amount >= 10000000000000000m)
        {
            throw new DomainException("budget_amount_invalid", "El importe admite hasta 16 enteros y dos decimales, sin redondeo automático.");
        }
    }
}
