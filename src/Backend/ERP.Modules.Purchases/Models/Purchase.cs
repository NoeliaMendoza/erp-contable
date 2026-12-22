using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Modules.Inventory.Contracts;

namespace ERP.Modules.Purchases.Models;

public enum PurchaseStatus
{
    Draft = 1,
    Confirmed = 2,
}

/// <summary>Compra de una empresa. El documento confirmado conserva las condiciones pactadas.</summary>
public sealed class Purchase : ITenantOwned
{
    private readonly List<PurchaseLine> _lines = [];

    private Purchase() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Number { get; private set; } = string.Empty;
    public Guid SupplierId { get; private set; }
    public string SupplierName { get; private set; } = string.Empty;
    public DateOnly PurchaseDate { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public string? PayableAccountCode { get; private set; }
    public Guid WarehouseId { get; private set; }
    public PurchaseStatus Status { get; private set; }
    public decimal TotalCost { get; private set; }
    public PurchaseFiscalDocument? FiscalDocument { get; private set; }
    public Guid? StockMovementId { get; private set; }
    public Guid? JournalEntryId { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public IReadOnlyList<PurchaseLine> Lines => _lines;

    public string ReceiptIdempotencyKey => $"purchases:receipt:{Id:D}";

    public static Purchase Create(Guid id, Guid tenantId, string number, Guid supplierId, string supplierName,
        DateOnly purchaseDate, Guid warehouseId, IReadOnlyCollection<PurchaseLineData> lines,
        DateTimeOffset nowUtc, Guid? userId, DateOnly? dueDate = null, PurchaseFiscalDocument? fiscalDocument = null)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || supplierId == Guid.Empty || warehouseId == Guid.Empty)
            throw new DomainException("purchase_identity_invalid", "La compra, empresa, proveedor y bodega deben ser válidos.");
        if (string.IsNullOrWhiteSpace(number) || number.Trim().Length > 30)
            throw new DomainException("purchase_number_invalid", "El número de compra es obligatorio y admite máximo 30 caracteres.");
        if (string.IsNullOrWhiteSpace(supplierName) || supplierName.Trim().Length > 200)
            throw new DomainException("purchase_supplier_invalid", "El proveedor debe tener un nombre válido.");
        if (dueDate is { } due && due < purchaseDate)
            throw new DomainException("purchase_due_date_invalid", "El vencimiento no puede ser anterior a la fecha de compra.");
        if (lines is null || lines.Count == 0 || lines.Any(line => line is null))
            throw new DomainException("purchase_lines_invalid", "La compra debe incluir al menos un artículo.");
        if (lines.Select(line => line.Product.ProductId).Distinct().Count() != lines.Count)
            throw new DomainException("purchase_duplicate_product", "Cada artículo debe aparecer una sola vez en la compra.");

        var purchase = new Purchase
        {
            Id = id,
            TenantId = tenantId,
            Number = number.Trim(),
            SupplierId = supplierId,
            SupplierName = supplierName.Trim(),
            PurchaseDate = purchaseDate,
            DueDate = dueDate,
            FiscalDocument = fiscalDocument,
            WarehouseId = warehouseId,
            Status = PurchaseStatus.Draft,
            CreatedAtUtc = nowUtc,
            CreatedBy = userId,
        };

        foreach (var line in lines)
        {
            if (!line.Product.IsActive || !line.Product.TracksInventory)
                throw new DomainException("purchase_product_unavailable", "Solo se pueden comprar artículos activos que controlan inventario.");

            var purchaseLine = PurchaseLine.Create(tenantId, id, line.Product, line.Quantity, line.UnitCost, line.Lots, line.SerialNumbers);
            purchase._lines.Add(purchaseLine);
            purchase.TotalCost += purchaseLine.LineCost;
        }

        purchase.TotalCost = decimal.Round(purchase.TotalCost, 2, MidpointRounding.AwayFromZero);
        return purchase;
    }

