using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Accounting.Controllers;

/// <summary>
/// Períodos contables de la empresa activa (ACC-04, #36): catálogo mensual, cierre, reapertura e historial.
/// </summary>
/// <remarks>
/// <para>
/// Cerrar un período impide registrar asientos nuevos cuya fecha contable caiga en ese rango
/// (<c>period_closed</c>, 422), sin alterar asientos existentes ni romper reintentos idempotentes.
/// Si hay contabilizaciones en curso sobre ese período al cerrar, la operación espera de forma acotada
/// y puede responder 409 (<c>period_close_busy</c>).
/// </para>
/// <para>
/// Permisos reutilizados, sin inventar códigos nuevos: la consulta usa
/// <c>accounting.entries.read</c>, el mismo permiso del libro diario, porque el calendario contable
/// se lee junto con los asientos; administrar usa <c>accounting.periods.close</c>, que ya estaba
/// declarado en el catálogo de permisos del módulo. El rol «Consulta» no incluye hoy
/// <c>accounting.entries.read</c> y <b>no se modifica aquí</b>: concederlo es una decisión del
/// equipo, no un efecto secundario de esta entrega.
/// </para>
/// </remarks>
[Route(ApiRoutes.V1 + "/accounting/periods")]
[Tags("Accounting")]
public sealed class AccountingPeriodsController(AccountingPeriodService service) : ApiControllerBase
{
    /// <summary>Listado paginado, del período más reciente al más antiguo.</summary>
    [HttpGet]
    [RequirePermission(AccountingPermissions.EntriesRead)]
    public Task<PagedResult<AccountingPeriodResponse>> List(
        [FromQuery] int page = 1, [FromQuery] int pageSize = PageRequest.DefaultPageSize, CancellationToken ct = default) =>
        service.ListAsync(new PageRequest(page, pageSize), ct);

    [HttpGet("{id:guid}")]
    [RequirePermission(AccountingPermissions.EntriesRead)]
    public Task<AccountingPeriodResponse> Get(Guid id, CancellationToken ct) => service.GetAsync(id, ct);

    /// <summary>Historial de creación, cierres y reaperturas del período.</summary>
    [HttpGet("{id:guid}/history")]
    [RequirePermission(AccountingPermissions.EntriesRead)]
    public Task<IReadOnlyList<AccountingPeriodEventResponse>> History(Guid id, CancellationToken ct) =>
        service.HistoryAsync(id, ct);

    /// <summary>Crea un período mensual. El servidor calcula el rango natural del mes.</summary>
    [HttpPost]
    [RequirePermission(AccountingPermissions.PeriodsClose)]
    [ProducesResponseType<AccountingPeriodResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(
        CreateAccountingPeriodRequest request,
        [FromServices] IValidator<CreateAccountingPeriodRequest> validator,
        CancellationToken ct)
    {
        if (await ValidateAsync(request, validator, ct) is { } invalid)
        {
            return invalid;
        }

        var created = await service.CreateMonthAsync(request.Year, request.Month, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>
    /// Genera los doce meses del año. Los meses existentes se dejan intactos; si alguno choca con
    /// un período de otro rango no se crea ninguno, para no dejar el año a medias.
    /// </summary>
    [HttpPost("generate-year")]
    [RequirePermission(AccountingPermissions.PeriodsClose)]
    public async Task<IActionResult> GenerateYear(
        GenerateYearRequest request,
        [FromServices] IValidator<GenerateYearRequest> validator,
        CancellationToken ct)
    {
        if (await ValidateAsync(request, validator, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await service.GenerateYearAsync(request.Year, ct));
    }

    /// <summary>Cierre operativo del período, con motivo opcional.</summary>
    [HttpPost("{id:guid}/close")]
    [RequirePermission(AccountingPermissions.PeriodsClose)]
    public async Task<IActionResult> Close(
        Guid id,
        ClosePeriodRequest request,
        [FromServices] IValidator<ClosePeriodRequest> validator,
        CancellationToken ct)
    {
        if (await ValidateAsync(request, validator, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await service.CloseAsync(id, request.Reason, ct));
    }

    /// <summary>Reapertura del período; el motivo es obligatorio y queda en el historial.</summary>
    [HttpPost("{id:guid}/reopen")]
    [RequirePermission(AccountingPermissions.PeriodsClose)]
    public async Task<IActionResult> Reopen(
        Guid id,
        ReopenPeriodRequest request,
        [FromServices] IValidator<ReopenPeriodRequest> validator,
        CancellationToken ct)
    {
        if (await ValidateAsync(request, validator, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await service.ReopenAsync(id, request.Reason, ct));
    }

    private async Task<IActionResult?> ValidateAsync<T>(T request, IValidator<T> validator, CancellationToken ct)
    {
        var result = await validator.ValidateAsync(request, ct);
        if (result.IsValid)
        {
            return null;
        }

        foreach (var error in result.Errors)
        {
            ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
        }

        return ValidationProblem(ModelState);
    }
}
