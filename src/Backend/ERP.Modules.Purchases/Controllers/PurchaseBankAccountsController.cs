using ERP.Infrastructure.Web;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Purchases.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Purchases.Controllers;

[Route(ApiRoutes.V1 + "/purchase-bank-accounts")]
[Tags("Purchases")]
public sealed class PurchaseBankAccountsController(PurchaseBankAccountService service) : ApiControllerBase
{
    [HttpGet]
    [RequirePermission(PurchasesPermissions.PaymentsRegister)]
    public Task<List<PurchaseBankAccountResponse>> List(CancellationToken ct) => service.ListActiveAsync(ct);

    [HttpPost]
    [RequirePermission(PurchasesPermissions.BanksManage)]
    public Task<PurchaseBankAccountResponse> Create(CreatePurchaseBankAccountRequest request, CancellationToken ct) =>
        service.CreateAsync(request, ct);

    [HttpPatch("{id:guid}/status")]
    [RequirePermission(PurchasesPermissions.BanksManage)]
    public Task<PurchaseBankAccountResponse> SetStatus(Guid id, SetPurchaseBankAccountStatusRequest request, CancellationToken ct) =>
        service.SetStatusAsync(id, request.IsActive, ct);
}