    public void Confirm(Guid stockMovementId, Guid journalEntryId, string? payableAccountCode = null)
    {
        if (Status == PurchaseStatus.Confirmed)
        {
            if (StockMovementId != stockMovementId || JournalEntryId != journalEntryId || PayableAccountCode != payableAccountCode)
                throw new ConflictException("purchase_confirmation_conflict", "La compra ya fue confirmada con otros movimientos.");
            return;
        }

        if (_lines.Count == 0 || stockMovementId == Guid.Empty || journalEntryId == Guid.Empty)
            throw new DomainException("purchase_confirmation_invalid", "La compra requiere líneas, movimiento de inventario y asiento contable.");
        if (DueDate.HasValue && string.IsNullOrWhiteSpace(payableAccountCode))
            throw new DomainException("purchase_payable_account_required", "La compra a crédito requiere una cuenta por pagar.");

        StockMovementId = stockMovementId;
        JournalEntryId = journalEntryId;
        PayableAccountCode = payableAccountCode;
        Status = PurchaseStatus.Confirmed;
    }

    public void CompleteFiscalDocument(PurchaseFiscalDocument fiscalDocument)
    {
        if (Status != PurchaseStatus.Confirmed)
        {
            throw new DomainException("purchase_fiscal_document_requires_confirmed_purchase",
                "Complete los datos fiscales de una compra confirmada.");
        }
        if (FiscalDocument is not null)
        {
            throw new ConflictException("purchase_fiscal_document_already_registered",
                "La compra ya tiene un comprobante fiscal registrado.");
        }

        FiscalDocument = fiscalDocument ?? throw new DomainException("purchase_fiscal_document_required",
            "Indique los datos del comprobante fiscal.");
    }
}

public sealed class PurchaseLine : ITenantOwned
{
    private readonly List<PurchaseLineLot> _lots = [];
    private readonly List<PurchaseLineSerial> _serials = [];

    private PurchaseLine() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid PurchaseId { get; private set; }
    public Guid ProductId { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string UnitCode { get; private set; } = string.Empty;
    public decimal Quantity { get; private set; }
    public decimal UnitCost { get; private set; }
    public decimal LineCost { get; private set; }
    public IReadOnlyList<PurchaseLineLot> Lots => _lots;
    public IReadOnlyList<PurchaseLineSerial> Serials => _serials;

    internal static PurchaseLine Create(
        Guid tenantId,
        Guid purchaseId,
        ProductSummary product,
        decimal quantity,
        decimal unitCost,
        IReadOnlyList<InventoryLotAllocation>? lots = null,
        IReadOnlyList<string>? serialNumbers = null)
    {
        if (quantity <= 0 || decimal.Round(quantity, 4) != quantity)
            throw new DomainException("purchase_quantity_invalid", "La cantidad debe ser mayor que cero y admite máximo 4 decimales.");
        if (unitCost < 0 || decimal.Round(unitCost, 4) != unitCost)
            throw new DomainException("purchase_unit_cost_invalid", "El costo unitario no puede ser negativo y admite máximo 4 decimales.");

        var line = new PurchaseLine
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PurchaseId = purchaseId,
            ProductId = product.ProductId,
            Code = product.Code,
            Name = product.Name,
            UnitCode = product.UnitCode,
            Quantity = quantity,
            UnitCost = unitCost,
            LineCost = decimal.Round(quantity * unitCost, 2, MidpointRounding.AwayFromZero),
        };

        line.ConfigureTraceability(product.TrackingMode, lots, serialNumbers);
        return line;
    }

