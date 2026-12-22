using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Accounting.Services;

public sealed class FixedAssetService(AccountingDbContext db, ITenantContext tenant, TimeProvider clock,
    SharedTenantTransactionContext shared, IAccountingPostingService posting, IPostingAccountMap accountMap)
{
    public Task<IReadOnlyList<FixedAssetResponse>> ListAsync(CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var assets = await db.FixedAssets.AsNoTracking().OrderBy(a => a.Code).ToListAsync(token);
            return (IReadOnlyList<FixedAssetResponse>)await BuildResponsesAsync(assets, token);
        }, ct);

    public Task<FixedAssetResponse> GetAsync(Guid id, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var asset = await RequireAssetAsync(id, token);
            return (await BuildResponsesAsync([asset], token))[0];
        }, ct);

    public Task<FixedAssetDisposalResponse> GetDisposalAsync(Guid id, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var disposal = await db.FixedAssetDisposals.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, token)
                ?? throw new NotFoundException("Baja de activo", id);
            var asset = await RequireAssetAsync(disposal.AssetId, token);
            return ToResponse(disposal, asset.Code);
        }, ct);

    public Task<FixedAssetResponse> CreateAsync(SaveFixedAssetRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({$"accounting_fixed_assets:{tenant.RequireTenantId():D}"}, 0))", token);
            var asset = FixedAsset.Create(tenant.RequireTenantId(), request.Code, request.Description, request.IsLand,
                request.AcquisitionDate, request.AcquisitionCost, request.ResidualValue, request.UsefulLifeMonths,
                request.AssetAccountCode, request.AccumulatedDepreciationAccountCode, request.DepreciationExpenseAccountCode,
                request.DisposalGainAccountCode, request.DisposalLossAccountCode, request.CostCenterId, clock.GetUtcNow(), tenant.UserId);
            if (await db.FixedAssets.AnyAsync(a => a.Code == asset.Code, token))
                throw new ConflictException("fixed_asset_code_exists", "El código ya existe en esta empresa.");
            await ValidateReferencesAsync(asset, token);
            db.FixedAssets.Add(asset);
            await db.SaveChangesAsync(token);
            return (await BuildResponsesAsync([asset], token))[0];
        }, ct);

    public Task<IReadOnlyList<AssetDepreciationPreview>> PreviewAsync(int year, int month, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var period = Month(year, month);
            var assets = await db.FixedAssets.AsNoTracking().OrderBy(a => a.Code).ToListAsync(token);
            var rows = new List<AssetDepreciationPreview>();
            foreach (var asset in assets)
            {
                if (asset.IsLand || new DateOnly(period.Year, period.Month, 1) <= new DateOnly(asset.AcquisitionDate.Year, asset.AcquisitionDate.Month, 1))
                    continue;
                if (await IsDisposedAsync(asset.Id, token)) continue;
                // Lo ya contabilizado en este mes no queda pendiente (salvo que se haya reversado).
                if (await db.FixedAssetDepreciations.AnyAsync(d => d.AssetId == asset.Id && d.Period == period && d.ReversalJournalEntryId == null, token))
                    continue;
                var posted = await NetDepreciationAsync(asset.Id, period, token);
                var remaining = Math.Max(0m, asset.DepreciableAmount - posted);
                var amount = Math.Min(asset.MonthlyDepreciation, remaining);
                if (amount > 0m)
                    rows.Add(new(asset.Id, asset.Code, asset.Description, period, posted, remaining, amount));
            }
            return (IReadOnlyList<AssetDepreciationPreview>)rows;
        }, ct);

    public Task<IReadOnlyList<AssetDepreciationResponse>> ListDepreciationsAsync(int year, int month, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var period = Month(year, month);
            var rows = await db.FixedAssetDepreciations.AsNoTracking().Where(d => d.Period == period)
                .OrderBy(d => d.AssetId).ToListAsync(token);
            var ids = rows.Select(d => d.AssetId).ToArray();
            var assets = await db.FixedAssets.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, token);
            return (IReadOnlyList<AssetDepreciationResponse>)rows.Select(d => ToResponse(d, assets[d.AssetId])).ToList();
        }, ct);

    public Task<AssetDepreciationResponse> PostDepreciationAsync(Guid assetId, int year, int month, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var period = Month(year, month);
            var asset = await RequireAssetAsync(assetId, token);
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({$"accounting_asset_depreciation:{tenant.RequireTenantId():D}:{assetId:D}:{period:yyyy-MM}"}, 0))", token);
            var existing = await db.FixedAssetDepreciations.SingleOrDefaultAsync(d => d.AssetId == assetId && d.Period == period, token);
            if (existing is not null)
            {
                if (existing.IsReversed) throw new ConflictException("fixed_asset_depreciation_reversed", "La depreciación de este período ya fue reversada; use otro período.");
                return ToResponse(existing, asset);
            }
            var preview = (await PreviewSingleAsync(asset, period, token))
                ?? throw new DomainException("fixed_asset_depreciation_unavailable", "El activo no se deprecia en el período indicado.");
            var result = await posting.PostAsync(new PostingRequest(
                $"accounting:fixed-asset:depreciation:{asset.Id:D}:{period:yyyy-MM}", "accounting", "fixed-asset-depreciation", asset.Id,
                period, $"Depreciación {asset.Code} {period:yyyy-MM}",
                [new(asset.DepreciationExpenseAccountCode, preview.Amount, 0m, $"Depreciación de {asset.Code}", asset.CostCenterId),
                 new(asset.AccumulatedDepreciationAccountCode, 0m, preview.Amount, $"Depreciación acumulada de {asset.Code}")]), token);
            var depreciation = FixedAssetDepreciation.Create(tenant.RequireTenantId(), asset.Id, period, preview.Amount,
                result.JournalEntryId, clock.GetUtcNow(), tenant.UserId);
            db.FixedAssetDepreciations.Add(depreciation);
            await db.SaveChangesAsync(token);
            return ToResponse(depreciation, asset);
        }, ct);

    public Task<FixedAssetDisposalResponse> DisposeAsync(Guid assetId, DisposeFixedAssetRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var asset = await RequireAssetAsync(assetId, token);
            if (request.OperationId == Guid.Empty)
                throw new DomainException("fixed_asset_operation_id_invalid", "La operación de baja requiere un identificador estable.");
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({$"accounting_asset_disposal:{tenant.RequireTenantId():D}:{assetId:D}"}, 0))", token);
            if (await db.FixedAssetDisposals.SingleOrDefaultAsync(d => d.OperationId == request.OperationId, token) is { } retry)
            {
                if (retry.AssetId != assetId || retry.DisposalDate != request.DisposalDate || retry.Proceeds != request.Proceeds
                    || retry.Reason != request.Reason.Trim())
                    throw new ConflictException("fixed_asset_disposal_idempotency_conflict", "El identificador de operación ya se usó con datos distintos.");
                return ToResponse(retry, asset.Code);
            }
            if (await IsDisposedAsync(assetId, token)) throw new ConflictException("fixed_asset_already_disposed", "El activo ya tiene una baja vigente.");
            var netDepreciation = await NetDepreciationAsync(assetId, null, token);
            var bookValue = asset.AcquisitionCost - netDepreciation;
            var gainLoss = request.Proceeds - bookValue;
            var cash = (await accountMap.ResolveAsync([PostingAccountFunction.Cash], token))[PostingAccountFunction.Cash];
            var lines = new List<PostingLine>();
            if (netDepreciation > 0m)
                lines.Add(new(asset.AccumulatedDepreciationAccountCode, netDepreciation, 0m, $"Depreciación acumulada {asset.Code}"));
            lines.Add(new(asset.AssetAccountCode, 0m, asset.AcquisitionCost, $"Baja del activo {asset.Code}"));
            if (request.Proceeds > 0m) lines.Add(new(cash, request.Proceeds, 0m, $"Valor recibido por {asset.Code}"));
            if (gainLoss > 0m) lines.Add(new(asset.DisposalGainAccountCode, 0m, gainLoss, $"Utilidad en baja {asset.Code}"));
            if (gainLoss < 0m) lines.Add(new(asset.DisposalLossAccountCode, -gainLoss, 0m, $"Pérdida en baja {asset.Code}"));
            var result = await posting.PostAsync(new PostingRequest(
                $"accounting:fixed-asset:disposal:{request.OperationId:D}", "accounting", "fixed-asset-disposal", asset.Id,
                request.DisposalDate, $"Baja de activo {asset.Code}: {request.Reason.Trim()}", lines), token);
            var disposal = FixedAssetDisposal.Create(tenant.RequireTenantId(), asset.Id, request.OperationId, request.DisposalDate,
                request.Reason, request.Proceeds, gainLoss, result.JournalEntryId, clock.GetUtcNow(), tenant.UserId);
            db.FixedAssetDisposals.Add(disposal);
            await db.SaveChangesAsync(token);
            return ToResponse(disposal, asset.Code);
        }, ct);

    public Task<FixedAssetDisposalResponse> ReverseDisposalAsync(Guid disposalId, ReverseFixedAssetOperationRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var disposal = await db.FixedAssetDisposals.SingleOrDefaultAsync(d => d.Id == disposalId, token)
                ?? throw new NotFoundException("Baja de activo", disposalId);
            var asset = await RequireAssetAsync(disposal.AssetId, token);
            if (disposal.IsReversed) throw new ConflictException("fixed_asset_disposal_reversed", "La baja ya fue reversada.");
            var result = await posting.ReverseAsync(disposal.JournalEntryId, request.ReversalDate, request.Reason,
                $"accounting:fixed-asset:disposal-reversal:{disposal.Id:D}", token);
            disposal.Reverse(result.JournalEntryId, clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(token);
            return ToResponse(disposal, asset.Code);
        }, ct);

    public Task<AssetDepreciationResponse> ReverseDepreciationAsync(Guid depreciationId,
        ReverseFixedAssetOperationRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var depreciation = await db.FixedAssetDepreciations.SingleOrDefaultAsync(d => d.Id == depreciationId, token)
                ?? throw new NotFoundException("Depreciación", depreciationId);
            var asset = await RequireAssetAsync(depreciation.AssetId, token);
            if (depreciation.IsReversed) throw new ConflictException("fixed_asset_depreciation_reversed", "La depreciación ya fue reversada.");
            var result = await posting.ReverseAsync(depreciation.JournalEntryId, request.ReversalDate, request.Reason,
                $"accounting:fixed-asset:depreciation-reversal:{depreciation.Id:D}", token);
            depreciation.Reverse(result.JournalEntryId, clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(token);
            return ToResponse(depreciation, asset);
        }, ct);

    public Task<IReadOnlyList<FixedAssetReconciliationResponse>> ReconcileAsync(CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var assets = await db.FixedAssets.AsNoTracking().ToListAsync(token);
            var activeAssets = new List<FixedAsset>(assets.Count);
            foreach (var asset in assets)
                if (!await IsDisposedAsync(asset.Id, token)) activeAssets.Add(asset);
            var entries = await db.JournalLines.AsNoTracking()
                .Where(l => l.AccountCode != string.Empty)
                .GroupBy(l => l.AccountCode)
                .Select(g => new { Code = g.Key, Debit = g.Sum(l => l.Debit), Credit = g.Sum(l => l.Credit) })
                .ToListAsync(token);
            var byCode = entries.ToDictionary(e => e.Code, StringComparer.Ordinal);
            var codes = assets.SelectMany(a => new[] { a.AssetAccountCode, a.AccumulatedDepreciationAccountCode })
                .Distinct(StringComparer.Ordinal).ToArray();
            var accounts = await db.Accounts.AsNoTracking().Where(a => codes.Contains(a.Code)).ToListAsync(token);
            var output = new List<FixedAssetReconciliationResponse>();
            foreach (var account in accounts)
            {
                decimal auxiliary;
                if (assets.Any(a => a.AssetAccountCode == account.Code))
                {
                    var gross = activeAssets.Where(a => a.AssetAccountCode == account.Code).Sum(a => a.AcquisitionCost);
                    auxiliary = account.NormalBalance == NormalBalance.Debit ? gross : -gross;
                }
                else
                {
                    var relevant = activeAssets.Where(a => a.AccumulatedDepreciationAccountCode == account.Code).Select(a => a.Id).ToArray();
                    var dep = await db.FixedAssetDepreciations.AsNoTracking().Where(d => relevant.Contains(d.AssetId) && d.ReversalJournalEntryId == null)
                        .SumAsync(d => (decimal?)d.Amount, token) ?? 0m;
                    auxiliary = account.NormalBalance == NormalBalance.Credit ? dep : -dep;
                }
                var ledger = byCode.TryGetValue(account.Code, out var totals)
                    ? account.NormalBalance == NormalBalance.Debit ? totals.Debit - totals.Credit : totals.Credit - totals.Debit
                    : 0m;
                output.Add(new(account.Code, account.Name, auxiliary, ledger, auxiliary - ledger));
            }
            return (IReadOnlyList<FixedAssetReconciliationResponse>)output;
        }, ct);

    private async Task<AssetDepreciationPreview?> PreviewSingleAsync(FixedAsset asset, DateOnly period, CancellationToken ct)
    {
        var firstDay = new DateOnly(period.Year, period.Month, 1);
        if (asset.IsLand || firstDay <= new DateOnly(asset.AcquisitionDate.Year, asset.AcquisitionDate.Month, 1) || await IsDisposedAsync(asset.Id, ct))
            return null;
        var posted = await NetDepreciationAsync(asset.Id, firstDay, ct);
        var remaining = Math.Max(0m, asset.DepreciableAmount - posted);
        var amount = Math.Min(asset.MonthlyDepreciation, remaining);
        return amount <= 0m ? null : new(asset.Id, asset.Code, asset.Description, firstDay, posted, remaining, amount);
    }

    private async Task<List<FixedAssetResponse>> BuildResponsesAsync(List<FixedAsset> assets, CancellationToken ct)
    {
        var responses = new List<FixedAssetResponse>(assets.Count);
        foreach (var asset in assets)
        {
            var posted = await NetDepreciationAsync(asset.Id, null, ct);
            var disposed = await IsDisposedAsync(asset.Id, ct);
            responses.Add(new(asset.Id, asset.Code, asset.Description, asset.IsLand, asset.AcquisitionDate,
                asset.AcquisitionCost, asset.ResidualValue, asset.UsefulLifeMonths, asset.DepreciableAmount,
                asset.MonthlyDepreciation, asset.AssetAccountCode, asset.AccumulatedDepreciationAccountCode,
                asset.DepreciationExpenseAccountCode, asset.DisposalGainAccountCode, asset.DisposalLossAccountCode,
                asset.CostCenterId, posted, disposed));
        }
        return responses;
    }

    private async Task<decimal> NetDepreciationAsync(Guid assetId, DateOnly? beforePeriod, CancellationToken ct)
    {
        var posted = await db.FixedAssetDepreciations.Where(d => d.AssetId == assetId && (beforePeriod == null || d.Period < beforePeriod))
            .SumAsync(d => (decimal?)d.Amount, ct) ?? 0m;
        var reversed = await db.FixedAssetDepreciations.Where(d => d.AssetId == assetId && d.ReversalJournalEntryId != null && (beforePeriod == null || d.Period < beforePeriod))
            .SumAsync(d => (decimal?)d.Amount, ct) ?? 0m;
        return posted - reversed;
    }

    private Task<bool> IsDisposedAsync(Guid assetId, CancellationToken ct) =>
        db.FixedAssetDisposals.AnyAsync(d => d.AssetId == assetId && d.ReversalJournalEntryId == null, ct);

    private async Task ValidateReferencesAsync(FixedAsset asset, CancellationToken ct)
    {
        var codes = new[] { asset.AssetAccountCode, asset.AccumulatedDepreciationAccountCode, asset.DepreciationExpenseAccountCode,
            asset.DisposalGainAccountCode, asset.DisposalLossAccountCode }.Distinct(StringComparer.Ordinal).ToArray();
        var accounts = await db.Accounts.Where(a => codes.Contains(a.Code) && a.IsActive && a.AllowsPosting).Select(a => a.Code).ToListAsync(ct);
        if (accounts.Count != codes.Length) throw new DomainException("fixed_asset_account_invalid", "Cada cuenta del activo debe existir, estar activa y admitir movimientos en esta empresa.");
        if (asset.CostCenterId is { } center && !await db.CostCenters.AnyAsync(c => c.Id == center && c.IsActive, ct))
            throw new DomainException("fixed_asset_cost_center_invalid", "El centro de costo no existe o está inactivo en esta empresa.");
    }

    private async Task<FixedAsset> RequireAssetAsync(Guid id, CancellationToken ct) =>
        await db.FixedAssets.SingleOrDefaultAsync(a => a.Id == id, ct)
        ?? throw new NotFoundException("Activo fijo", id);

    private static DateOnly Month(int year, int month)
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12)
            throw new DomainException("fixed_asset_period_invalid", "Indique un período entre 2000 y 2100 con mes válido.");
        return new DateOnly(year, month, 1);
    }

    private static AssetDepreciationResponse ToResponse(FixedAssetDepreciation d, FixedAsset a) =>
        new(d.Id, a.Id, a.Code, a.Description, d.Period, d.Amount, d.JournalEntryId, d.PostedAtUtc, d.IsReversed, d.ReversalJournalEntryId);
    private static FixedAssetDisposalResponse ToResponse(FixedAssetDisposal d, string code) =>
        new(d.Id, d.AssetId, code, d.DisposalDate, d.Reason, d.Proceeds, d.GainOrLoss, d.JournalEntryId,
            d.CreatedAtUtc, d.IsReversed, d.ReversalJournalEntryId);
}
