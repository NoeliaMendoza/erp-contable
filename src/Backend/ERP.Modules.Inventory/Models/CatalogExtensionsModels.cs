using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Inventory.Models;

/// <summary>Componente de un kit comercial (INV-07). Un kit no puede contenerse a sí mismo ni contener otro kit.</summary>
public sealed class ProductKitComponent : ITenantOwned
{
    private ProductKitComponent()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid KitProductId { get; private set; }

    public Guid ComponentProductId { get; private set; }

    public decimal Quantity { get; private set; }

    public static ProductKitComponent Create(Guid tenantId, Guid kitProductId, Guid componentProductId, decimal quantity)
    {
        if (kitProductId == Guid.Empty || componentProductId == Guid.Empty)
        {
            throw new DomainException("kit_component_invalid", "Indique un artículo componente válido.");
        }

        if (kitProductId == componentProductId)
        {
            throw new DomainException("kit_cycle_detected", "Un kit no puede incluirse a sí mismo como componente.");
        }

        if (quantity <= 0m || decimal.Round(quantity, Product.QuantityScale) != quantity)
        {
            throw new DomainException("kit_component_quantity_invalid",
                $"La cantidad del componente debe ser mayor que cero y tener hasta {Product.QuantityScale} decimales.");
        }

        return new ProductKitComponent
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            KitProductId = kitProductId,
            ComponentProductId = componentProductId,
            Quantity = quantity,
        };
    }
}

/// <summary>Atributo descriptivo de una variante de producto independiente (ej. Talla = M, Color = Azul).</summary>
public sealed class ProductVariantAttribute : ITenantOwned
{
    public const int NameMaxLength = 60;
    public const int ValueMaxLength = 80;

    private ProductVariantAttribute()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProductId { get; private set; }

    public string AttributeName { get; private set; } = string.Empty;

    public string AttributeValue { get; private set; } = string.Empty;

    public static ProductVariantAttribute Create(Guid tenantId, Guid productId, string name, string value)
    {
        var normalizedName = NormalizePart(name, NameMaxLength, "variant_attribute_name_invalid", "El nombre del atributo");
        var normalizedValue = NormalizePart(value, ValueMaxLength, "variant_attribute_value_invalid", "El valor del atributo");
        return new ProductVariantAttribute
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProductId = productId,
            AttributeName = normalizedName,
            AttributeValue = normalizedValue,
        };
    }

    internal static string NormalizePart(string? raw, int maxLength, string code, string label)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > maxLength)
        {
            throw new DomainException(code, $"{label} debe tener entre 1 y {maxLength} caracteres.");
        }

        return trimmed;
    }
}

/// <summary>Datos editables de una lista de precios comercial (INV-07).</summary>
public sealed record PriceListData(
    string Code,
    string Name,
    string? Description,
    DateOnly? ValidFrom,
    DateOnly? ValidTo,
    IReadOnlyList<PriceListTierData> Items);

/// <summary>Tramo de precio unitario por producto y cantidad mínima.</summary>
public sealed record PriceListTierData(Guid ProductId, decimal MinQuantity, decimal UnitPrice);

/// <summary>Lista de precios asignable a clientes con vigencia opcional y escalas por cantidad.</summary>
public sealed class PriceList : ITenantOwned
{
    public const int CodeMaxLength = 30;
    public const int NameMaxLength = 120;
    public const int DescriptionMaxLength = 300;

    private readonly List<PriceListItem> _items = [];

    private PriceList()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public DateOnly? ValidFrom { get; private set; }

