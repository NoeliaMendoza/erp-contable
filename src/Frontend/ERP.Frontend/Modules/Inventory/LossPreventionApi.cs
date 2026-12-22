using System.Globalization;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Inventory;

// Modelos del cliente para /api/v1/loss-prevention, /api/v1/promotions y /api/v1/assistant
// (espejo de ERP.Modules.Inventory.Contracts.LossPreventionContracts y ERP.Modules.Assistant).

public static class Money
{
    private static readonly CultureInfo Ec = CultureInfo.GetCultureInfo("es-EC");

    public static string Usd(decimal value) => "USD " + value.ToString("N2", Ec);

    public static string Qty(decimal value) => value.ToString("0.##", Ec);

    public static string Date(DateOnly value) => value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}

public sealed record ExpiringLotRow(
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
    int Severity,
    decimal? RecommendedDiscountPercent,
    decimal? RecommendedPrice,
    decimal MaxDiscountWithoutLoss,
    decimal RecoverableAmount,
    string Recommendation,
    Guid? ActivePromotionId)
{
    public string ExpiresLabel => DaysToExpire < 0
        ? $"Vencido hace {-DaysToExpire} d"
        : DaysToExpire == 0 ? "Vence hoy" : $"{Money.Date(ExpirationDate)} ({DaysToExpire} d)";

    public string SeverityLabel => Severity switch
    {
        4 => "Crítico",
        3 => "Alto",
        2 => "Medio",
        _ => "Bajo",
    };

    public bool IsUrgent => Severity >= 3;

    public bool IsCritical => Severity >= 4;

    public bool IsHigh => Severity == 3;

    // Si el producto se cuenta en unidades enteras, la proyección se muestra en unidades (19 de 20, no 19,25 de 20).
    public string AtRiskLabel => Quantity == decimal.Truncate(Quantity)
        ? $"{Money.Qty(decimal.Round(QuantityAtRisk, 0, MidpointRounding.AwayFromZero))} de {Money.Qty(Quantity)}"
        : $"{Money.Qty(QuantityAtRisk)} de {Money.Qty(Quantity)}";

    public string ValueAtRiskLabel => Money.Usd(ValueAtRisk);

    public string DiscountLabel => RecommendedDiscountPercent is { } d ? $"{d:0.##} %" : "Sin margen";

    public bool CanOffer => RecommendedDiscountPercent is not null && ActivePromotionId is null && DaysToExpire > 0;

    public bool HasOffer => ActivePromotionId is not null;
}

public sealed record IdleStockRow(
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
    Guid? ActivePromotionId)
{
    public string LastSaleLabel => LastSaleDate is { } d ? Money.Date(d) : "Nunca";

    public string ValueLabel => Money.Usd(Value);

    public string DiscountLabel => RecommendedDiscountPercent is { } d ? $"{d:0.##} %" : "Sin margen";

    public bool CanOffer => RecommendedDiscountPercent is not null && ActivePromotionId is null;

    public bool HasOffer => ActivePromotionId is not null;
}

public sealed record CommercialCandidateRow(
    Guid ProductId,
    string Sku,
    string ProductName,
    decimal Quantity,
    decimal? DaysOfStock,
    decimal Value,
    decimal? RecommendedDiscountPercent)
{
    public string Display => $"{ProductName} ({Money.Usd(Value)} en stock)";
}

public sealed record CommercialDateRow(string Name, DateOnly Date, int DaysAway, string Tip, IReadOnlyList<CommercialCandidateRow> Candidates)
{
    public string WhenLabel => DaysAway == 0 ? "Hoy" : $"{Money.Date(Date)}, en {DaysAway} d";

    public bool HasCandidates => Candidates.Count > 0;
}

public sealed record LossSummary(
    DateOnly AsOf,
    decimal ValueAtRisk,
    decimal ExpiredValue,
    decimal IdleValue,
    decimal RecoverableAmount,
    int LotsAtRisk,
    int ActivePromotions);

