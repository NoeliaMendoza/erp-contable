using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Accounting;

public sealed record FixedAssetItem(Guid Id, string Code, string Description, bool IsLand, DateOnly AcquisitionDate,
    decimal AcquisitionCost, decimal ResidualValue, int UsefulLifeMonths, decimal DepreciableAmount,
    decimal MonthlyDepreciation, string AssetAccountCode, string AccumulatedDepreciationAccountCode,
    string DepreciationExpenseAccountCode, string DisposalGainAccountCode, string DisposalLossAccountCode,
    Guid? CostCenterId, decimal DepreciationPosted, bool IsDisposed)
{
    public decimal BookValue => AcquisitionCost - DepreciationPosted;

    public bool IsInUse => !IsDisposed;

    public string StatusLabel => IsDisposed ? "Dado de baja" : IsLand ? "Terreno" : "En uso";

    public string LifeLabel => IsLand ? "No se deprecia" : $"{UsefulLifeMonths} meses";
}

public sealed record AssetDepreciationPreviewItem(Guid AssetId, string AssetCode, string Description,
    DateOnly Period, decimal DepreciationPosted, decimal DepreciationRemaining, decimal Amount);

public sealed record AssetDepreciationItem(Guid Id, Guid AssetId, string AssetCode, string Description,
    DateOnly Period, decimal Amount, Guid JournalEntryId, DateTimeOffset PostedAtUtc, bool IsReversed,
    Guid? ReversalJournalEntryId)
{
    public string StatusLabel => IsReversed ? "Reversada" : "Contabilizada";

    public bool IsActive => !IsReversed;

    public DateTime PostedAtLocal => PostedAtUtc.ToLocalTime().DateTime;
}

public sealed record FixedAssetDisposalItem(Guid Id, Guid AssetId, string AssetCode, DateOnly DisposalDate,
    string Reason, decimal Proceeds, decimal GainOrLoss, Guid JournalEntryId, DateTimeOffset CreatedAtUtc,
    bool IsReversed, Guid? ReversalJournalEntryId);

public sealed record FixedAssetReconciliationItem(string AccountCode, string AccountName,
    decimal AuxiliaryBalance, decimal LedgerBalance, decimal Difference)
{
    public bool IsReconciled => Difference == 0m;

    public string StatusLabel => IsReconciled ? "Cuadra" : "Diferencia";

    public string AccountLabel => $"{AccountCode} - {AccountName}";
}

public sealed class FixedAssetsApi(ErpApiClient api)
{
    private const string Route = "api/v1/accounting/fixed-assets";

    public Task<IReadOnlyList<FixedAssetItem>> ListAsync(CancellationToken ct = default) => api.GetAsync<IReadOnlyList<FixedAssetItem>>(Route, ct);
    public Task<FixedAssetItem> CreateAsync(object request, CancellationToken ct = default) => api.SendJsonAsync<FixedAssetItem>(HttpMethod.Post, Route, request, ct);
    public Task<IReadOnlyList<AssetDepreciationPreviewItem>> PreviewAsync(int year, int month, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<AssetDepreciationPreviewItem>>($"{Route}/depreciation/preview?year={year}&month={month}", ct);
    public Task<IReadOnlyList<AssetDepreciationItem>> DepreciationsAsync(int year, int month, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<AssetDepreciationItem>>($"{Route}/depreciation?year={year}&month={month}", ct);
    public Task<AssetDepreciationItem> PostDepreciationAsync(Guid assetId, int year, int month, CancellationToken ct = default) =>
        api.SendJsonAsync<AssetDepreciationItem>(HttpMethod.Post, $"{Route}/{assetId}/depreciation/{year}/{month}", new { }, ct);
    public Task<FixedAssetDisposalItem> DisposeAsync(Guid assetId, Guid operationId, DateOnly date, string reason, decimal proceeds, CancellationToken ct = default) =>
        api.SendJsonAsync<FixedAssetDisposalItem>(HttpMethod.Post, $"{Route}/{assetId}/disposals", new { operationId, disposalDate = date, reason, proceeds }, ct);
    public Task<IReadOnlyList<FixedAssetReconciliationItem>> ReconcileAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<FixedAssetReconciliationItem>>($"{Route}/reconciliation", ct);
}
