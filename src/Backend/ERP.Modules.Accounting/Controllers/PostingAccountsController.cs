using ERP.Infrastructure.Web;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Accounting.Controllers;

/// <summary>
/// Cuentas por operación de la empresa activa (ACC-04, primera parte de #36): qué cuenta del plan
/// usa cada función contable. No crea cuentas: solo asigna, cambia o quita cuentas existentes.
/// </summary>
/// <remarks>
/// Lectura con <c>accounting.accounts.read</c>, porque es información del plan de cuentas.
/// Edición con <c>accounting.posting-map.write</c>: configurar las cuentas de una operación decide
/// cómo quedarán los asientos de Ventas y Compras, un alcance distinto de crear o editar una cuenta,
/// así que deliberadamente no se reutiliza <c>accounting.accounts.write</c>.
/// </remarks>
[Route(ApiRoutes.V1 + "/accounting/posting-accounts")]
[Tags("Accounting")]
public sealed class PostingAccountsController(PostingAccountMapService service) : ApiControllerBase
{
    /// <summary>Estado de las ocho funciones, configuradas o no.</summary>
    [HttpGet]
    [RequirePermission(AccountingPermissions.AccountsRead)]
    public Task<IReadOnlyList<PostingAccountResponse>> List(CancellationToken ct) => service.ListAsync(ct);

    /// <summary>Asigna o cambia la cuenta de una función. Solo afecta operaciones nuevas.</summary>
    [HttpPut("{function}")]
    [RequirePermission(AccountingPermissions.PostingMapWrite)]
    public async Task<IActionResult> Assign(
        string function,
        AssignPostingAccountRequest request,
        [FromServices] IValidator<AssignPostingAccountRequest> validator,
        CancellationToken ct)
    {
        if (Parse(function) is not { } parsed)
        {
            return InvalidFunction();
        }

        var result = await validator.ValidateAsync(request, ct);
        if (!result.IsValid)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
            }

            return ValidationProblem(ModelState);
        }

        return Ok(await service.AssignAsync(parsed, request.AccountCode, ct));
    }

    /// <summary>Quita la asignación. Los asientos ya contabilizados no cambian.</summary>
    [HttpDelete("{function}")]
    [RequirePermission(AccountingPermissions.PostingMapWrite)]
    public async Task<IActionResult> Remove(string function, CancellationToken ct) =>
        Parse(function) is { } parsed ? Ok(await service.RemoveAsync(parsed, ct)) : InvalidFunction();

    private static PostingAccountFunction? Parse(string? function) =>
        !string.IsNullOrWhiteSpace(function)
        && Enum.GetNames<PostingAccountFunction>().Any(n => string.Equals(n, function.Trim(), StringComparison.OrdinalIgnoreCase))
        && Enum.TryParse<PostingAccountFunction>(function.Trim(), true, out var parsed)
            ? parsed
            : null;

    private ActionResult InvalidFunction()
    {
        ModelState.AddModelError("function",
            "La función contable debe ser una de: " + string.Join(", ", Enum.GetNames<PostingAccountFunction>()) + ".");
        return ValidationProblem(ModelState);
    }
}
