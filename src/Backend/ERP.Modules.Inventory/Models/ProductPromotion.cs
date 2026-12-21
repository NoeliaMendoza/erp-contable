using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Inventory.Models;

/// <summary>
/// Oferta temporal de un artículo creada para evitar pérdidas (asistente anti-pérdidas).
/// Mientras está vigente, el precio sugerido de la venta toma el precio de oferta si es menor que el de la lista del cliente.
/// Nunca baja del costo promedio: el asistente recupera dinero, no lo regala.
/// </summary>
public sealed class ProductPromotion : ITenantOwned
{
    public const int NameMaxLength = 120;
    public const int ReasonMaxLength = 300;
    public const decimal MinDiscountPercent = 1m;
    public const decimal MaxDiscountPercent = 90m;

    private ProductPromotion()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProductId { get; private set; }

    /// <summary>Lote que motivó la oferta (opcional, para el informe de dinero recuperado).</summary>
    public Guid? LotId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Reason { get; private set; } = string.Empty;

    public decimal DiscountPercent { get; private set; }

    /// <summary>Precio unitario de oferta en USD, escala 4.</summary>
    public decimal UnitPrice { get; private set; }

    /// <summary>Precio base del artículo cuando se creó la oferta.</summary>
    public decimal RegularPrice { get; private set; }

    public DateOnly ValidFrom { get; private set; }

    public DateOnly ValidTo { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? CancelledAtUtc { get; private set; }

    public Guid? CancelledBy { get; private set; }

    public static ProductPromotion Create(
        Guid tenantId,
        Product product,
        decimal discountPercent,
        decimal floorUnitCost,
        DateOnly validFrom,
        DateOnly validTo,
        string? name,
        string? reason,
        Guid? lotId,
        DateTimeOffset nowUtc,
        Guid? userId)
    {
        if (!product.IsActive)
        {
            throw new DomainException("promotion_product_inactive", $"El artículo '{product.Name}' está inactivo.");
        }

        if (discountPercent < MinDiscountPercent || discountPercent > MaxDiscountPercent
            || decimal.Round(discountPercent, 2) != discountPercent)
        {
            throw new DomainException("promotion_discount_invalid",
                $"El descuento debe estar entre {MinDiscountPercent:0} % y {MaxDiscountPercent:0} %, con máximo 2 decimales.");
        }

        if (validTo < validFrom)
        {
            throw new DomainException("promotion_validity_invalid", "La oferta debe terminar el mismo día o después de empezar.");
        }

        if (validTo.DayNumber - validFrom.DayNumber > 120)
        {
            throw new DomainException("promotion_validity_too_long", "Una oferta anti-pérdidas dura como máximo 120 días.");
        }

        if (product.Price <= 0m)
        {
            throw new DomainException("promotion_price_missing", $"El artículo '{product.Name}' no tiene precio de venta.");
        }

        var unitPrice = OfferPrice(product.Price, discountPercent);
        if (floorUnitCost > 0m && unitPrice < floorUnitCost)
        {
            throw new DomainException("promotion_below_cost",
                $"Con {discountPercent:0.##} % el precio quedaría en USD {unitPrice:0.00}, debajo del costo de USD {floorUnitCost:0.00}. "
                + $"El descuento máximo sin pérdida es {MaxDiscountWithoutLoss(product.Price, floorUnitCost):0} %.");
        }

        var cleanName = string.IsNullOrWhiteSpace(name) ? $"Oferta {product.Name}" : name.Trim();
        var cleanReason = string.IsNullOrWhiteSpace(reason) ? "Oferta creada por el asistente anti-pérdidas." : reason.Trim();
        return new ProductPromotion
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProductId = product.Id,
            LotId = lotId,
            Name = Truncate(cleanName, NameMaxLength),
            Reason = Truncate(cleanReason, ReasonMaxLength),
            DiscountPercent = discountPercent,
            UnitPrice = unitPrice,
            RegularPrice = product.Price,
            ValidFrom = validFrom,
            ValidTo = validTo,
            IsActive = true,
            CreatedAtUtc = nowUtc,
            CreatedBy = userId,
        };
    }

    public bool IsEffectiveOn(DateOnly date) => IsActive && ValidFrom <= date && date <= ValidTo;

    public void Cancel(DateTimeOffset nowUtc, Guid? userId)
    {
        if (!IsActive)
        {
            throw new DomainException("promotion_already_cancelled", "La oferta ya estaba terminada.");
        }

        IsActive = false;
        CancelledAtUtc = nowUtc;
        CancelledBy = userId;
    }

    public static decimal OfferPrice(decimal regularPrice, decimal discountPercent) =>
        decimal.Round(regularPrice * (100m - discountPercent) / 100m, 4, MidpointRounding.AwayFromZero);

    /// <summary>Mayor descuento entero que mantiene el precio en o sobre el costo.</summary>
    public static decimal MaxDiscountWithoutLoss(decimal regularPrice, decimal unitCost)
    {
        if (regularPrice <= 0m || unitCost <= 0m)
        {
            return MaxDiscountPercent;
        }

        var max = decimal.Floor((1m - unitCost / regularPrice) * 100m);
        return Math.Clamp(max, 0m, MaxDiscountPercent);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
