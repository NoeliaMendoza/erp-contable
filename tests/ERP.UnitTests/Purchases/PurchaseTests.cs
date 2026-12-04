using ERP.BuildingBlocks.Domain;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Purchases.Models;

namespace ERP.UnitTests.Purchases;

public sealed class PurchaseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Diez_cuadernos_a_tres_dolares_totalizan_treinta_y_generan_clave_estable()
    {
        var id = Guid.NewGuid();
        var purchase = Purchase.Create(id, Tenant, "C-001", Guid.NewGuid(), "Proveedor", new DateOnly(2026, 11, 24),
            Guid.NewGuid(), [new PurchaseLineData(Product(), 10m, 3m)], Now, null);

        Assert.Equal(30m, purchase.TotalCost);
        Assert.Equal($"purchases:receipt:{id:D}", purchase.ReceiptIdempotencyKey);
        Assert.Equal(30m, Assert.Single(purchase.Lines).LineCost);
        Assert.Equal(PurchaseStatus.Draft, purchase.Status);
        Assert.Null(purchase.DueDate);
    }

    [Fact]
    public void Compra_confirmada_es_idempotente_si_se_repite_con_las_mismas_referencias()
    {
        var purchase = Create();
        var movementId = Guid.NewGuid();
        var journalId = Guid.NewGuid();

        purchase.Confirm(movementId, journalId);
        purchase.Confirm(movementId, journalId);

        Assert.Equal(PurchaseStatus.Confirmed, purchase.Status);
        Assert.Equal(movementId, purchase.StockMovementId);
        Assert.Equal(journalId, purchase.JournalEntryId);
    }

    [Fact]
    public void Compra_no_acepta_una_segunda_confirmacion_con_otros_movimientos()
    {
        var purchase = Create();
        purchase.Confirm(Guid.NewGuid(), Guid.NewGuid());

        var error = Assert.Throws<ConflictException>(() => purchase.Confirm(Guid.NewGuid(), Guid.NewGuid()));

        Assert.Equal("purchase_confirmation_conflict", error.Code);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1.12345, 3)]
    [InlineData(1, -1)]
    [InlineData(1, 1.12345)]
    public void Linea_rechaza_cantidad_o_costo_fuera_de_regla(decimal quantity, decimal unitCost)
    {
        Assert.Throws<DomainException>(() => Create([new PurchaseLineData(Product(), quantity, unitCost)]));
    }

    [Fact]
    public void Compra_rechaza_articulos_repetidos()
    {
        var product = Product();
        var error = Assert.Throws<DomainException>(() => Create([
            new PurchaseLineData(product, 1m, 3m),
            new PurchaseLineData(product, 2m, 3m),
        ]));

        Assert.Equal("purchase_duplicate_product", error.Code);
    }

    [Theory]
    [InlineData("", "Proveedor", "purchase_number_invalid")]
    [InlineData("C-TEST", "", "purchase_supplier_invalid")]
    public void Compra_rechaza_datos_obligatorios_vacios(string number, string supplierName, string code)
    {
        var error = Assert.Throws<DomainException>(() =>
            Purchase.Create(Guid.NewGuid(), Tenant, number, Guid.NewGuid(), supplierName,
                new DateOnly(2026, 11, 24), Guid.NewGuid(), [new PurchaseLineData(Product(), 1m, 3m)], Now, null));

        Assert.Equal(code, error.Code);
    }

    [Fact]
    public void Compra_rechaza_un_detalle_vacio_y_un_articulo_inactivo()
    {
        Assert.Equal("purchase_lines_invalid", Assert.Throws<DomainException>(() => Create([])).Code);
        var inactive = Product() with { IsActive = false };
        var error = Assert.Throws<DomainException>(() => Create([new PurchaseLineData(inactive, 1m, 3m)]));
        Assert.Equal("purchase_product_unavailable", error.Code);
    }

    [Fact]
    public void Compra_con_identificadores_incompletos_permanece_en_borrador()
    {
        var purchase = Create();
        var error = Assert.Throws<DomainException>(() => purchase.Confirm(Guid.NewGuid(), Guid.Empty));

        Assert.Equal("purchase_confirmation_invalid", error.Code);
        Assert.Equal(PurchaseStatus.Draft, purchase.Status);
        Assert.Null(purchase.StockMovementId);
        Assert.Null(purchase.JournalEntryId);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(30)]
    public void Compra_a_credito_conserva_el_vencimiento_pactado(int day)
    {
        var dueDate = new DateOnly(2026, 11, day);
        var purchase = Create(dueDate: dueDate);
        purchase.Confirm(Guid.NewGuid(), Guid.NewGuid(), "2.1.01");

        Assert.Equal(dueDate, purchase.DueDate);
        Assert.Equal("2.1.01", purchase.PayableAccountCode);
    }

    [Fact]
    public void Compra_a_credito_rechaza_un_vencimiento_anterior_a_la_compra()
    {
        var error = Assert.Throws<DomainException>(() => Create(dueDate: new DateOnly(2026, 11, 23)));
        Assert.Equal("purchase_due_date_invalid", error.Code);
    }

    [Fact]
    public void Compra_a_credito_requiere_la_cuenta_del_asiento_para_confirmarse()
    {
        var purchase = Create(dueDate: new DateOnly(2026, 11, 30));
        var error = Assert.Throws<DomainException>(() => purchase.Confirm(Guid.NewGuid(), Guid.NewGuid()));
        Assert.Equal("purchase_payable_account_required", error.Code);
        Assert.Equal(PurchaseStatus.Draft, purchase.Status);
    }

    [Fact]
    public void Conciliar_un_egreso_exactamente_coincidente_conserva_la_auditoria()
    {
        var date = new DateOnly(2026, 11, 24);
        var bankId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var movement = PurchaseBankMovement.Create(Tenant, bankId, date, "TR-001", -3m, "Egreso", Now, null);
        var payment = PurchasePayment.Create(Guid.NewGuid(), Create(), Guid.NewGuid(), date, 3m, 0m, Guid.NewGuid(),
            Now, null, PurchasePaymentDetails.Parse("BankTransfer", "TR-001", bankId));

        movement.Reconcile(payment, Now.AddTicks(9), userId);

        Assert.Equal(payment.Id, movement.PurchasePaymentId);
        Assert.Equal(Now, movement.ReconciledAtUtc);
        Assert.Equal(userId, movement.ReconciledBy);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(-2)]
    public void Conciliar_rechaza_ingresos_y_montos_distintos(decimal bankAmount)
    {
        var date = new DateOnly(2026, 11, 24);
        var bankId = Guid.NewGuid();
        var movement = PurchaseBankMovement.Create(Tenant, bankId, date, "TR-001", bankAmount, "Movimiento", Now, null);
        var payment = PurchasePayment.Create(Guid.NewGuid(), Create(), Guid.NewGuid(), date, 3m, 0m, Guid.NewGuid(),
            Now, null, PurchasePaymentDetails.Parse("BankTransfer", "TR-001", bankId));

        var error = Assert.Throws<DomainException>(() => movement.Reconcile(payment, Now, null));

        Assert.Equal("bank_reconciliation_payment_mismatch", error.Code);
        Assert.Null(movement.PurchasePaymentId);
        Assert.Null(movement.ReconciledAtUtc);
    }

    private static Purchase Create(IReadOnlyCollection<PurchaseLineData>? lines = null, DateOnly? dueDate = null) =>
        Purchase.Create(Guid.NewGuid(), Tenant, "C-TEST", Guid.NewGuid(), "Proveedor",
            new DateOnly(2026, 11, 24), Guid.NewGuid(), lines ?? [new PurchaseLineData(Product(), 1m, 3m)], Now, null, dueDate);

    private static ProductSummary Product() => new(Guid.NewGuid(), "CUAD-001", "Cuaderno", false, "UND", true,
        VatTreatment.ZeroRated, true, null, 0m, 3m);
}
