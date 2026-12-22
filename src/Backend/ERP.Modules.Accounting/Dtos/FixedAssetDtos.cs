using System.Text.Json.Serialization;

namespace ERP.Modules.Accounting.Dtos;

public sealed record SaveFixedAssetRequest(string Code, string Description, [property: JsonRequired] bool IsLand,
    [property: JsonRequired] DateOnly AcquisitionDate,
    [property: JsonRequired] decimal AcquisitionCost, [property: JsonRequired] decimal ResidualValue,
    [property: JsonRequired] int UsefulLifeMonths, string AssetAccountCode,
    string AccumulatedDepreciationAccountCode, string DepreciationExpenseAccountCode,
    string DisposalGainAccountCode, string DisposalLossAccountCode, Guid? CostCenterId);

public sealed record FixedAssetResponse(Guid Id, string Code, string Description, bool IsLand,
    DateOnly AcquisitionDate, decimal AcquisitionCost, decimal ResidualValue, int UsefulLifeMonths,
    decimal DepreciableAmount, decimal MonthlyDepreciation, string AssetAccountCode,
    string AccumulatedDepreciationAccountCode, string DepreciationExpenseAccountCode,
    string DisposalGainAccountCode, string DisposalLossAccountCode, Guid? CostCenterId,
    decimal DepreciationPosted, bool IsDisposed);

public sealed record AssetDepreciationResponse(Guid Id, Guid AssetId, string AssetCode, string Description,
    DateOnly Period, decimal Amount, Guid JournalEntryId, DateTimeOffset PostedAtUtc, bool IsReversed,
    Guid? ReversalJournalEntryId);

public sealed record AssetDepreciationPreview(Guid AssetId, string AssetCode, string Description,
    DateOnly Period, decimal DepreciationPosted, decimal DepreciationRemaining, decimal Amount);

public sealed record AssetDepreciationPeriodRequest(int Year, int Month);

public sealed record PostAssetDepreciationRequest(Guid AssetId, DateOnly Period);

public sealed record DisposeFixedAssetRequest([property: JsonRequired] Guid OperationId,
    [property: JsonRequired] DateOnly DisposalDate, string Reason, [property: JsonRequired] decimal Proceeds);

public sealed record FixedAssetDisposalResponse(Guid Id, Guid AssetId, string AssetCode, DateOnly DisposalDate,
    string Reason, decimal Proceeds, decimal GainOrLoss, Guid JournalEntryId, DateTimeOffset CreatedAtUtc,
    bool IsReversed, Guid? ReversalJournalEntryId);

public sealed record ReverseFixedAssetOperationRequest([property: JsonRequired] DateOnly ReversalDate, string Reason);

public sealed record FixedAssetReconciliationResponse(string AccountCode, string AccountName,
    decimal AuxiliaryBalance, decimal LedgerBalance, decimal Difference);
