using ERP.BuildingBlocks.Domain;
using ERP.Modules.Accounting.Models;

namespace ERP.UnitTests.Accounting;

public sealed class CostCenterBudgetTests
{
    [Fact]
    public void Centro_normaliza_conserva_identidad_y_audita_cambios_y_baja()
    {
        var actor = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var center = CostCenter.Create(Guid.NewGuid(), " adm-01 ", " Administración ", now, actor);
        Assert.Equal("ADM-01", center.Code);
        Assert.Equal("Administración", center.Name);
        Assert.True(center.IsActive);
        Assert.Equal(actor, center.CreatedBy);
        var id = center.Id;
        center.Update(" adm-02 ", " Oficina ", now.AddMinutes(1), actor);
        center.SetActive(false, now.AddMinutes(2), actor);
        Assert.Equal(id, center.Id);
        Assert.Equal("ADM-02", center.Code);
        Assert.Equal("Oficina", center.Name);
        Assert.False(center.IsActive);
        Assert.Equal(now.AddMinutes(2), center.UpdatedAtUtc);
        Assert.Equal(actor, center.UpdatedBy);
        center.SetActive(true, now.AddMinutes(3), actor);
        Assert.True(center.IsActive);
        Assert.Throws<DomainException>(() => center.Update("!", "Inválido", now, actor));
        Assert.Equal("ADM-02", center.Code);
        Assert.Equal("Oficina", center.Name);
    }

    [Theory]
    [InlineData("", "Nombre", "cost_center_code_invalid")]
    [InlineData("CON ESPACIO", "Nombre", "cost_center_code_invalid")]
    [InlineData("CENTRO", " ", "cost_center_name_invalid")]
    public void Centro_rechaza_datos_invalidos(string code, string name, string expected)
    {
        var error = Assert.Throws<DomainException>(() => CostCenter.Create(Guid.NewGuid(), code, name, DateTimeOffset.UtcNow, null));
        Assert.Equal(expected, error.Code);
    }

    [Theory]
    [InlineData(1999, 1, "budget_month_invalid")]
    [InlineData(2101, 1, "budget_month_invalid")]
    [InlineData(2026, 0, "budget_month_invalid")]
    [InlineData(2026, 13, "budget_month_invalid")]
    public void Presupuesto_rechaza_periodos_imposibles(int year, int month, string expected)
    {
        var error = Assert.Throws<DomainException>(() => BudgetLine.Create(Guid.NewGuid(), year, month,
            Guid.NewGuid(), null, 10m, DateTimeOffset.UtcNow, null));
        Assert.Equal(expected, error.Code);
    }

    [Fact]
    public void Presupuesto_conserva_dimensiones_y_no_redondea_importes_al_actualizar()
    {
        var now = DateTimeOffset.UtcNow;
        var center = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var budget = BudgetLine.Create(Guid.NewGuid(), 2026, 1, Guid.NewGuid(), center, -20.50m, now, actor);
        var id = budget.Id;
        var account = budget.AccountId;
        budget.ChangeAmount(150.25m, now.AddMinutes(1), actor);
        Assert.Equal(id, budget.Id);
        Assert.Equal(account, budget.AccountId);
        Assert.Equal(center, budget.CostCenterId);
        Assert.Equal(2026, budget.Year);
        Assert.Equal(1, budget.Month);
        Assert.Equal(150.25m, budget.Amount);
        Assert.Equal(now, budget.CreatedAtUtc);
        Assert.Equal(actor, budget.UpdatedBy);
        Assert.Equal(now.AddMinutes(1), budget.UpdatedAtUtc);
        Assert.Throws<DomainException>(() => budget.ChangeAmount(1.001m, now, actor));
        Assert.Throws<DomainException>(() => budget.ChangeAmount(10000000000000000m, now, actor));
        Assert.Throws<DomainException>(() => budget.ChangeAmount(-10000000000000000m, now, actor));
        Assert.Equal(150.25m, budget.Amount);
        budget.ChangeAmount(0m, now.AddMinutes(2), actor);
        Assert.Equal(0m, budget.Amount);
    }
}