    private void ConfigureTraceability(
        InventoryTrackingMode mode,
        IReadOnlyList<InventoryLotAllocation>? lots,
        IReadOnlyList<string>? serialNumbers)
    {
        switch (mode)
        {
            case InventoryTrackingMode.None:
                if (lots is { Count: > 0 } || serialNumbers is { Count: > 0 })
                    throw new DomainException("inventory_tracking_not_enabled", "El artículo no tiene configurada trazabilidad por lote ni por serie.");
                return;

            case InventoryTrackingMode.Lot:
                if (serialNumbers is { Count: > 0 })
                    throw new DomainException("inventory_serial_not_enabled", "El artículo controla lotes, no números de serie.");
                if (lots is not { Count: > 0 })
                    throw new DomainException("inventory_lot_required", $"Indique al menos un lote y vencimiento para '{Name}'.");

                var seenLots = new HashSet<string>(StringComparer.Ordinal);
                var lotTotal = 0m;
                foreach (var lot in lots)
                {
                    var normalizedCode = NormalizeCode(lot?.LotCode, 40, "inventory_lot_code_invalid", "código de lote");
                    if (!seenLots.Add(normalizedCode))
                        throw new DomainException("inventory_duplicate_lot", $"El lote '{normalizedCode}' está repetido en la compra.");
                    if (lot!.ExpirationDate is not { } exp || exp == default)
                        throw new DomainException("inventory_lot_expiration_required", $"Indique la fecha de vencimiento del lote '{normalizedCode}'.");
                    if (lot.Quantity <= 0m || decimal.Round(lot.Quantity, 4) != lot.Quantity)
                        throw new DomainException("inventory_quantity_invalid", "La cantidad del lote debe ser positiva y de hasta 4 decimales.");

                    lotTotal += lot.Quantity;
                    _lots.Add(PurchaseLineLot.Create(TenantId, PurchaseId, Id, normalizedCode, exp, lot.Quantity));
                }

                if (lotTotal != Quantity)
                    throw new DomainException("inventory_lot_quantity_mismatch", "La suma de los lotes debe coincidir con la cantidad de la línea.");
                return;

            case InventoryTrackingMode.Serial:
                if (lots is { Count: > 0 })
                    throw new DomainException("inventory_lot_not_enabled", "El artículo controla números de serie, no lotes.");
                if (decimal.Truncate(Quantity) != Quantity || Quantity < 1m)
                    throw new DomainException("inventory_serial_quantity_invalid", "Los artículos serializados requieren cantidades enteras positivas.");

                var expectedCount = (int)Quantity;
                if (serialNumbers is null || serialNumbers.Count != expectedCount)
                    throw new DomainException("inventory_serial_count_mismatch", $"Debe indicar exactamente {expectedCount} números de serie para '{Name}'.");

                var seenSerials = new HashSet<string>(StringComparer.Ordinal);
                foreach (var sn in serialNumbers)
                {
                    var normalizedSerial = NormalizeCode(sn, 60, "inventory_serial_invalid", "número de serie");
                    if (!seenSerials.Add(normalizedSerial))
                        throw new ConflictException("inventory_serial_duplicated", $"El número de serie '{normalizedSerial}' está repetido en la recepción.");
                    _serials.Add(PurchaseLineSerial.Create(TenantId, PurchaseId, Id, normalizedSerial));
                }

                return;
        }
    }

    internal static string NormalizeCode(string? value, int maxLength, string errorCode, string label)
    {
        var normalized = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length == 0 || normalized.Length > maxLength
            || !normalized.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' or '/'))
        {
            throw new DomainException(errorCode, $"El {label} debe tener entre 1 y {maxLength} caracteres válidos.");
        }

        return normalized;
    }
}

public sealed class PurchaseLineLot : ITenantOwned
{
    private PurchaseLineLot() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid PurchaseId { get; private set; }
    public Guid PurchaseLineId { get; private set; }
    public string LotCode { get; private set; } = string.Empty;
    public DateOnly ExpirationDate { get; private set; }
    public decimal Quantity { get; private set; }

    internal static PurchaseLineLot Create(Guid tenantId, Guid purchaseId, Guid lineId, string lotCode, DateOnly expirationDate, decimal quantity) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PurchaseId = purchaseId,
            PurchaseLineId = lineId,
            LotCode = lotCode,
            ExpirationDate = expirationDate,
            Quantity = quantity,
        };
}

public sealed class PurchaseLineSerial : ITenantOwned
{
    private PurchaseLineSerial() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid PurchaseId { get; private set; }
    public Guid PurchaseLineId { get; private set; }
    public string SerialNumber { get; private set; } = string.Empty;

    internal static PurchaseLineSerial Create(Guid tenantId, Guid purchaseId, Guid lineId, string serialNumber) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PurchaseId = purchaseId,
            PurchaseLineId = lineId,
            SerialNumber = serialNumber,
        };
}

public sealed record PurchaseLineData(
    ProductSummary Product,
    decimal Quantity,
    decimal UnitCost,
    IReadOnlyList<InventoryLotAllocation>? Lots = null,
    IReadOnlyList<string>? SerialNumbers = null);
