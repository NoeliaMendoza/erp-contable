using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class AtsPaymentMethodsTests
{
    [Theory]
    [InlineData("07", 2016, 8, 31, true)]
    [InlineData("07", 2016, 9, 1, false)]
    [InlineData("16", 2016, 4, 30, false)]
    [InlineData("16", 2016, 5, 1, true)]
    [InlineData("20", 2016, 5, 31, false)]
    [InlineData("20", 2016, 6, 1, true)]
    [InlineData("99", 2026, 12, 5, false)]
    public void Valida_la_vigencia_del_codigo(string code, int year, int month, int day, bool valid) =>
        Assert.Equal(valid, AtsPaymentMethods.IsValid(code, new DateOnly(year, month, day)));

    [Theory]
    [InlineData(19, 1000, null)]
    [InlineData(19, 1000.01, "ats_purchase_payment_method_missing")]
    [InlineData(20, 500, null)]
    [InlineData(20, 500.01, "ats_purchase_payment_method_missing")]
    public void Exige_forma_de_pago_por_encima_del_umbral_vigente(int day, double total, string? expected) =>
        Assert.Equal(expected, AtsPaymentMethods.ValidatePurchase([], new DateOnly(2023, 12, day), (decimal)total)?.Code);

    [Fact]
    public void Admite_varias_formas_vigentes_y_rechaza_duplicados()
    {
        var date = new DateOnly(2026, 12, 5);
        Assert.Null(AtsPaymentMethods.ValidatePurchase(["01", "20"], date, 501m));
        Assert.Equal("ats_purchase_payment_method_duplicate", AtsPaymentMethods.ValidatePurchase(["20", "20"], date, 501m)?.Code);
    }
}
