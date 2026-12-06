using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Data;

internal static class ProductionMapping
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ProductionRecipe>(b =>
        {
            b.ToTable("production_recipes", t => t.HasCheckConstraint("ck_production_recipe_values", "version > 0 AND yield > 0 AND waste_percent >= 0 AND waste_percent < 100 AND indirect_cost >= 0"));
            b.HasKey(r => new { r.TenantId, r.Id });
            b.HasIndex(r => new { r.TenantId, r.Code, r.Version }).IsUnique();
            b.HasIndex(r => new { r.TenantId, r.FamilyId, r.Version }).IsUnique();
            b.HasIndex(r => new { r.TenantId, r.Code }).IsUnique().HasFilter("is_active");
            b.Property(r => r.Code).HasMaxLength(40).IsRequired(); b.Property(r => r.Name).HasMaxLength(160).IsRequired();
            b.Property(r => r.MaterialsAccount).HasMaxLength(40).IsRequired(); b.Property(r => r.FinishedGoodsAccount).HasMaxLength(40).IsRequired();
            b.Property(r => r.OverheadAccount).HasMaxLength(40);
            b.Property(r => r.Yield).HasPrecision(18, 4); b.Property(r => r.WastePercent).HasPrecision(8, 4); b.Property(r => r.IndirectCost).HasPrecision(18, 2);
            b.Ignore(r => r.Accounts);
            b.HasOne<Product>().WithMany().HasForeignKey(r => new { r.TenantId, r.ProductId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<ProductionRecipe>().WithMany().HasForeignKey(r => new { r.TenantId, r.PreviousVersionId }).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ProductionRecipeComponent>(b =>
        {
            b.ToTable("production_recipe_components", t => t.HasCheckConstraint("ck_production_component_quantity", "quantity > 0"));
            b.HasKey(r => new { r.TenantId, r.RecipeId, r.ProductId });
            b.Property(r => r.Quantity).HasPrecision(18, 4);
            b.HasOne<ProductionRecipe>().WithMany(r => r.Components).HasForeignKey(r => new { r.TenantId, r.RecipeId }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Product>().WithMany().HasForeignKey(r => new { r.TenantId, r.ProductId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ProductionOrder>(b =>
        {
            b.ToTable("production_orders", t =>
            {
                t.HasCheckConstraint("ck_production_order_quantities", "planned_quantity > 0 AND expected_overhead_cost >= 0 AND (actual_quantity IS NULL OR actual_quantity > 0) AND (material_cost IS NULL OR material_cost >= 0) AND (overhead_cost IS NULL OR overhead_cost >= 0) AND (total_cost IS NULL OR total_cost > 0)");
                t.HasCheckConstraint("ck_production_order_trace", "(status = 'Draft' AND completed_at_utc IS NULL AND journal_entry_id IS NULL) OR (status IN ('Completed', 'Cancelled') AND completed_at_utc IS NOT NULL AND journal_entry_id IS NOT NULL AND consumption_movement_id IS NOT NULL AND receipt_movement_id IS NOT NULL AND total_cost IS NOT NULL AND actual_quantity IS NOT NULL AND completion_fingerprint IS NOT NULL)");
                t.HasCheckConstraint("ck_production_cancellation_trace", "status <> 'Cancelled' OR (cancelled_at_utc IS NOT NULL AND cancellation_fingerprint IS NOT NULL AND consumption_return_id IS NOT NULL AND receipt_return_id IS NOT NULL AND reversal_journal_entry_id IS NOT NULL)");
            });
            b.HasKey(r => new { r.TenantId, r.Id }); b.HasIndex(r => new { r.TenantId, r.Date, r.Id });
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.PlannedQuantity).HasPrecision(18, 4); b.Property(r => r.ActualQuantity).HasPrecision(18, 4);
            b.Property(r => r.ExpectedOverheadCost).HasPrecision(18, 2); b.Property(r => r.MaterialCost).HasPrecision(18, 2);
            b.Property(r => r.OverheadCost).HasPrecision(18, 2); b.Property(r => r.TotalCost).HasPrecision(18, 2); b.Property(r => r.UnitCost).HasPrecision(18, 4);
            b.Property(r => r.CompletionFingerprint).HasMaxLength(64); b.Property(r => r.CancellationFingerprint).HasMaxLength(64); b.Property(r => r.CancellationReason).HasMaxLength(300);
            b.HasOne<ProductionRecipe>().WithMany().HasForeignKey(r => new { r.TenantId, r.RecipeId }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Product>().WithMany().HasForeignKey(r => new { r.TenantId, r.ProductId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Warehouse>().WithMany().HasForeignKey(r => new { r.TenantId, r.WarehouseId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            foreach (var property in new[] { nameof(ProductionOrder.ConsumptionMovementId), nameof(ProductionOrder.ReceiptMovementId), nameof(ProductionOrder.ConsumptionReturnId), nameof(ProductionOrder.ReceiptReturnId) })
            { b.HasOne<InventoryMovement>().WithMany().HasForeignKey(nameof(ProductionOrder.TenantId), property).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict); }
        });
        model.Entity<ProductionOrderMaterial>(b =>
        {
            b.ToTable("production_order_materials", t => t.HasCheckConstraint("ck_production_order_material_values", "expected_quantity > 0 AND expected_unit_cost >= 0 AND expected_cost >= 0 AND (actual_quantity IS NULL OR actual_quantity >= 0) AND (actual_cost IS NULL OR actual_cost >= 0)"));
            b.HasKey(r => new { r.TenantId, r.OrderId, r.ProductId });
            b.Property(r => r.ExpectedQuantity).HasPrecision(18, 4); b.Property(r => r.ExpectedUnitCost).HasPrecision(18, 4); b.Property(r => r.ExpectedCost).HasPrecision(18, 2);
            b.Property(r => r.ActualQuantity).HasPrecision(18, 4); b.Property(r => r.ActualUnitCost).HasPrecision(18, 4); b.Property(r => r.ActualCost).HasPrecision(18, 2);
            b.HasOne<ProductionOrder>().WithMany(r => r.Materials).HasForeignKey(r => new { r.TenantId, r.OrderId }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Product>().WithMany().HasForeignKey(r => new { r.TenantId, r.ProductId }).HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
