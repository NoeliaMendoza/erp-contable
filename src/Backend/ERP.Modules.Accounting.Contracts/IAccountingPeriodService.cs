namespace ERP.Modules.Accounting.Contracts;

/// <summary>Estados de un período contable. El cierre operativo de #36 es reversible.</summary>
public enum AccountingPeriodStatus
{
    Open,
    Closed,
}

/// <summary>
/// Período contable de la empresa activa (ACC-04, #36). Rango de fechas contables
/// (<see cref="DateOnly"/>, fecha local de Ecuador) con ambos extremos incluidos.
/// </summary>
/// <param name="Id">Identificador del período en la empresa activa.</param>
/// <param name="Name">Etiqueta para mostrar, p. ej. «2026-11».</param>
/// <param name="StartDate">Primer día incluido en el período.</param>
/// <param name="EndDate">Último día incluido en el período.</param>
/// <param name="Status">Estado actual (<see cref="AccountingPeriodStatus.Open"/> o <see cref="AccountingPeriodStatus.Closed"/>).</param>
public sealed record AccountingPeriodInfo(
    Guid Id,
    string Name,
    DateOnly StartDate,
    DateOnly EndDate,
    AccountingPeriodStatus Status);

/// <summary>
/// Consulta y validación de períodos contables de la empresa activa (ACC-04, #36).
/// La empresa se toma siempre del <c>ITenantContext</c> confiable del servidor: ningún parámetro
/// la recibe y nunca se crean períodos automáticamente ni se presume que una fecha sin período está abierta.
/// </summary>
/// <remarks>
/// <see cref="IAccountingPostingService.PostAsync"/> ya invoca <see cref="RequireOpenForPostingAsync"/>
/// para todo asiento nuevo (después de resolver reintentos idempotentes), por lo que Ventas y Compras
/// no necesitan validar el período por separado salvo que deseen mostrar o preconsultar su estado.
/// Un rechazo devuelve 422 con <c>period_not_found</c> o <c>period_closed</c>.
/// </remarks>
public interface IAccountingPeriodService
{
    /// <summary>
    /// Período que contiene <paramref name="accountingDate"/>, o <c>null</c> si ninguno la contiene.
    /// Solo consulta: no toma bloqueos, no crea períodos ni presume estado abierto.
    /// </summary>
    Task<AccountingPeriodInfo?> FindByDateAsync(DateOnly accountingDate, CancellationToken cancellationToken);

    /// <summary>
    /// Exige un período abierto para <paramref name="accountingDate"/> y toma un bloqueo compartido
    /// (<c>FOR SHARE</c>) sobre esa fila hasta el fin de la transacción en curso, impidiendo que un
    /// cierre concurrente cambie el estado antes de guardar. Lee el estado vigente directamente de la base.
    /// Requiere una transacción activa del <c>DbContext</c> o un <c>SharedTenantTransactionContext</c> activo.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No existe una transacción activa del <c>DbContext</c> ni una transacción compartida activa que
    /// pueda retener el bloqueo <c>FOR SHARE</c> hasta el commit del asiento.
    /// </exception>
    /// <exception cref="ERP.BuildingBlocks.Domain.DomainException">
    /// <c>period_not_found</c> (422) si no existe un período que contenga esa fecha, o
    /// <c>period_closed</c> (422) si el período está cerrado.
    /// </exception>
    Task<AccountingPeriodInfo> RequireOpenForPostingAsync(DateOnly accountingDate, CancellationToken cancellationToken);

    /// <summary>Listado paginado de períodos de la empresa activa, del más reciente al más antiguo.</summary>
    Task<IReadOnlyList<AccountingPeriodInfo>> ListAsync(int page, int pageSize, CancellationToken cancellationToken);
}
