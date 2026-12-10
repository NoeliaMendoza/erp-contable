using ERP.BuildingBlocks.Domain;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Models;
using ERP.Modules.Inventory.Validators;

namespace ERP.UnitTests.Inventory;

public sealed class KitsVariantsAndPriceListsModelTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid UnitId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Kit_no_controla_inventario_propio_por_defecto_y_rechaza_activar_stock_o_minimo()
    {
        var kit = Product.Create(
            Guid.NewGuid(),
            Tenant,
            new ProductData(" kit-01 ", "Kit escolar", ProductKind.Kit, UnitId, 12.50m, VatTreatment.Standard),
            Now,
            null);

        Assert.Equal("KIT-01", kit.Sku);
        Assert.Equal(ProductKind.Kit, kit.Kind);
        Assert.False(kit.TracksInventory);
        Assert.Equal(InventoryTrackingMode.None, kit.TrackingMode);

        var stockEx = Assert.Throws<DomainException>(() => Product.Create(
            Guid.NewGuid(),
            Tenant,
            new ProductData("KIT-02", "Kit inválido", ProductKind.Kit, UnitId, 10m, VatTreatment.Standard, TracksInventory: true),
            Now,
            null));
        Assert.Equal("product_kit_tracks_inventory", stockEx.Code);

        var validator = new SaveProductRequestValidator();
        Assert.True(validator.Validate(new SaveProductRequest("KIT-01", "Kit", "Kit", UnitId, 10m, "Standard")).IsValid);
        Assert.False(validator.Validate(new SaveProductRequest("KIT-01", "Kit", "Kit", UnitId, 10m, "Standard", TracksInventory: true)).IsValid);
        Assert.False(validator.Validate(new SaveProductRequest("KIT-01", "Kit", "Kit", UnitId, 10m, "Standard", MinStock: 2m)).IsValid);
    }

    [Fact]
    public void Componente_de_kit_valida_autorreferencia_y_cantidad()
    {
        var kitId = Guid.NewGuid();
        var compId = Guid.NewGuid();

        var valid = ProductKitComponent.Create(Tenant, kitId, compId, 2.5m);
        Assert.Equal(2.5m, valid.Quantity);

        var cycle = Assert.Throws<DomainException>(() => ProductKitComponent.Create(Tenant, kitId, kitId, 1m));
        Assert.Equal("kit_cycle_detected", cycle.Code);

        var negative = Assert.Throws<DomainException>(() => ProductKitComponent.Create(Tenant, kitId, compId, 0m));
        Assert.Equal("kit_component_quantity_invalid", negative.Code);

        var scale = Assert.Throws<DomainException>(() => ProductKitComponent.Create(Tenant, kitId, compId, 1.12345m));
        Assert.Equal("kit_component_quantity_invalid", scale.Code);
    }

    [Fact]
    public void Atributo_de_variante_recorta_espacios_y_valida_longitud()
    {
        var productId = Guid.NewGuid();
        var attr = ProductVariantAttribute.Create(Tenant, productId, " Talla ", " XL ");
        Assert.Equal("Talla", attr.AttributeName);
        Assert.Equal("XL", attr.AttributeValue);

        Assert.Equal(
            "variant_attribute_name_invalid",
            Assert.Throws<DomainException>(() => ProductVariantAttribute.Create(Tenant, productId, " ", "XL")).Code);
        Assert.Equal(
            "variant_attribute_value_invalid",
            Assert.Throws<DomainException>(() => ProductVariantAttribute.Create(Tenant, productId, "Talla", "")).Code);
    }

    [Fact]
    public void Lista_de_precios_evalua_vigencia_escalas_por_cantidad_y_rechaza_duplicados()
    {
        var productId = Guid.NewGuid();
        var list = PriceList.Create(
            Guid.NewGuid(),
            Tenant,
            new PriceListData(
                " mayorista-26 ",
                "Precios Mayoristas 2026",
                "Escalas por volumen",
                new DateOnly(2026, 6, 1),
                new DateOnly(2026, 12, 31),
                [
                    new PriceListTierData(productId, 1m, 5.00m),
                    new PriceListTierData(productId, 10m, 4.50m),
                    new PriceListTierData(productId, 50m, 4.00m),
                ]),
            Now,
            null);

        Assert.Equal("MAYORISTA-26", list.Code);
        Assert.False(list.IsEffectiveOn(new DateOnly(2026, 5, 31)));
        Assert.True(list.IsEffectiveOn(new DateOnly(2026, 6, 1)));
        Assert.True(list.IsEffectiveOn(new DateOnly(2026, 12, 31)));
        Assert.False(list.IsEffectiveOn(new DateOnly(2027, 1, 1)));

        Assert.Null(list.MatchTier(productId, 0.5m));
        Assert.Equal(5.00m, list.MatchTier(productId, 1m)!.UnitPrice);
        Assert.Equal(5.00m, list.MatchTier(productId, 9m)!.UnitPrice);
        Assert.Equal(4.50m, list.MatchTier(productId, 10m)!.UnitPrice);
        Assert.Equal(4.50m, list.MatchTier(productId, 49.9999m)!.UnitPrice);
        Assert.Equal(4.00m, list.MatchTier(productId, 50m)!.UnitPrice);

        list.SetActive(false, Now.AddMinutes(5), null);
        Assert.False(list.IsEffectiveOn(new DateOnly(2026, 8, 15)));

        var badDates = Assert.Throws<DomainException>(() => PriceList.Create(
            Guid.NewGuid(),
            Tenant,
            new PriceListData("L-INV", "Fechas invertidas", null, new DateOnly(2026, 10, 10), new DateOnly(2026, 10, 1), []),
            Now,
            null));
        Assert.Equal("price_list_validity_invalid", badDates.Code);

        var dupTier = Assert.Throws<DomainException>(() => PriceList.Create(
            Guid.NewGuid(),
            Tenant,
            new PriceListData(
                "L-DUP",
                "Escala repetida",
                null,
                null,
                null,
                [
                    new PriceListTierData(productId, 5m, 4.80m),
                    new PriceListTierData(productId, 5m, 4.60m),
                ]),
            Now,
            null));
        Assert.Equal("price_list_tier_duplicated", dupTier.Code);
    }
}
