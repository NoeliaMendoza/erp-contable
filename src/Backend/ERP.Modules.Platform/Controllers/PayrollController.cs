using System.Text.Json.Serialization;
using ERP.Infrastructure.Web;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Services;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Platform.Controllers;

[Route(ApiRoutes.V1 + "/payroll")]
public sealed class PayrollController(PayrollService service) : ApiControllerBase
{
    [HttpGet("employees")]
    [RequirePermission(PayrollPermissions.EmployeesRead)]
    public Task<IReadOnlyList<PayrollEmployeeResponse>> Employees(CancellationToken ct) => service.ListEmployeesAsync(ct);

    [HttpPost("employees")]
    [RequirePermission(PayrollPermissions.EmployeesWrite)]
    public async Task<IActionResult> CreateEmployee(SavePayrollEmployeeRequest request, [FromServices] IValidator<SavePayrollEmployeeRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return StatusCode(201, await service.SaveEmployeeAsync(null, request, ct));
    }

    [HttpPut("employees/{id:guid}")]
    [RequirePermission(PayrollPermissions.EmployeesWrite)]
    public async Task<IActionResult> UpdateEmployee(Guid id, SavePayrollEmployeeRequest request, [FromServices] IValidator<SavePayrollEmployeeRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return Ok(await service.SaveEmployeeAsync(id, request, ct));
    }

    [HttpPatch("employees/{id:guid}/status")]
    [RequirePermission(PayrollPermissions.EmployeesWrite)]
    public Task<PayrollEmployeeResponse> SetEmployeeStatus(Guid id, SetPayrollEmployeeStatusRequest request, CancellationToken ct) => service.SetEmployeeStatusAsync(id, request.IsActive, ct);

    [HttpGet("employees/{id:guid}/movements")]
    [RequirePermission(PayrollPermissions.EmployeesRead)]
    public Task<IReadOnlyList<PayrollLineResponse>> EmployeeMovements(Guid id, [FromQuery] int? year, [FromQuery] int? month, CancellationToken ct) => service.EmployeeMovementsAsync(id, year, month, ct);

    [HttpGet("concepts")]
    [RequirePermission(PayrollPermissions.ConceptsRead)]
    public Task<IReadOnlyList<PayrollConceptResponse>> Concepts(CancellationToken ct) => service.ListConceptsAsync(ct);

    [HttpPost("concepts")]
    [RequirePermission(PayrollPermissions.ConceptsWrite)]
    public async Task<IActionResult> CreateConcept(SavePayrollConceptRequest request, [FromServices] IValidator<SavePayrollConceptRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return StatusCode(201, await service.SaveConceptAsync(null, request, ct));
    }

    [HttpPut("concepts/{id:guid}")]
    [RequirePermission(PayrollPermissions.ConceptsWrite)]
    public async Task<IActionResult> UpdateConcept(Guid id, SavePayrollConceptRequest request, [FromServices] IValidator<SavePayrollConceptRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return Ok(await service.SaveConceptAsync(id, request, ct));
    }

    [HttpGet("concepts/{id:guid}/parameters")]
    [RequirePermission(PayrollPermissions.ConceptsRead)]
    public Task<IReadOnlyList<PayrollParameterVersionResponse>> Parameters(Guid id, CancellationToken ct) => service.ListParameterVersionsAsync(id, ct);

    [HttpPost("concepts/{id:guid}/parameters")]
    [RequirePermission(PayrollPermissions.ConceptsWrite)]
    public async Task<IActionResult> AddParameter(Guid id, SavePayrollParameterVersionRequest request, [FromServices] IValidator<SavePayrollParameterVersionRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return StatusCode(201, await service.AddParameterVersionAsync(id, request, ct));
    }

    [HttpGet("novelties")]
    [RequirePermission(PayrollPermissions.NoveltiesRead)]
    public Task<IReadOnlyList<PayrollNoveltyResponse>> Novelties([FromQuery] int year, [FromQuery] int month, CancellationToken ct) => service.ListNoveltiesAsync(year, month, ct);

    [HttpPost("novelties")]
    [RequirePermission(PayrollPermissions.NoveltiesWrite)]
    public async Task<IActionResult> CreateNovelty(CreatePayrollNoveltyRequest request, [FromServices] IValidator<CreatePayrollNoveltyRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return StatusCode(201, await service.CreateNoveltyAsync(request, ct));
    }

    [HttpGet("runs")]
    [RequirePermission(PayrollPermissions.RunsRead)]
    public Task<IReadOnlyList<PayrollRunResponse>> Runs([FromQuery] int? year, [FromQuery] int? month, CancellationToken ct) => service.ListRunsAsync(year, month, ct);

    [HttpGet("runs/{id:guid}")]
    [RequirePermission(PayrollPermissions.RunsRead)]
    public Task<PayrollRunResponse> Run(Guid id, CancellationToken ct) => service.GetRunAsync(id, ct);

    [HttpPost("runs/generate")]
    [RequirePermission(PayrollPermissions.RunsGenerate)]
    public async Task<IActionResult> Generate(GeneratePayrollRunRequest request, [FromServices] IValidator<GeneratePayrollRunRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return Ok(await service.GenerateAsync(request.Year, request.Month, request.AccountingDate, ct));
    }

    [HttpPost("runs/{id:guid}/post")]
    [RequirePermission(PayrollPermissions.RunsPost)]
    public Task<PayrollRunResponse> Post(Guid id, CancellationToken ct) => service.PostAsync(id, ct);

    [HttpPost("runs/{id:guid}/corrections")]
    [RequirePermission(PayrollPermissions.RunsCorrect)]
    public async Task<IActionResult> Correction(Guid id, CreatePayrollCorrectionRequest request, [FromServices] IValidator<CreatePayrollCorrectionRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(request, validator, ct) is { } invalid) return invalid;
        return StatusCode(201, await service.CreateCorrectionAsync(id, request, ct));
    }

    [HttpGet("obligations")]
    [RequirePermission(PayrollPermissions.ObligationsRead)]
    public Task<IReadOnlyList<PayrollObligationResponse>> Obligations([FromQuery] int? year, [FromQuery] int? month, CancellationToken ct) => service.ListObligationsAsync(year, month, ct);
}

public sealed record SetPayrollEmployeeStatusRequest([property: JsonRequired] bool IsActive);
