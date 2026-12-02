using ERP.Infrastructure.Web;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Accounting.Controllers;

/// <summary>
/// Contabilización de asientos manuales en la empresa activa (#36). No expone edición ni borrado:
/// una vez contabilizados, los asientos quedan inmutables en el libro diario.
/// </summary>
[Route(ApiRoutes.V1 + "/accounting/manual-entries")]
[Tags("Accounting")]
public sealed class ManualJournalEntriesController(ManualJournalService service) : ApiControllerBase
{
    [HttpPost]
    [RequirePermission(AccountingPermissions.EntriesPost)]
    [ProducesResponseType<ManualJournalEntryResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ManualJournalEntryResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Create(
        CreateManualJournalEntryRequest request,
        [FromServices] IValidator<CreateManualJournalEntryRequest> validator,
        CancellationToken ct = default)
    {
        var validation = await validator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            foreach (var error in validation.Errors)
            {
                ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
            }

            return ValidationProblem(ModelState);
        }

        var created = await service.CreateAsync(request, ct);
        return created.AlreadyProcessed
            ? Ok(created)
            : CreatedAtAction(nameof(JournalEntriesController.Get), "JournalEntries", new { id = created.Id }, created);
    }
}
