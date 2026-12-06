using ERP.BuildingBlocks.Domain;
using ERP.Modules.Accounting.Models;

namespace ERP.UnitTests.Accounting;

public sealed class FixedAssetTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Depreciacion_lineal_usa_costo_menos_residual_y_redondea_a_centavos()
    {
        var asset = Create(cost: 12_000m, residual: 1_200m, usefulLife: 36);

        Assert.Equal(10_800m, asset.DepreciableAmount);
        Assert.Equal(300m, asset.MonthlyDepreciation);
    }

    [Fact]
    public void Terreno_solo_admite_vida_util_cero_y_no_se_deprecia()
    {
        var land = Create(isLand: true, usefulLife: 0);

        Assert.Equal(0m, land.MonthlyDepreciation);
        Assert.Throws<DomainException>(() => Create(isLand: true, usefulLife: 120));
    }

    [Fact]
    public void Residual_no_puede_superar_costo_ni_haber_importes_con_mas_de_dos_decimales()
    {
        Assert.Throws<DomainException>(() => Create(cost: 100m, residual: 101m));
        Assert.Throws<DomainException>(() => Create(cost: 100.001m));
    }

    [Theory]
    [InlineData(" bad code! ")]
    [InlineData("")]
    public void Codigo_invalido_se_rechaza(string code)
    {
        Assert.Throws<DomainException>(() => Create(code: code));
    }

    private static FixedAsset Create(string code = "EQ-01", bool isLand = false, decimal cost = 1_000m,
        decimal residual = 100m, int usefulLife = 12) =>
        FixedAsset.Create(Guid.NewGuid(), code, "Equipo de prueba", isLand, new DateOnly(2026, 1, 15),
            cost, residual, usefulLife, "1501", "1591", "5101", "7101", "6101", null, Now, null);
}
