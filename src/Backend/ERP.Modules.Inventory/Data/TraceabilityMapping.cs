using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Data;

internal static class TraceabilityMapping
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(b =>
        {
            b.ToTable("products", t =>
            {
                t.HasCheckConstraint(
                    "ck_products_tracking_mode",
                    "tracking_mode IN ('None', 'Lot', 'Serial') AND (tracking_mode = 'None' OR tracks_inventory)");
            });
            b.Property(x => x.TrackingMode)
                .HasConversion<string>()
                .HasMaxLength(20)
                .HasDefaultValue(InventoryTrackingMode.None);
        });

        modelBuilder.Entity<StockLotBalance>(b =>
        {
            b.ToTable("stock_lot_balances", t =>
            {
                t.HasCheckConstraint("ck_stock_lot_balances_amounts", "quantity_on_hand >= 0 AND receipt_unit_cost >= 0");
                t.HasCheckConstraint("ck_stock_lot_balances_code", "length(btrim(lot_code)) > 0");
            });
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.WarehouseId, x.ProductId, x.LotCode }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.WarehouseId, x.ProductId, x.ExpirationDate });
            b.Property(x => x.LotCode).HasMaxLength(StockLotBalance.LotCodeMaxLength).IsRequired();
            b.Property(x => x.QuantityOnHand).HasPrecision(18, StockBalance.QuantityScale);
            b.Property(x => x.ReceiptUnitCost).HasPrecision(18, StockBalance.CostScale);
            b.HasOne<Product>().WithMany().HasForeignKey(x => new { x.TenantId, x.ProductId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Warehouse>().WithMany().HasForeignKey(x => new { x.TenantId, x.WarehouseId })
                .HasPrincipalKey(w => new { w.TenantId, w.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductSerial>(b =>
        {
            b.ToTable("product_serials", t =>
            {
                t.HasCheckConstraint("ck_product_serials_cost", "receipt_unit_cost >= 0");
                t.HasCheckConstraint("ck_product_serials_number", "length(btrim(serial_number)) > 0");
                t.HasCheckConstraint("ck_product_serials_status", "status IN ('Available', 'Sold', 'ReturnedToSupplier')");
            });
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.ProductId, x.SerialNumber }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.WarehouseId, x.ProductId, x.Status });
            b.Property(x => x.SerialNumber).HasMaxLength(ProductSerial.SerialMaxLength).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
            b.Property(x => x.ReceiptUnitCost).HasPrecision(18, StockBalance.CostScale);
            b.HasOne<Product>().WithMany().HasForeignKey(x => new { x.TenantId, x.ProductId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Warehouse>().WithMany().HasForeignKey(x => new { x.TenantId, x.WarehouseId })
                .HasPrincipalKey(w => new { w.TenantId, w.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InventoryMovementLotDetail>(b =>
        {
            b.ToTable("inventory_movement_line_lots", t =>
            {
                t.HasCheckConstraint("ck_inventory_movement_line_lots_amounts", "quantity > 0 AND receipt_unit_cost >= 0");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.MovementLineId, x.LotId }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.MovementId });
            b.Property(x => x.LotCode).HasMaxLength(StockLotBalance.LotCodeMaxLength).IsRequired();
            b.Property(x => x.Quantity).HasPrecision(18, StockBalance.QuantityScale);
            b.Property(x => x.ReceiptUnitCost).HasPrecision(18, StockBalance.CostScale);
            b.HasOne<InventoryMovement>().WithMany().HasForeignKey(x => new { x.TenantId, x.MovementId })
                .HasPrincipalKey(m => new { m.TenantId, m.Id }).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<InventoryMovementLineEntity>().WithMany(l => l.Lots).HasForeignKey(x => new { x.TenantId, x.MovementLineId })
                .HasPrincipalKey(l => new { l.TenantId, l.Id }).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<StockLotBalance>().WithMany().HasForeignKey(x => new { x.TenantId, x.LotId })
                .HasPrincipalKey(l => new { l.TenantId, l.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Product>().WithMany().HasForeignKey(x => new { x.TenantId, x.ProductId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InventoryMovementSerialDetail>(b =>
        {
            b.ToTable("inventory_movement_line_serials", t =>
            {
                t.HasCheckConstraint("ck_inventory_movement_line_serials_cost", "receipt_unit_cost >= 0");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.MovementLineId, x.SerialId }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.MovementId });
            b.Property(x => x.SerialNumber).HasMaxLength(ProductSerial.SerialMaxLength).IsRequired();
            b.Property(x => x.ReceiptUnitCost).HasPrecision(18, StockBalance.CostScale);
            b.HasOne<InventoryMovement>().WithMany().HasForeignKey(x => new { x.TenantId, x.MovementId })
                .HasPrincipalKey(m => new { m.TenantId, m.Id }).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<InventoryMovementLineEntity>().WithMany(l => l.Serials).HasForeignKey(x => new { x.TenantId, x.MovementLineId })
                .HasPrincipalKey(l => new { l.TenantId, l.Id }).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<ProductSerial>().WithMany().HasForeignKey(x => new { x.TenantId, x.SerialId })
                .HasPrincipalKey(s => new { s.TenantId, s.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Product>().WithMany().HasForeignKey(x => new { x.TenantId, x.ProductId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
