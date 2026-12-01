using System.Diagnostics.CodeAnalysis;

namespace ERP.Modules.Accounting.Dtos;

/// <summary>
/// Período contable de la empresa activa. Las fechas son contables (ambos extremos incluidos);
/// los instantes de auditoría son UTC.
/// </summary>
/// <param name="Id">Identificador del período en la empresa activa.</param>
/// <param name="Name">Etiqueta del período, p. ej. «2026-11».</param>
/// <param name="StartDate">Primer día incluido.</param>
/// <param name="EndDate">Último día incluido.</param>
/// <param name="Status">`Open` o `Closed`.</param>
/// <param name="CreatedAtUtc">Instante de creación.</param>
/// <param name="ClosedAtUtc">Instante del último cierre, o null.</param>
/// <param name="ReopenedAtUtc">Instante de la última reapertura, o null.</param>
/// <param name="LastReason">Motivo de la última transición, o null.</param>
public sealed record AccountingPeriodResponse(
    Guid Id,
    string Name,
    DateOnly StartDate,
    DateOnly EndDate,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ClosedAtUtc,
    DateTimeOffset? ReopenedAtUtc,
    string? LastReason);

/// <summary>Una transición registrada del período: quién, cuándo, qué y por qué.</summary>
/// <param name="Id">Identificador del evento.</param>
/// <param name="PeriodId">Período al que pertenece.</param>
/// <param name="Action">`Created`, `Closed` o `Reopened`.</param>
/// <param name="Reason">Motivo, obligatorio solo en la reapertura.</param>
/// <param name="AtUtc">Instante UTC del hecho.</param>
/// <param name="ByUser">Usuario del contexto confiable que la ejecutó.</param>
public sealed record AccountingPeriodEventResponse(
    Guid Id,
    Guid PeriodId,
    string Action,
    string? Reason,
    DateTimeOffset AtUtc,
    Guid? ByUser);

/// <summary>
/// Resultado de generar un año completo. Nunca sobrescribe ni reabre lo que ya existe:
/// los meses ya presentes se informan en <paramref name="Skipped"/>.
/// </summary>
/// <param name="Year">Año generado.</param>
/// <param name="Created">Meses creados en esta llamada.</param>
/// <param name="Skipped">Meses que ya existían y se dejaron intactos.</param>
/// <param name="Periods">Los doce meses del año, creados o preexistentes.</param>
public sealed record GenerateYearResponse(
    int Year,
    int Created,
    int Skipped,
    IReadOnlyList<AccountingPeriodResponse> Periods);

/// <summary>
/// Alta de un período mensual. Noe confirmó períodos mensuales, así que el cuerpo indica año y mes
/// y el servidor calcula el rango natural: la pantalla no puede inventar rangos arbitrarios.
/// <c>required</c> (S6964) para que un cuerpo incompleto se rechace en lugar de completarse con 0.
/// </summary>
public sealed record CreateAccountingPeriodRequest
{
    [SetsRequiredMembers]
    public CreateAccountingPeriodRequest(int year, int month)
    {
        Year = year;
        Month = month;
    }

    public required int Year { get; init; }

    public required int Month { get; init; }
}

/// <summary>Generación de los doce meses de un año.</summary>
public sealed record GenerateYearRequest
{
    [SetsRequiredMembers]
    public GenerateYearRequest(int year) => Year = year;

    public required int Year { get; init; }
}

/// <summary>Cierre operativo: el motivo es opcional.</summary>
public sealed record ClosePeriodRequest
{
    public string? Reason { get; init; }
}

/// <summary>Reapertura: el motivo es obligatorio porque deshace una decisión de cierre.</summary>
public sealed record ReopenPeriodRequest
{
    [SetsRequiredMembers]
    public ReopenPeriodRequest(string reason) => Reason = reason;

    public required string Reason { get; init; }
}
