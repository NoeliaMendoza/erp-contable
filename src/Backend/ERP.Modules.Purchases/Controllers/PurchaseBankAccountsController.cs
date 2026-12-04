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

    [HttpGet("reconciliation")]
    [RequirePermission(PurchasesPermissions.BanksManage)]
    public Task<List<PurchaseBankAccountResponse>> ListForReconciliation(CancellationToken ct) =>
        service.ListForReconciliationAsync(ct);

    [HttpPost]
    [RequirePermission(PurchasesPermissions.BanksManage)]
    public Task<PurchaseBankAccountResponse> Create(CreatePurchaseBankAccountRequest request, CancellationToken ct) =>
        service.CreateAsync(request, ct);

    [HttpPatch("{id:guid}/status")]
    [RequirePermission(PurchasesPermissions.BanksManage)]
    public Task<PurchaseBankAccountResponse> SetStatus(Guid id, SetPurchaseBankAccountStatusRequest request, CancellationToken ct) =>
        service.SetStatusAsync(id, request.IsActive, ct);

    [HttpPost("{id:guid}/statements/preview")]
    [RequestSizeLimit(2_000_000)]
    [RequirePermission(PurchasesPermissions.BanksManage)]
    public Task<BankStatementPreview> Preview(Guid id, BankStatementCsvRequest request, CancellationToken ct) =>
        service.PreviewStatementAsync(id, request, ct);

    [HttpPost("{id:guid}/statements/import")]
    [RequestSizeLimit(2_000_000)]
    [RequirePermission(PurchasesPermissions.BanksManage)]
    public Task<BankStatementImportResponse> Import(Guid id, BankStatementCsvRequest request, CancellationToken ct) =>
        service.ImportStatementAsync(id, request, ct);
}
