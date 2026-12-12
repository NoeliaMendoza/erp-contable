using System.Globalization;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Accounting;

// Espejo del contrato HTTP de «Períodos contables»; no referencia la implementación del backend.

/// <summary>Un período contable de la empresa activa, con ambos extremos incluidos.</summary>
public sealed record AccountingPeriodItem(
    Guid Id, string Name, DateOnly StartDate, DateOnly EndDate, string Status,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? ClosedAtUtc, DateTimeOffset? ReopenedAtUtc, string? LastReason)
{
    public bool IsOpen => Status == "Open";

    public string StatusLabel => Status switch
    {
        "Open" => "Abierto",
        "Closed" => "Cerrado",
        _ => Status,
    };

    public string RangeLabel => $"{Dates.Day(StartDate)} a {Dates.Day(EndDate)}";

    public string LastReasonLabel => LastReason ?? string.Empty;
}

/// <summary>Una transición registrada en el historial del período.</summary>
public sealed record AccountingPeriodEventItem(
    Guid Id, Guid PeriodId, string Action, string? Reason, DateTimeOffset AtUtc, Guid? ByUser)
{
    public string ActionLabel => Action switch
    {
        "Created" => "Creado",
        "Closed" => "Cerrado",
        "Reopened" => "Reabierto",
        _ => Action,
    };

    public string AtLabel => AtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture);

    public string ReasonLabel => Reason ?? "Sin motivo";

    public string UserLabel => ByUser is { } user ? user.ToString() : "No registrado";
}

/// <summary>Resultado de generar un año: lo que se creó y lo que ya existía y se dejó intacto.</summary>
public sealed record GenerateYearResult(int Year, int Created, int Skipped, IReadOnlyList<AccountingPeriodItem> Periods);

internal static class Dates
{
    public static string Day(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture);
}

public sealed class PeriodsApi(ErpApiClient api)
{
    private const string Route = "api/v1/accounting/periods";

    public Task<PagedResult<AccountingPeriodItem>> ListAsync(int page, int pageSize, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<AccountingPeriodItem>>($"{Route}?page={page}&pageSize={pageSize}", ct);

    public Task<IReadOnlyList<AccountingPeriodEventItem>> HistoryAsync(Guid id, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<AccountingPeriodEventItem>>($"{Route}/{id}/history", ct);

    public Task<AccountingPeriodItem> CreateMonthAsync(int year, int month, CancellationToken ct = default) =>
        api.SendJsonAsync<AccountingPeriodItem>(HttpMethod.Post, Route, new { year, month }, ct);

    public Task<GenerateYearResult> GenerateYearAsync(int year, CancellationToken ct = default) =>
        api.SendJsonAsync<GenerateYearResult>(HttpMethod.Post, $"{Route}/generate-year", new { year }, ct);

    public Task<AccountingPeriodItem> CloseAsync(Guid id, string? reason, CancellationToken ct = default) =>
        api.SendJsonAsync<AccountingPeriodItem>(HttpMethod.Post, $"{Route}/{id}/close", new { reason }, ct);

    public Task<AccountingPeriodItem> ReopenAsync(Guid id, string reason, CancellationToken ct = default) =>
        api.SendJsonAsync<AccountingPeriodItem>(HttpMethod.Post, $"{Route}/{id}/reopen", new { reason }, ct);
}
