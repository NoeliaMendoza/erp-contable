using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Models;

namespace ERP.Modules.Inventory.Services;

/// <summary>
/// Reglas del asistente anti-pérdidas, sin acceso a datos para poder probarlas solas.
/// Todo se calcula con el ritmo real de ventas: nada se inventa ni se adivina.
/// </summary>
public static class LossPreventionRules
{
    /// <summary>Días de historial de ventas usados para medir el ritmo.</summary>
    public const int SalesWindowDays = 60;

    /// <summary>Días hacia adelante en que se vigilan los vencimientos.</summary>
    public const int ExpirationHorizonDays = 90;

    /// <summary>Días sin ventas desde los que un artículo se considera quieto.</summary>
    public const int IdleDays = 60;

    /// <summary>Descuento mínimo que vale la pena ofrecer; debajo de esto no mueve la venta.</summary>
    public const decimal MinUsefulDiscount = 5m;

    public sealed record LotInput(
        Guid LotId,
        Guid WarehouseId,
        string WarehouseName,
        string LotCode,
        DateOnly ExpirationDate,
        decimal Quantity);

    public sealed record LotProjection(LotInput Lot, int DaysToExpire, decimal ProjectedSold, decimal QuantityAtRisk);

    /// <summary>
    /// Proyecta qué parte de cada lote se venderá antes de vencer, despachando primero el lote que vence antes (FEFO).
    /// Un lote solo empieza a venderse cuando se acabaron los que vencen antes que él.
    /// </summary>
    public static IReadOnlyList<LotProjection> ProjectLots(IEnumerable<LotInput> lots, decimal dailySales, DateOnly today)
    {
        var result = new List<LotProjection>();
        decimal sellableBefore = 0m;
        foreach (var lot in lots.OrderBy(l => l.ExpirationDate).ThenBy(l => l.LotCode, StringComparer.Ordinal))
        {
            var days = lot.ExpirationDate.DayNumber - today.DayNumber;
            if (days < 0)
            {
                // Vencido: ya no puede despacharse y no consume demanda.
                result.Add(new LotProjection(lot, days, 0m, lot.Quantity));
                continue;
            }

            var demandUntilExpiry = dailySales * days;
            var available = Math.Max(0m, demandUntilExpiry - sellableBefore);
            var sold = Math.Min(lot.Quantity, available);
            sellableBefore += sold;
            result.Add(new LotProjection(lot, days, Round4(sold), Round4(lot.Quantity - sold)));
        }

        return result;
    }

    public static LossRiskSeverity Severity(int daysToExpire, decimal quantity, decimal atRisk)
    {
        if (atRisk <= 0m)
        {
            return LossRiskSeverity.Low;
        }

        if (daysToExpire <= 15)
        {
            return LossRiskSeverity.Critical;
        }

        var share = quantity == 0m ? 0m : atRisk / quantity;
        return share >= 0.5m ? LossRiskSeverity.High : LossRiskSeverity.Medium;
    }

    /// <summary>
    /// Descuento sugerido: más fuerte cuanto más cerca está el vencimiento y mayor es la parte que no se venderá,
    /// limitado al máximo que mantiene el precio sobre el costo. Devuelve null si ningún descuento útil evita la pérdida.
    /// </summary>
    public static decimal? RecommendedDiscount(int daysToExpire, decimal quantity, decimal atRisk, decimal price, decimal unitCost)
    {
        if (atRisk <= 0m || price <= 0m)
        {
            return null;
        }

        var share = quantity == 0m ? 0m : atRisk / quantity;
        decimal wanted = daysToExpire switch
        {
            <= 7 => 35m,
            <= 15 => 25m,
            _ when share >= 0.6m => 25m,
            _ when share >= 0.3m => 15m,
            _ => 10m,
        };

        var capped = Math.Min(wanted, ProductPromotion.MaxDiscountWithoutLoss(price, unitCost));
        return capped >= MinUsefulDiscount ? capped : null;
    }

    public static string ExpiringRecommendation(
        string productName, string lotCode, int daysToExpire, decimal atRisk, decimal? discount, decimal? offerPrice, decimal unitCost)
    {
        if (daysToExpire < 0)
        {
            return $"El lote {lotCode} ya venció y no puede venderse. Sepárelo y gestione el cambio o la nota de crédito con el proveedor.";
        }

        if (atRisk <= 0m)
        {
            return $"Al ritmo actual el lote {lotCode} se vende antes de vencer. Despáchelo primero (FEFO).";
        }

        var risk = $"{atRisk:0.##} unidades de {productName} no alcanzan a venderse antes de vencer en {daysToExpire} días.";
        if (discount is { } d && offerPrice is { } p)
        {
            return $"{risk} Póngalo en oferta con {d:0} % (USD {p:0.00}): sigue sobre el costo de USD {unitCost:0.00} y despache este lote primero.";
        }

        return $"{risk} El margen no permite descuento sin pérdida: ofrézcalo en combo con un producto de alta rotación, "
            + "trasládelo a la bodega que más lo vende o negocie el cambio con el proveedor.";
    }

    public static decimal? IdleDiscount(decimal price, decimal unitCost)
    {
        var capped = Math.Min(15m, ProductPromotion.MaxDiscountWithoutLoss(price, unitCost));
        return capped >= MinUsefulDiscount ? capped : null;
    }

    public static string IdleRecommendation(int daysWithoutSales, decimal value, decimal? discount, decimal? offerPrice)
    {
        var lead = daysWithoutSales >= 9999
            ? $"Nunca se ha vendido y tiene USD {value:0.00} parados en bodega."
            : $"Lleva {daysWithoutSales} días sin venderse y tiene USD {value:0.00} parados en bodega.";
        return discount is { } d && offerPrice is { } p
            ? $"{lead} Una oferta de {d:0} % (USD {p:0.00}) libera ese dinero sin vender bajo el costo."
            : $"{lead} Exhíbalo junto a la caja o en combo; el margen no permite un descuento útil.";
    }

    private static decimal Round4(decimal value) => decimal.Round(value, 4, MidpointRounding.AwayFromZero);
}
