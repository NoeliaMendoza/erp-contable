namespace ERP.Tributario.Sri;

/// <summary>Tabla 11 del catálogo ATS. Valida valores declarados sin seleccionar el porcentaje por el contribuyente.</summary>
public static class AtsVatWithholdingCatalog
{
    public static AtsIssue? Validate(string code, DateOnly date, decimal basis, decimal rate, decimal withheld)
    {
        var rule = code switch
        {
            "9" => (new DateOnly(2015, 6, 1), 10m),
            "10" => (new DateOnly(2015, 6, 1), 20m),
            "1" => (new DateOnly(2002, 1, 1), 30m),
            "11" => (new DateOnly(2016, 1, 1), 50m),
            "2" => (new DateOnly(2002, 1, 1), 70m),
            "3" => (new DateOnly(2002, 1, 1), 100m),
            _ => (DateOnly.MaxValue, 0m),
        };
        if (rule.Item2 == 0m || date < rule.Item1)
            return new AtsIssue("ats_vat_withholding_code_invalid", "error", "El código de retención de IVA no está vigente para esa fecha.");
        if (rate != rule.Item2)
            return new AtsIssue("ats_vat_withholding_rate_invalid", "error", "El porcentaje no coincide con el código de retención de IVA.");
        const decimal maxAmount = 999_999_999_999.99m;
        if (basis <= 0 || basis > maxAmount || withheld <= 0 || withheld > maxAmount
            || decimal.Round(basis, 2) != basis || decimal.Round(withheld, 2) != withheld)
            return new AtsIssue("ats_vat_withholding_amount_invalid", "error", "Ingrese el IVA sujeto a retención y el valor retenido con hasta dos decimales.");
        if (decimal.Round(basis * rate / 100m, 2, MidpointRounding.AwayFromZero) != withheld)
            return new AtsIssue("ats_vat_withholding_total_mismatch", "error", "El valor retenido no coincide con el IVA sujeto a retención y el porcentaje.");
        return null;
    }
}
