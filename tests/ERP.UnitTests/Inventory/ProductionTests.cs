using ERP.BuildingBlocks.Domain;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Inventory.Models;

namespace ERP.UnitTests.Inventory;

public sealed class ProductionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Finished = Guid.NewGuid();
    private static readonly Guid Material = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private static ProductionRecipe Recipe(decimal waste = 20m) => ProductionRecipe.Create(Guid.NewGuid(), Tenant,
        Guid.NewGuid(), null, 1, " rec-1 ", " Receta ", Finished, 10m, waste, 10m,
        new ProductionAccounts(" 1.1 ", "1.2", "5.1"), [(Material, 20m)], Now, null);

    [Fact]
    public void Receta_conserva_definicion_al_desactivar_y_presupuesto_incluye_merma()
    {
        var recipe = Recipe();
        Assert.Equal("REC-1", recipe.Code);
        Assert.Equal("1.1", recipe.MaterialsAccount);
        Assert.Equal(25m, ProductionRules.Expected(20m, 10m, recipe.Yield, recipe.WastePercent));
        var order = ProductionOrder.Create(Guid.NewGuid(), recipe, Guid.NewGuid(), new DateOnly(2084, 5, 10), 10m,
            new Dictionary<Guid, decimal> { [Material] = 2m }, Now, null);
        Assert.Equal(25m, Assert.Single(order.Materials).ExpectedQuantity);
        Assert.Equal(50m, order.Materials[0].ExpectedCost);
        Assert.Equal(10m, order.ExpectedOverheadCost);
        recipe.SetActive(false, Now.AddMinutes(1), Tenant);
        Assert.False(recipe.IsActive);
        Assert.Equal(20m, Assert.Single(recipe.Components).Quantity);
        Assert.Equal(Tenant, recipe.StatusChangedBy);
        Assert.Equal(25m, order.Materials[0].ExpectedQuantity);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100)]
    [InlineData(101)]
    public void Receta_rechaza_merma_fuera_de_rango(int waste) => Assert.Throws<DomainException>(() => Recipe(waste));

    [Fact]
    public void Receta_rechaza_componente_duplicado_y_autoconsumo()
    {
        var id = Guid.NewGuid();
        var accounts = new ProductionAccounts("1", "2");
        Assert.Throws<DomainException>(() => ProductionRecipe.Create(id, Tenant, id, null, 1, "R", "Receta", Finished,
            1m, 0m, 0m, accounts, [(Material, 1m), (Material, 2m)], Now, null));
        Assert.Throws<DomainException>(() => ProductionRecipe.Create(id, Tenant, id, null, 1, "R", "Receta", Finished,
            1m, 0m, 0m, accounts, [(Finished, 1m)], Now, null));
        Assert.Throws<DomainException>(() => ProductionRules.Expected(99999999999999m, 99999999999999m, 0.0001m, 99.9999m));
        Assert.Throws<DomainException>(() => ProductionRules.ScaledOverhead(9999999999999999m, 99999999999999m, 0.0001m));
    }

    [Fact]
    public void Orden_terminada_conserva_costos_y_anulacion_solo_agrega_trazas()
    {
        var order = ProductionOrder.Create(Guid.NewGuid(), Recipe(), Guid.NewGuid(), new DateOnly(2084, 5, 10), 10m,
            new Dictionary<Guid, decimal> { [Material] = 2m }, Now, null);
        var consumption = Guid.NewGuid(); var receipt = Guid.NewGuid(); var journal = Guid.NewGuid();
        order.Complete(new DateOnly(2084, 5, 12), 8m, 12m, consumption, receipt, journal,
            new Dictionary<Guid, (decimal, decimal, decimal)> { [Material] = (26m, 2m, 52m) }, "complete", Now, Tenant);
        Assert.Equal(ProductionOrderStatus.Completed, order.Status);
        Assert.Equal(64m, order.TotalCost); Assert.Equal(8m, order.UnitCost);
        Assert.Equal(26m, order.Materials[0].ActualQuantity);
        Assert.Throws<ConflictException>(order.RequireDraft);
        order.Cancel(new DateOnly(2084, 5, 13), " Corregir ", "cancel", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now, Tenant);
        Assert.Equal(ProductionOrderStatus.Cancelled, order.Status);
        Assert.Equal(journal, order.JournalEntryId);
        Assert.Equal(receipt, order.ReceiptMovementId);
        Assert.Equal(consumption, order.ConsumptionMovementId);
        Assert.Equal(64m, order.TotalCost);
        Assert.Equal("Corregir", order.CancellationReason);
        Assert.Throws<DomainException>(() => order.Cancel(new DateOnly(2084, 5, 14), "Otra", "other", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now, null));
    }

    [Fact]
    public void Cierre_invalido_no_deja_costos_ni_trazas_parciales_en_el_borrador()
    {
        var order = ProductionOrder.Create(Guid.NewGuid(), Recipe(), Guid.NewGuid(), new DateOnly(2084, 5, 10), 10m,
            new Dictionary<Guid, decimal> { [Material] = 2m }, Now, null);
        var date = new DateOnly(2084, 5, 12);
        foreach (var actuals in new[]
        {
            new Dictionary<Guid, (decimal, decimal, decimal)> { [Material] = (1m, 2m, 3m) },
            new Dictionary<Guid, (decimal, decimal, decimal)> { [Material] = (0m, 0m, 0m) },
            new Dictionary<Guid, (decimal, decimal, decimal)> { [Guid.NewGuid()] = (1m, 2m, 2m) },
        })
        {
            Assert.Throws<DomainException>(() => order.Complete(date, 1m, 0m, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), actuals, "invalid", Now, null));
            Assert.Equal(ProductionOrderStatus.Draft, order.Status); Assert.Null(order.ActualQuantity); Assert.Null(order.TotalCost);
            Assert.Null(order.JournalEntryId); Assert.Null(order.Materials[0].ActualQuantity);
        }
    }

    [Fact]
    public void Anulacion_sin_motivo_no_modifica_el_cierre()
    {
        var order = ProductionOrder.Create(Guid.NewGuid(), Recipe(), Guid.NewGuid(), new DateOnly(2084, 5, 10), 10m,
            new Dictionary<Guid, decimal> { [Material] = 2m }, Now, null);
        order.Complete(new DateOnly(2084, 5, 12), 1m, 0m, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            new Dictionary<Guid, (decimal, decimal, decimal)> { [Material] = (1m, 2m, 2m) }, "close", Now, null);
        Assert.Throws<DomainException>(() => order.Cancel(new DateOnly(2084, 5, 13), " ", "cancel", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now, null));
        Assert.Equal(ProductionOrderStatus.Completed, order.Status); Assert.Null(order.CancellationDate); Assert.Null(order.ReversalJournalEntryId);
        Assert.Equal(2m, order.TotalCost);
    }

    [Fact]
    public void Entrada_terminada_conserva_valor_exacto_y_reversa_al_costo_historico()
    {
        var balance = StockBalance.Create(Tenant, Finished, Guid.NewGuid());
        var entry = balance.ReceiveProduction(3m, 10m);
        Assert.Equal(3.3333m, entry.UnitCost); Assert.Equal(10m, entry.LineCost);
        balance.Receive(2m, 5m);
        var inverse = balance.ApplyReturn(3m, entry.UnitCost, entry.LineCost, false);
        Assert.Equal(10m, inverse.LineCost);
        Assert.Equal(2m, balance.QuantityOnHand);
        Assert.Equal(5m, balance.AverageCost);
        Assert.Equal(3, balance.LastSequence);
    }

    [Fact]
    public void Entrada_rechaza_precision_que_perderia_valor_y_cantidades_invalidas_sin_cambiar_saldo()
    {
        var balance = StockBalance.Create(Tenant, Finished, Guid.NewGuid());
        Assert.Throws<DomainException>(() => balance.ReceiveProduction(100000m, 0.01m));
        Assert.Equal(0m, balance.QuantityOnHand); Assert.Equal(0, balance.LastSequence);
        Assert.Throws<DomainException>(() => ProductionRules.Quantity(0.00001m));
        Assert.Throws<DomainException>(() => ProductionRules.Money(1.001m));
        Assert.Throws<DomainException>(() => ProductionRules.Money(-1m));
        Assert.Throws<DomainException>(() => ProductionRules.Date(default));
        Assert.Throws<DomainException>(() => ProductionRules.Text(" "));
        Assert.Throws<DomainException>(() => ProductionRules.Accounts(null));
        Assert.Throws<DomainException>(() => ProductionRules.Code("A B"));
        balance.ReceiveProduction(3m, 10m);
        balance.Receive(100000m, 2m);
        var sequence = balance.LastSequence;
        Assert.Throws<DomainException>(() => balance.ApplyReturn(3m, 3.3333m, 10m, false, true));
        Assert.Equal(100003m, balance.QuantityOnHand); Assert.Equal(2m, balance.AverageCost); Assert.Equal(sequence, balance.LastSequence);
    }
}
