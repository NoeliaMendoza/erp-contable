using ERP.Infrastructure.Web;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Services;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Platform.Controllers;

/// <summary>Contribuyentes (RUC), establecimientos y puntos de emisión SRI de la empresa activa.</summary>
[Route(ApiRoutes.V1 + "/tenant/taxpayers")]
[Tags("Platform")]
public sealed class TaxpayersController(PlatformService service) : ApiControllerBase
{
    [HttpGet]
    [RequirePermission(PlatformPermissions.TaxpayersRead)]
    public Task<IReadOnlyList<TaxpayerResponse>> List(CancellationToken ct) => service.ListTaxpayersAsync(ct);

    [HttpPut("{id:guid}")]
    [RequirePermission(PlatformPermissions.TaxpayersManage)]
    public async Task<IActionResult> Update(Guid id, UpdateTaxpayerRequest request,
        [FromServices] IValidator<UpdateTaxpayerRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return Ok(await service.UpdateTaxpayerAsync(id, request, ct));
    }

    [HttpPost("establishments")]
    [RequirePermission(PlatformPermissions.TaxpayersManage)]
    [ProducesResponseType<EstablishmentResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateEstablishment(CreateEstablishmentRequest request,
        [FromServices] IValidator<CreateEstablishmentRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        var created = await service.CreateEstablishmentAsync(request, ct);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPut("establishments/{id:guid}")]
    [RequirePermission(PlatformPermissions.TaxpayersManage)]
    public async Task<IActionResult> UpdateEstablishment(Guid id, UpdateEstablishmentRequest request,
        [FromServices] IValidator<UpdateEstablishmentRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return Ok(await service.UpdateEstablishmentAsync(id, request, ct));
    }

    [HttpPost("emission-points")]
    [RequirePermission(PlatformPermissions.TaxpayersManage)]
    [ProducesResponseType<EmissionPointResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateEmissionPoint(CreateEmissionPointRequest request,
        [FromServices] IValidator<CreateEmissionPointRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        var created = await service.CreateEmissionPointAsync(request, ct);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPut("emission-points/{id:guid}")]
    [RequirePermission(PlatformPermissions.TaxpayersManage)]
    public async Task<IActionResult> UpdateEmissionPoint(Guid id, UpdateEmissionPointRequest request,
        [FromServices] IValidator<UpdateEmissionPointRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return Ok(await service.UpdateEmissionPointAsync(id, request, ct));
    }
}
