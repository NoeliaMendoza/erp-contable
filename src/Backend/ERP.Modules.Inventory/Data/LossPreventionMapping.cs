using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Data;

/// <summary>Mapeo de las ofertas anti-pérdidas.</summary>
internal static class LossPreventionMapping
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProductPromotion>(b =>
        {
            b.ToTable("product_promotions", t =>
            {
                t.HasCheckConstraint("ck_product_promotions_discount", "discount_percent >= 1 AND discount_percent <= 90");
                t.HasCheckConstraint("ck_product_promotions_prices", "unit_price >= 0 AND regular_price > 0 AND unit_price < regular_price");
                t.HasCheckConstraint("ck_product_promotions_validity", "valid_from <= valid_to");
                t.HasCheckConstraint("ck_product_promotions_name", "length(btrim(name)) > 0");
            });
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.ProductId, x.IsActive, x.ValidFrom, x.ValidTo });
            b.Property(x => x.Name).HasMaxLength(ProductPromotion.NameMaxLength).IsRequired();
            b.Property(x => x.Reason).HasMaxLength(ProductPromotion.ReasonMaxLength).IsRequired();
            b.Property(x => x.DiscountPercent).HasPrecision(5, 2);
            b.Property(x => x.UnitPrice).HasPrecision(18, 4);
            b.Property(x => x.RegularPrice).HasPrecision(18, 4);
            b.HasOne<Product>().WithMany().HasForeignKey(x => new { x.TenantId, x.ProductId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<StockLotBalance>().WithMany().HasForeignKey(x => new { x.TenantId, x.LotId })
                .HasPrincipalKey(l => new { l.TenantId, l.Id }).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
