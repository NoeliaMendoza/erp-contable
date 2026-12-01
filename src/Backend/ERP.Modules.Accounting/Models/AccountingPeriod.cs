using System.Globalization;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Accounting.Models;

/// <summary>Estados de un período contable. El cierre de #36 es operativo y reversible.</summary>
public enum AccountingPeriodStatus
{
    Open,
    Closed,
}

/// <summary>
/// Período contable de una empresa (ACC-04, segunda entrega de #36). Es un rango de <b>fechas
/// contables</b> con ambos extremos incluidos, no un rango de instantes: por eso usa
/// <see cref="DateOnly"/> y nunca el reloj UTC del servidor.
/// </summary>
/// <remarks>
/// Noe confirmó períodos <b>mensuales</b>, así que las altas se generan con <see cref="ForMonth"/>.
/// La tabla sigue guardando rangos arbitrarios: cambiar la duración más adelante no toca el esquema.
/// <para>
/// En esta etapa cerrar un período <b>todavía no bloquea</b> nuevas contabilizaciones:
/// <c>AccountingPostingService</c> no consulta este catálogo (ese criterio de #36 sigue pendiente).
/// </para>
/// </remarks>
public sealed class AccountingPeriod : ITenantOwned
{
    public const int NameMaxLength = 40;
    public const int ReasonMaxLength = 300;

    private AccountingPeriod()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Primer día incluido en el período.</summary>
    public DateOnly StartDate { get; private set; }

    /// <summary>Último día incluido en el período.</summary>
    public DateOnly EndDate { get; private set; }

    public AccountingPeriodStatus Status { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? ClosedAtUtc { get; private set; }

    public Guid? ClosedBy { get; private set; }

    public DateTimeOffset? ReopenedAtUtc { get; private set; }

    public Guid? ReopenedBy { get; private set; }

    /// <summary>Motivo de la última transición; el historial completo vive en los eventos.</summary>
    public string? LastReason { get; private set; }

    public bool IsOpen => Status == AccountingPeriodStatus.Open;

    /// <summary>Período mensual alineado al mes natural, con nombre «AAAA-MM».</summary>
    public static AccountingPeriod ForMonth(Guid tenantId, int year, int month, DateTimeOffset nowUtc, Guid? userId)
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12)
        {
            throw new DomainException("period_month_invalid", "Indique un año entre 2000 y 2100 y un mes entre 1 y 12.");
        }

        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var name = start.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return Create(tenantId, name, start, end, nowUtc, userId);
    }

    public static AccountingPeriod Create(
        Guid tenantId, string? name, DateOnly startDate, DateOnly endDate, DateTimeOffset nowUtc, Guid? userId)
    {
        var label = (name ?? string.Empty).Trim();
        if (label.Length is 0 or > NameMaxLength)
        {
            throw new DomainException("period_name_invalid", $"El nombre del período admite de 1 a {NameMaxLength} caracteres.");
        }

        if (startDate > endDate)
        {
            throw new DomainException("period_range_invalid", "La fecha inicial del período no puede ser posterior a la final.");
        }

        return new AccountingPeriod
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Name = label,
            StartDate = startDate,
            EndDate = endDate,
            Status = AccountingPeriodStatus.Open,
            CreatedAtUtc = nowUtc,
            CreatedBy = userId,
        };
    }

    /// <summary>Ambos extremos incluidos: el primer y el último día pertenecen al período.</summary>
    public bool Contains(DateOnly accountingDate) => StartDate <= accountingDate && accountingDate <= EndDate;

    /// <summary>Cierre operativo: motivo opcional. No toca ningún asiento ya contabilizado.</summary>
    public void Close(string? reason, DateTimeOffset nowUtc, Guid? userId)
    {
        if (Status == AccountingPeriodStatus.Closed)
        {
            throw new ConflictException("period_already_closed", $"El período «{Name}» ya está cerrado.");
        }

        // El motivo se valida ANTES de mutar: un motivo imposible no puede dejar el período
        // cerrado a medias si la excepción se atrapa más arriba.
        var motive = NormalizeReason(reason, required: false);
        Status = AccountingPeriodStatus.Closed;
        ClosedAtUtc = nowUtc;
        ClosedBy = userId;
        LastReason = motive;
    }

    /// <summary>Reapertura: el motivo es obligatorio porque deshace una decisión de cierre.</summary>
    public void Reopen(string? reason, DateTimeOffset nowUtc, Guid? userId)
    {
        if (Status == AccountingPeriodStatus.Open)
        {
            throw new ConflictException("period_already_open", $"El período «{Name}» ya está abierto.");
        }

        var motive = NormalizeReason(reason, required: true);
        Status = AccountingPeriodStatus.Open;
        ReopenedAtUtc = nowUtc;
        ReopenedBy = userId;
        LastReason = motive;
    }

    private static string? NormalizeReason(string? reason, bool required)
    {
        var text = (reason ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return required
                ? throw new DomainException("period_reason_required", "Indique el motivo de la reapertura del período.")
                : null;
        }

        if (text.Length > ReasonMaxLength)
        {
            throw new DomainException("period_reason_invalid", $"El motivo admite hasta {ReasonMaxLength} caracteres.");
        }

        return text;
    }
}
