using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Accounting.Models;

public sealed class FixedAsset : ITenantOwned
{
    public const int CodeMaxLength = 40;
    public const int DescriptionMaxLength = 240;

    private FixedAsset() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public bool IsLand { get; private set; }
    public DateOnly AcquisitionDate { get; private set; }
    public decimal AcquisitionCost { get; private set; }
    public decimal ResidualValue { get; private set; }
    public int UsefulLifeMonths { get; private set; }
    public string AssetAccountCode { get; private set; } = string.Empty;
    public string AccumulatedDepreciationAccountCode { get; private set; } = string.Empty;
    public string DepreciationExpenseAccountCode { get; private set; } = string.Empty;
    public string DisposalGainAccountCode { get; private set; } = string.Empty;
    public string DisposalLossAccountCode { get; private set; } = string.Empty;
    public Guid? CostCenterId { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }

    public decimal DepreciableAmount => AcquisitionCost - ResidualValue;
    public decimal MonthlyDepreciation => UsefulLifeMonths == 0 ? 0m : decimal.Round(DepreciableAmount / UsefulLifeMonths, 2, MidpointRounding.AwayFromZero);

    public static FixedAsset Create(Guid tenantId, string? code, string? description, bool isLand,
        DateOnly acquisitionDate, decimal acquisitionCost, decimal residualValue, int usefulLifeMonths,
        string? assetAccountCode, string? accumulatedDepreciationAccountCode, string? depreciationExpenseAccountCode,
        string? disposalGainAccountCode, string? disposalLossAccountCode, Guid? costCenterId,
        DateTimeOffset nowUtc, Guid? userId)
    {
        var normalizedCode = (code ?? string.Empty).Trim().ToUpperInvariant();
        var label = (description ?? string.Empty).Trim();
        if (normalizedCode.Length is 0 or > CodeMaxLength || !normalizedCode.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            throw new DomainException("fixed_asset_code_invalid", "El código admite de 1 a 40 letras, números, puntos, guiones o guiones bajos.");
        if (label.Length is 0 or > DescriptionMaxLength)
            throw new DomainException("fixed_asset_description_invalid", "La descripción admite de 1 a 240 caracteres.");
        if (acquisitionDate == default || acquisitionDate.Year is < 1900 or > 2100)
            throw new DomainException("fixed_asset_date_invalid", "La fecha de adquisición no es válida.");
        if (acquisitionCost <= 0m || !AccountingMoney.HasValidScale(acquisitionCost)
            || residualValue < 0m || !AccountingMoney.HasValidScale(residualValue) || residualValue > acquisitionCost)
            throw new DomainException("fixed_asset_amount_invalid", "El costo debe ser positivo y el valor residual debe estar entre cero y el costo (máximo dos decimales).");
        if (isLand && usefulLifeMonths != 0 || !isLand && usefulLifeMonths is < 1 or > 1200)
            throw new DomainException("fixed_asset_life_invalid", "Los terrenos no se deprecian (vida útil cero); los demás activos requieren de 1 a 1200 meses.");
        if (costCenterId == Guid.Empty)
            throw new DomainException("fixed_asset_cost_center_invalid", "El centro de costo debe ser válido o quedar vacío.");

        return new FixedAsset
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Code = normalizedCode,
            Description = label,
            IsLand = isLand,
            AcquisitionDate = acquisitionDate,
            AcquisitionCost = acquisitionCost,
            ResidualValue = residualValue,
            UsefulLifeMonths = usefulLifeMonths,
            AssetAccountCode = Account.NormalizeCode(assetAccountCode),
            AccumulatedDepreciationAccountCode = Account.NormalizeCode(accumulatedDepreciationAccountCode),
            DepreciationExpenseAccountCode = Account.NormalizeCode(depreciationExpenseAccountCode),
            DisposalGainAccountCode = Account.NormalizeCode(disposalGainAccountCode),
            DisposalLossAccountCode = Account.NormalizeCode(disposalLossAccountCode),
            CostCenterId = costCenterId,
            CreatedAtUtc = nowUtc,
            CreatedBy = userId,
        };
    }
}
