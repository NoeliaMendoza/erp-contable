using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Inventory.Models;

public enum ProductSerialStatus
{
    Available = 1,
    Sold = 2,
    ReturnedToSupplier = 3,
}

/// <summary>
/// Saldo trazable por lote y fecha de caducidad en una bodega (INV-06).
/// El costo de salidas y asientos sigue el promedio móvil por artículo y bodega (INV-03);
/// <see cref="ReceiptUnitCost"/> conserva el costo unitario histórico de recepción del lote con fines de trazabilidad.
/// </summary>
public sealed class StockLotBalance : ITenantOwned
{
    public const int LotCodeMaxLength = 40;

    private StockLotBalance()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public Guid ProductId { get; private set; }

    public string LotCode { get; private set; } = string.Empty;

    public DateOnly ExpirationDate { get; private set; }

    public decimal QuantityOnHand { get; private set; }

    public decimal ReceiptUnitCost { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public static StockLotBalance Create(
        Guid id,
        Guid tenantId,
        Guid warehouseId,
        Guid productId,
        string lotCode,
        DateOnly expirationDate,
        DateTimeOffset nowUtc)
    {
        if (expirationDate == default)
        {
            throw new DomainException("inventory_lot_expiration_required", "Indique la fecha de vencimiento del lote.");
        }

        return new StockLotBalance
        {
            Id = id,
            TenantId = tenantId,
            WarehouseId = warehouseId,
            ProductId = productId,
            LotCode = NormalizeCode(lotCode),
            ExpirationDate = expirationDate,
            CreatedAtUtc = nowUtc,
        };
    }

    public static string NormalizeCode(string? lotCode)
    {
        var normalized = (lotCode ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length is 0 or > LotCodeMaxLength
            || !normalized.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' or '/'))
        {
            throw new DomainException("inventory_lot_code_invalid",
                $"El código de lote debe tener entre 1 y {LotCodeMaxLength} caracteres válidos (letras, números, '.', '_', '-', '/').");
        }

        return normalized;
    }

    public void EnsureSameExpiration(DateOnly? requestedExpiration)
    {
        if (requestedExpiration is { } exp && exp != ExpirationDate)
        {
            throw new DomainException("inventory_lot_expiration_mismatch",
                $"El lote '{LotCode}' ya existe con fecha de vencimiento {ExpirationDate:yyyy-MM-dd}.");
        }
    }

    public void Receive(decimal quantity, decimal unitCost, DateTimeOffset nowUtc)
    {
        if (!StockBalance.IsValidQuantity(quantity))
        {
            throw new DomainException("inventory_quantity_invalid", "La cantidad del lote debe ser mayor que cero y tener máximo 4 decimales.");
        }

        if (!StockBalance.IsValidUnitCost(unitCost))
        {
            throw new DomainException("inventory_unit_cost_invalid", "El costo unitario del lote no puede ser negativo y admite máximo 4 decimales.");
        }

        var nextQuantity = QuantityOnHand + quantity;
        ReceiptUnitCost = decimal.Round(
            (QuantityOnHand * ReceiptUnitCost + quantity * unitCost) / nextQuantity,
            StockBalance.CostScale,
            MidpointRounding.AwayFromZero);
        QuantityOnHand = nextQuantity;
        UpdatedAtUtc = nowUtc;
    }

    public void Issue(decimal quantity, DateOnly movementDate, DateTimeOffset nowUtc)
    {
        if (!StockBalance.IsValidQuantity(quantity))
        {
            throw new DomainException("inventory_quantity_invalid", "La cantidad del lote debe ser mayor que cero y tener máximo 4 decimales.");
        }

        if (ExpirationDate < movementDate)
        {
            throw new DomainException("inventory_lot_expired",
                $"El lote '{LotCode}' venció el {ExpirationDate:yyyy-MM-dd} y no puede despacharse.");
        }

        if (quantity > QuantityOnHand)
        {
            throw new DomainException("inventory_lot_insufficient_stock",
                $"Saldo insuficiente en el lote '{LotCode}': disponible {QuantityOnHand:0.####}, solicitado {quantity:0.####}.");
        }

        QuantityOnHand -= quantity;
        UpdatedAtUtc = nowUtc;
    }

    public void RestoreFromSaleReturn(decimal quantity, decimal historicalReceiptCost, DateTimeOffset nowUtc)
    {
        if (!StockBalance.IsValidQuantity(quantity))
        {
            throw new DomainException("inventory_quantity_invalid", "La cantidad devuelta al lote debe ser válida.");
        }

        if (QuantityOnHand == 0m && ReceiptUnitCost == 0m)
        {
            ReceiptUnitCost = historicalReceiptCost;
        }

        QuantityOnHand += quantity;
        UpdatedAtUtc = nowUtc;
    }

    public void DeductPurchaseReturn(decimal quantity, DateTimeOffset nowUtc)
    {
        if (!StockBalance.IsValidQuantity(quantity))
        {
            throw new DomainException("inventory_quantity_invalid", "La cantidad devuelta del lote debe ser válida.");
        }

        if (quantity > QuantityOnHand)
        {
            throw new DomainException("inventory_lot_insufficient_stock",
                $"No hay existencia suficiente en el lote '{LotCode}' para devolver la compra (disponible {QuantityOnHand:0.####}).");
        }

        QuantityOnHand -= quantity;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>Unidad física individual identificada por número de serie único por empresa y artículo (INV-06).</summary>
public sealed class ProductSerial : ITenantOwned
{
    public const int SerialMaxLength = 60;

    private ProductSerial()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public string SerialNumber { get; private set; } = string.Empty;

    public ProductSerialStatus Status { get; private set; }

    public decimal ReceiptUnitCost { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public static ProductSerial Create(
        Guid id,
        Guid tenantId,
        Guid productId,
        Guid warehouseId,
        string serialNumber,
        decimal receiptUnitCost,
        DateTimeOffset nowUtc) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            ProductId = productId,
            WarehouseId = warehouseId,
            SerialNumber = Normalize(serialNumber),
            Status = ProductSerialStatus.Available,
            ReceiptUnitCost = receiptUnitCost,
            CreatedAtUtc = nowUtc,
        };

    public static string Normalize(string? serialNumber)
    {
        var normalized = (serialNumber ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length is 0 or > SerialMaxLength
            || !normalized.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' or '/'))
        {
            throw new DomainException("inventory_serial_invalid",
                $"El número de serie debe tener entre 1 y {SerialMaxLength} caracteres válidos (letras, números, '.', '_', '-', '/').");
        }

        return normalized;
    }

    public void Issue(Guid warehouseId, DateTimeOffset nowUtc)
    {
        if (Status == ProductSerialStatus.Sold)
        {
            throw new ConflictException("inventory_serial_already_sold",
                $"El número de serie '{SerialNumber}' ya fue vendido y no puede venderse dos veces.");
        }

        if (Status != ProductSerialStatus.Available)
        {
            throw new DomainException("inventory_serial_not_available",
                $"El número de serie '{SerialNumber}' no está disponible en inventario.");
        }

        if (WarehouseId != warehouseId)
        {
            throw new DomainException("inventory_serial_wrong_warehouse",
                $"El número de serie '{SerialNumber}' pertenece a otra bodega.");
        }

        Status = ProductSerialStatus.Sold;
        UpdatedAtUtc = nowUtc;
    }

    public void RestoreFromSaleReturn(Guid warehouseId, DateTimeOffset nowUtc)
    {
        if (Status != ProductSerialStatus.Sold)
        {
            throw new DomainException("inventory_return_serial_invalid_state",
                $"El número de serie '{SerialNumber}' no se encuentra vendido.");
        }

        WarehouseId = warehouseId;
        Status = ProductSerialStatus.Available;
        UpdatedAtUtc = nowUtc;
    }

    public void ReturnToSupplier(Guid warehouseId, DateTimeOffset nowUtc)
    {
        if (Status != ProductSerialStatus.Available || WarehouseId != warehouseId)
        {
            throw new DomainException("inventory_serial_not_available",
                $"El número de serie '{SerialNumber}' no está disponible en la bodega para devolver al proveedor.");
        }

        Status = ProductSerialStatus.ReturnedToSupplier;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>Trazabilidad inmutable de lote asociada a una línea de movimiento de inventario.</summary>
public sealed class InventoryMovementLotDetail : ITenantOwned
{
    private InventoryMovementLotDetail()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid MovementId { get; private set; }

    public Guid MovementLineId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid LotId { get; private set; }

    public string LotCode { get; private set; } = string.Empty;

    public DateOnly ExpirationDate { get; private set; }

    public decimal Quantity { get; private set; }

    public decimal ReceiptUnitCost { get; private set; }

    public static InventoryMovementLotDetail Create(
        Guid tenantId,
        Guid movementId,
        Guid movementLineId,
        Guid productId,
        StockLotBalance lot,
        decimal quantity) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            MovementId = movementId,
            MovementLineId = movementLineId,
            ProductId = productId,
            LotId = lot.Id,
            LotCode = lot.LotCode,
            ExpirationDate = lot.ExpirationDate,
            Quantity = quantity,
            ReceiptUnitCost = lot.ReceiptUnitCost,
        };
}

/// <summary>Trazabilidad inmutable de número de serie asociada a una línea de movimiento de inventario.</summary>
public sealed class InventoryMovementSerialDetail : ITenantOwned
{
    private InventoryMovementSerialDetail()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid MovementId { get; private set; }

    public Guid MovementLineId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid SerialId { get; private set; }

    public string SerialNumber { get; private set; } = string.Empty;

    public decimal ReceiptUnitCost { get; private set; }

    public static InventoryMovementSerialDetail Create(
        Guid tenantId,
        Guid movementId,
        Guid movementLineId,
        Guid productId,
        ProductSerial serial) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            MovementId = movementId,
            MovementLineId = movementLineId,
            ProductId = productId,
            SerialId = serial.Id,
            SerialNumber = serial.SerialNumber,
            ReceiptUnitCost = serial.ReceiptUnitCost,
        };
}
