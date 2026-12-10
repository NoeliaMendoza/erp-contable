using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Data;

internal static class CatalogExtensionsMapping
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(b =>
        {
            b.ToTable("products", t =>
            {
                t.HasCheckConstraint(
                    "ck_products_kind_stock",
                    "kind IN ('Product', 'Service', 'Kit') AND (kind = 'Product' OR NOT tracks_inventory)");
            });
            b.HasIndex(x => new { x.TenantId, x.VariantGroupId });
        });

        modelBuilder.Entity<ProductKitComponent>(b =>
        {
            b.ToTable("product_kit_components", t =>
            {
                t.HasCheckConstraint("ck_product_kit_components_quantity", "quantity > 0");
                t.HasCheckConstraint("ck_product_kit_components_no_self", "kit_product_id <> component_product_id");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.KitProductId, x.ComponentProductId }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.ComponentProductId });
            b.Property(x => x.Quantity).HasPrecision(18, Product.QuantityScale);
            b.HasOne<Product>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.KitProductId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id })
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Product>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.ComponentProductId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductVariantAttribute>(b =>
        {
            b.ToTable("product_variant_attributes", t =>
            {
                t.HasCheckConstraint(
                    "ck_product_variant_attributes_text",
                    "length(btrim(attribute_name)) > 0 AND length(btrim(attribute_value)) > 0");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.ProductId, x.AttributeName }).IsUnique();
            b.Property(x => x.AttributeName).HasMaxLength(ProductVariantAttribute.NameMaxLength).IsRequired();
            b.Property(x => x.AttributeValue).HasMaxLength(ProductVariantAttribute.ValueMaxLength).IsRequired();
            b.HasOne<Product>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.ProductId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PriceList>(b =>
        {
            b.ToTable("price_lists", t =>
            {
                t.HasCheckConstraint("ck_price_lists_code", "length(btrim(code)) > 0");
                t.HasCheckConstraint("ck_price_lists_name", "length(btrim(name)) > 0");
                t.HasCheckConstraint(
                    "ck_price_lists_validity",
                    "valid_from IS NULL OR valid_to IS NULL OR valid_from <= valid_to");
            });
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.IsActive, x.ValidFrom, x.ValidTo });
            b.Property(x => x.Code).HasMaxLength(PriceList.CodeMaxLength).IsRequired();
            b.Property(x => x.Name).HasMaxLength(PriceList.NameMaxLength).IsRequired();
            b.Property(x => x.Description).HasMaxLength(PriceList.DescriptionMaxLength);
        });

        modelBuilder.Entity<PriceListItem>(b =>
        {
            b.ToTable("price_list_items", t =>
            {
                t.HasCheckConstraint("ck_price_list_items_amounts", "min_quantity > 0 AND unit_price >= 0");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.PriceListId, x.ProductId, x.MinQuantity }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.ProductId });
            b.Property(x => x.MinQuantity).HasPrecision(18, Product.QuantityScale);
            b.Property(x => x.UnitPrice).HasPrecision(18, Product.PriceScale);
            b.HasOne<PriceList>().WithMany(p => p.Items)
                .HasForeignKey(x => new { x.TenantId, x.PriceListId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id })
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Product>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.ProductId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