    public DateOnly? ValidTo { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public IReadOnlyList<PriceListItem> Items => _items;

    public static PriceList Create(Guid id, Guid tenantId, PriceListData data, DateTimeOffset nowUtc, Guid? userId)
    {
        var list = new PriceList
        {
            Id = id,
            TenantId = tenantId,
            IsActive = true,
            CreatedAtUtc = nowUtc,
            CreatedBy = userId,
        };
        list.Apply(data);
        return list;
    }

    public void Update(PriceListData data, DateTimeOffset nowUtc, Guid? userId)
    {
        Apply(data);
        UpdatedAtUtc = nowUtc;
        UpdatedBy = userId;
    }

    public void SetActive(bool isActive, DateTimeOffset nowUtc, Guid? userId)
    {
        IsActive = isActive;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = userId;
    }

    public bool IsEffectiveOn(DateOnly date) =>
        IsActive
        && (ValidFrom is null || date >= ValidFrom.Value)
        && (ValidTo is null || date <= ValidTo.Value);

    public PriceListItem? MatchTier(Guid productId, decimal quantity) =>
        _items
            .Where(item => item.ProductId == productId && item.MinQuantity <= quantity)
            .OrderByDescending(item => item.MinQuantity)
            .FirstOrDefault();

    public static string NormalizeCode(string? code)
    {
        var normalized = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length is 0 or > CodeMaxLength
            || !normalized.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-'))
        {
            throw new DomainException("price_list_code_invalid",
                $"El código de la lista debe tener entre 1 y {CodeMaxLength} caracteres (letras, números, punto, guion o guion bajo).");
        }

        return normalized;
    }

    private void Apply(PriceListData data)
    {
        var code = NormalizeCode(data.Code);
        var name = (data.Name ?? string.Empty).Trim();
        if (name.Length is 0 or > NameMaxLength)
        {
            throw new DomainException("price_list_name_invalid",
                $"El nombre de la lista debe tener entre 1 y {NameMaxLength} caracteres.");
        }

        var description = data.Description?.Trim();
        if (description?.Length > DescriptionMaxLength)
        {
            throw new DomainException("price_list_description_invalid",
                $"La descripción admite como máximo {DescriptionMaxLength} caracteres.");
        }

        if (data.ValidFrom is { } from && data.ValidTo is { } to && to < from)
        {
            throw new DomainException("price_list_validity_invalid",
                "La fecha de fin de vigencia no puede ser anterior a la fecha de inicio.");
        }

        var items = data.Items ?? [];
        var seenTiers = new HashSet<(Guid ProductId, decimal MinQuantity)>();
        var built = new List<PriceListItem>(items.Count);
        foreach (var tier in items)
        {
            if (tier is null || tier.ProductId == Guid.Empty)
            {
                throw new DomainException("price_list_product_required", "Cada escala debe indicar un artículo válido.");
            }

            var entity = PriceListItem.Create(TenantId, Id, tier.ProductId, tier.MinQuantity, tier.UnitPrice);
            if (!seenTiers.Add((entity.ProductId, entity.MinQuantity)))
            {
                throw new DomainException("price_list_tier_duplicated",
                    $"Ya existe una escala con cantidad mínima {entity.MinQuantity:0.####} para el mismo artículo en la lista.");
            }

            built.Add(entity);
        }

        Code = code;
        Name = name;
        Description = string.IsNullOrEmpty(description) ? null : description;
        ValidFrom = data.ValidFrom;
        ValidTo = data.ValidTo;
        _items.Clear();
        _items.AddRange(built);
    }
}

/// <summary>Escala de precio por artículo y cantidad mínima dentro de una lista de precios.</summary>
public sealed class PriceListItem : ITenantOwned
{
    private PriceListItem()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid PriceListId { get; private set; }

    public Guid ProductId { get; private set; }

    public decimal MinQuantity { get; private set; }

    public decimal UnitPrice { get; private set; }

    internal static PriceListItem Create(Guid tenantId, Guid priceListId, Guid productId, decimal minQuantity, decimal unitPrice)
    {
        if (minQuantity <= 0m || decimal.Round(minQuantity, Product.QuantityScale) != minQuantity)
        {
            throw new DomainException("price_list_min_quantity_invalid",
                $"La cantidad mínima debe ser mayor que cero y tener hasta {Product.QuantityScale} decimales.");
        }

        if (unitPrice < 0m || decimal.Round(unitPrice, Product.PriceScale) != unitPrice)
        {
            throw new DomainException("price_list_unit_price_invalid",
                $"El precio de escala no puede ser negativo y admite hasta {Product.PriceScale} decimales.");
        }

        return new PriceListItem
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PriceListId = priceListId,
            ProductId = productId,
            MinQuantity = minQuantity,
            UnitPrice = unitPrice,
        };
    }
}
