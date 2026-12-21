namespace ERP.Modules.Inventory.Contracts;

/// <summary>Gravedad de un riesgo de pérdida detectado por el asistente anti-pérdidas.</summary>
public enum LossRiskSeverity
{
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4,
}

/// <summary>
/// Lote con fecha de vencimiento cercana. Se compara el saldo con el ritmo real de ventas del artículo
/// (consumiendo primero los lotes que vencen antes) para estimar cuánto no alcanzará a venderse.
/// </summary>
public sealed record ExpiringLotInsight(
    Guid LotId,
    Guid ProductId,
    string Sku,
    string ProductName,
    Guid WarehouseId,
    string WarehouseName,
    string LotCode,
    DateOnly ExpirationDate,
    int DaysToExpire,
    decimal Quantity,
    decimal UnitCost,
    decimal RegularPrice,
    decimal DailySales,
    decimal ProjectedSold,
    decimal QuantityAtRisk,
    decimal ValueAtRisk,
    LossRiskSeverity Severity,
    decimal? RecommendedDiscountPercent,
    decimal? RecommendedPrice,
    decimal MaxDiscountWithoutLoss,
    decimal RecoverableAmount,
    string Recommendation,
    Guid? ActivePromotionId);

/// <summary>Artículo con existencia que no se vende hace tiempo: dinero inmovilizado.</summary>
public sealed record IdleStockInsight(
    Guid ProductId,
    string Sku,
    string ProductName,
    decimal Quantity,
    decimal UnitCost,
    decimal Value,
    DateOnly? LastSaleDate,
    int DaysWithoutSales,
    decimal RegularPrice,
    decimal? RecommendedDiscountPercent,
    decimal? RecommendedPrice,
    string Recommendation,
    Guid? ActivePromotionId);

/// <summary>Artículo con exceso de existencia que conviene impulsar en una fecha comercial.</summary>
public sealed record CommercialCandidate(
    Guid ProductId,
    string Sku,
    string ProductName,
    decimal Quantity,
    decimal? DaysOfStock,
    decimal Value,
    decimal? RecommendedDiscountPercent);

/// <summary>Fecha comercial próxima (Ecuador) con una sugerencia y los artículos a impulsar.</summary>
public sealed record CommercialDateInsight(
    string Name,
    DateOnly Date,
    int DaysAway,
    string Tip,
    IReadOnlyList<CommercialCandidate> Candidates);

/// <summary>Totales del panel anti-pérdidas.</summary>
public sealed record LossPreventionSummary(
    DateOnly AsOf,
    decimal ValueAtRisk,
    decimal ExpiredValue,
    decimal IdleValue,
    decimal RecoverableAmount,
    int LotsAtRisk,
    int ActivePromotions);

public sealed record LossPreventionReport(
    LossPreventionSummary Summary,
    IReadOnlyList<ExpiringLotInsight> ExpiringLots,
    IReadOnlyList<IdleStockInsight> IdleStock,
    IReadOnlyList<CommercialDateInsight> CommercialDates);

/// <summary>Coincidencia de búsqueda de artículos para el asistente.</summary>
public sealed record ProductLookup(Guid ProductId, string Sku, string Name, decimal Price, bool TracksInventory);

/// <summary>Saldo de un lote dentro del detalle de ventas de un artículo.</summary>
public sealed record ProductLotSnapshot(string LotCode, string WarehouseName, DateOnly ExpirationDate, int DaysToExpire, decimal Quantity);

/// <summary>Ritmo de ventas, existencia y ofertas de un artículo.</summary>
public sealed record ProductSalesInsight(
    Guid ProductId,
    string Sku,
    string Name,
    decimal RegularPrice,
    decimal UnitCost,
    decimal StockOnHand,
    decimal SoldLast30Days,
    decimal SoldLast60Days,
    decimal DailySales,
    decimal? DaysOfStock,
    DateOnly? LastSaleDate,
    decimal MaxDiscountWithoutLoss,
    IReadOnlyList<ProductLotSnapshot> Lots,
    IReadOnlyList<PromotionSummary> ActivePromotions);

/// <summary>Solicitud de oferta anti-pérdidas.</summary>
public sealed record CreatePromotionRequest(
    Guid ProductId,
    decimal DiscountPercent,
    DateOnly ValidTo,
    DateOnly? ValidFrom = null,
    string? Name = null,
    string? Reason = null,
    Guid? LotId = null);

/// <summary>Resultado de simular una oferta sin guardarla: lo que verá el usuario antes de confirmar.</summary>
public sealed record PromotionPreview(
    Guid ProductId,
    string Sku,
    string ProductName,
    string Name,
    string Reason,
    decimal RegularPrice,
    decimal DiscountPercent,
    decimal OfferPrice,
    decimal UnitCost,
    decimal MarginPerUnit,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    Guid? LotId,
    bool IsValid,
    string? Problem);

public sealed record PromotionSummary(
    Guid Id,
    Guid ProductId,
    string Sku,
    string ProductName,
    string Name,
    string Reason,
    decimal DiscountPercent,
    decimal UnitPrice,
    decimal RegularPrice,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    bool IsActive,
    bool IsEffectiveToday,
    DateTimeOffset CreatedAtUtc);

/// <summary>Consultas del asistente anti-pérdidas, para el panel y para el bot (que nunca guarda nada por su cuenta).</summary>
public interface ILossPreventionAdvisor
{
    Task<LossPreventionReport> GetReportAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ProductLookup>> FindProductsAsync(string term, CancellationToken cancellationToken);

    Task<ProductSalesInsight> GetProductSalesAsync(Guid productId, CancellationToken cancellationToken);

    Task<PromotionPreview> PreviewPromotionAsync(CreatePromotionRequest request, CancellationToken cancellationToken);

    Task<IReadOnlyList<PromotionSummary>> ListPromotionsAsync(bool activeOnly, CancellationToken cancellationToken);
}
