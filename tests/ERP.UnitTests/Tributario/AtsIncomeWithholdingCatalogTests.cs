using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class AtsIncomeWithholdingCatalogTests
{
    private static readonly DateOnly ValidDate = new(2026, 8, 6);

    [Theory]
    [InlineData("311", 3)]
    [InlineData("312", 2)]
    [InlineData("312A", 1)]
    [InlineData("312C", 1.75)]
    public void Comprueba_los_codigos_y_su_fecha_de_vigencia(string code, double rate)
    {
        Assert.Null(AtsIncomeWithholdingCatalog.FindRate(code, ValidDate.AddDays(-1)));
        Assert.Null(AtsIncomeWithholdingCatalog.Validate(code, ValidDate, 100m, (decimal)rate, (decimal)rate));
    }

    [Theory]
    [InlineData("310", 2, 2, "ats_income_withholding_code_unsupported")]
    [InlineData("312", 1, 1, "ats_income_withholding_rate_invalid")]
    [InlineData("312", 2, 1.99, "ats_income_withholding_total_mismatch")]
    [InlineData("312", 2, 0, "ats_income_withholding_amount_invalid")]
    public void Bloquea_codigos_sin_regla_y_valores_inconsistentes(string code, double rate, double amount, string issue) =>
        Assert.Equal(issue, AtsIncomeWithholdingCatalog.Validate(code, ValidDate, 100m, (decimal)rate, (decimal)amount)?.Code);
}
