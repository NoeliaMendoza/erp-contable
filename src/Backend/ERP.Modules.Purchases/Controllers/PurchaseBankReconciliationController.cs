using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Purchases.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ERP.Modules.Purchases.Controllers;

[Route(ApiRoutes.V1 + "/purchase-bank-accounts/{bankId:guid}/reconciliation")]
[Tags("Purchases")]
[RequirePermission(PurchasesPermissions.BanksManage)]
public sealed class PurchaseBankReconciliationController(PurchaseBankReconciliationService service) : ApiControllerBase
{
    [HttpGet("/" + ApiRoutes.V1 + "/treasury/account-balances")]
    public Task<IReadOnlyList<TreasuryAccountBalanceResponse>> Balances([FromQuery, BindRequired] DateOnly asOf, CancellationToken ct) =>
        service.ListBalancesAsync(asOf, ct);

    [HttpGet("summary")]
    public Task<BankReconciliationSummaryResponse> Summary(Guid bankId, [FromQuery, BindRequired] DateOnly from,
        [FromQuery, BindRequired] DateOnly to, CancellationToken ct) =>
        service.GetSummaryAsync(bankId, from, to, ct);

    [HttpGet("movements")]
    public Task<PagedResult<BankMovementResponse>> Movements(Guid bankId, [FromQuery] bool reconciled = false,
        [FromQuery] int page = 1, [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, [FromQuery] bool discarded = false, CancellationToken ct = default) =>
        service.ListMovementsAsync(bankId, reconciled, new PageRequest(page, pageSize), ct, from, to, discarded);

    [HttpGet("payments")]
    public Task<PagedResult<PendingBankPaymentResponse>> Payments(Guid bankId, [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize, [FromQuery] Guid? movementId = null, CancellationToken ct = default) =>
        service.ListPendingPaymentsAsync(bankId, new PageRequest(page, pageSize), ct, movementId);

    [HttpPost("movements/{movementId:guid}/match")]
    public Task<BankMovementResponse> Match(Guid bankId, Guid movementId, ReconcileBankMovementRequest request, CancellationToken ct) =>
        service.ReconcileAsync(bankId, movementId, request.PaymentId, ct);

    [HttpGet("movements/{movementId:guid}/journal-candidates")]
    public Task<PagedResult<LedgerMatchLine>> JournalCandidates(Guid bankId, Guid movementId, [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize, CancellationToken ct = default) =>
        service.ListJournalCandidatesAsync(bankId, movementId, new PageRequest(page, pageSize), ct);

    [HttpPost("movements/{movementId:guid}/match-journal-line")]
    public Task<BankMovementResponse> MatchJournalLine(Guid bankId, Guid movementId, ReconcileBankJournalLineRequest request, CancellationToken ct) =>
        service.ReconcileJournalLineAsync(bankId, movementId, request, ct);

    [HttpGet("movements/{movementId:guid}/collection-candidates")]
    public Task<PagedResult<BankCollectionInfo>> CollectionCandidates(Guid bankId, Guid movementId, [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize, CancellationToken ct = default) =>
        service.ListCollectionCandidatesAsync(bankId, movementId, new PageRequest(page, pageSize), ct);

    [HttpPost("movements/{movementId:guid}/match-collection")]
    public Task<BankMovementResponse> MatchCollection(Guid bankId, Guid movementId, ReconcileBankCollectionRequest request, CancellationToken ct) =>
        service.ReconcileCollectionAsync(bankId, movementId, request.CollectionId, ct);

    [HttpPost("movements/{movementId:guid}/discard")]
    public Task<BankMovementResponse> Discard(Guid bankId, Guid movementId, DiscardBankMovementRequest request, CancellationToken ct) =>
        service.DiscardAsync(bankId, movementId, request.Reason, ct);
}