public sealed record LossReport(
    LossSummary Summary,
    IReadOnlyList<ExpiringLotRow> ExpiringLots,
    IReadOnlyList<IdleStockRow> IdleStock,
    IReadOnlyList<CommercialDateRow> CommercialDates);

public sealed record CreatePromotion(
    Guid ProductId,
    decimal DiscountPercent,
    DateOnly ValidTo,
    DateOnly? ValidFrom = null,
    string? Name = null,
    string? Reason = null,
    Guid? LotId = null);

public sealed record PromotionPreviewItem(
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
    string? Problem)
{
    public string PriceLabel => $"{Money.Usd(RegularPrice)} a {Money.Usd(OfferPrice)} ({DiscountPercent:0.##} % de descuento)";

    public string RegularPriceLabel => Money.Usd(RegularPrice);

    public string OfferPriceLabel => Money.Usd(OfferPrice);

    public string DiscountLabel => $"{DiscountPercent:0.##} % de descuento";

    public string PeriodLabel => $"Del {Money.Date(ValidFrom)} al {Money.Date(ValidTo)}";

    public string MarginLabel => $"Margen por unidad {Money.Usd(MarginPerUnit)}";

    public string MarginValueLabel => Money.Usd(MarginPerUnit);

    public CreatePromotion ToRequest() => new(ProductId, DiscountPercent, ValidTo, ValidFrom, Name, Reason, LotId);
}

public sealed record PromotionRow(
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
    DateTimeOffset CreatedAtUtc)
{
    public string PriceLabel => $"{Money.Usd(UnitPrice)} ({DiscountPercent:0.##} % menos)";

    public string PeriodLabel => $"{Money.Date(ValidFrom)} al {Money.Date(ValidTo)}";

    public string StateLabel => IsEffectiveToday ? "Vigente" : "Programada";
}

public sealed record ChatTurnDto(string Role, string Text);

public sealed record ChatRequestDto(IReadOnlyList<ChatTurnDto> Messages);

public sealed record ChatResponseDto(string Reply, IReadOnlyList<PromotionPreviewItem> Proposals, IReadOnlyList<string> ToolsUsed);

public sealed record AssistantStatusDto(bool Enabled, string Model, string Message);

public sealed class LossPreventionApi(ErpApiClient api)
{
    public Task<LossReport> GetReportAsync(CancellationToken ct = default) =>
        api.GetAsync<LossReport>("api/v1/loss-prevention", ct);

    public Task<List<PromotionRow>> ListPromotionsAsync(CancellationToken ct = default) =>
        api.GetAsync<List<PromotionRow>>("api/v1/promotions?activeOnly=true", ct);

    public Task<PromotionPreviewItem> PreviewAsync(CreatePromotion request, CancellationToken ct = default) =>
        api.SendJsonAsync<PromotionPreviewItem>(HttpMethod.Post, "api/v1/promotions/preview", request, ct);

    public Task<PromotionRow> CreateAsync(CreatePromotion request, CancellationToken ct = default) =>
        api.SendJsonAsync<PromotionRow>(HttpMethod.Post, "api/v1/promotions", request, ct);

    public Task<PromotionRow> CancelAsync(Guid id, CancellationToken ct = default) =>
        api.SendJsonAsync<PromotionRow>(HttpMethod.Post, $"api/v1/promotions/{id:D}/cancel", new { }, ct);

    public Task<AssistantStatusDto> AssistantStatusAsync(CancellationToken ct = default) =>
        api.GetAsync<AssistantStatusDto>("api/v1/assistant/status", ct);

    public Task<ChatResponseDto> ChatAsync(ChatRequestDto request, CancellationToken ct = default) =>
        api.SendJsonAsync<ChatResponseDto>(HttpMethod.Post, "api/v1/assistant/chat", request, ct);
}
