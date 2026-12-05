namespace ERP.Tributario.Sri;

/// <summary>Conceptos de tarifa fija para compras a residentes cotejados en la tabla AIR 3.10.</summary>
public static class AtsIncomeWithholdingCatalog
{
    private static readonly DateOnly ValidFrom = new(2026, 8, 6);

    public static decimal? FindRate(string code, DateOnly date)
    {
        if (date < ValidFrom) return null;
        return code switch
        {
            "311" => 3m,
            "312" => 2m,
            "312A" => 1m,
            "312C" => 1.75m,
            _ => null,
        };
    }

    public static AtsIssue? Validate(string code, DateOnly date, decimal basis, decimal rate, decimal withheld)
    {
        const decimal maxAmount = 999_999_999_999.99m;
        var expected = FindRate(code, date);
        if (expected is null)
            return new AtsIssue("ats_income_withholding_code_unsupported", "error", "El código AIR no está habilitado para esa fecha.");
        if (rate != expected)
            return new AtsIssue("ats_income_withholding_rate_invalid", "error", "El porcentaje no coincide con el código AIR registrado en el catálogo.");
        if (basis <= 0 || basis > maxAmount || withheld <= 0 || withheld > maxAmount
            || decimal.Round(basis, 2) != basis || decimal.Round(withheld, 2) != withheld)
            return new AtsIssue("ats_income_withholding_amount_invalid", "error", "Ingrese base y retención positivas con hasta dos decimales.");
        if (decimal.Round(basis * rate / 100m, 2, MidpointRounding.AwayFromZero) != withheld)
            return new AtsIssue("ats_income_withholding_total_mismatch", "error", "El valor retenido no coincide con la base y el porcentaje.");
        return null;
    }
}
