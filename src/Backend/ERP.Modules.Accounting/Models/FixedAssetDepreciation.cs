using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Accounting.Models;

public sealed class FixedAssetDepreciation : ITenantOwned
{
    private FixedAssetDepreciation() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid AssetId { get; private set; }
    public DateOnly Period { get; private set; }
    public decimal Amount { get; private set; }
    public Guid JournalEntryId { get; private set; }
    public DateTimeOffset PostedAtUtc { get; private set; }
    public Guid? PostedBy { get; private set; }
    public Guid? ReversalJournalEntryId { get; private set; }
    public DateTimeOffset? ReversedAtUtc { get; private set; }
    public Guid? ReversedBy { get; private set; }
    public bool IsReversed => ReversalJournalEntryId.HasValue;

    public static FixedAssetDepreciation Create(Guid tenantId, Guid assetId, DateOnly period, decimal amount,
        Guid journalEntryId, DateTimeOffset nowUtc, Guid? userId) => new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            AssetId = assetId,
            Period = new DateOnly(period.Year, period.Month, 1),
            Amount = amount,
            JournalEntryId = journalEntryId,
            PostedAtUtc = nowUtc,
            PostedBy = userId,
        };

    public void Reverse(Guid journalEntryId, DateTimeOffset nowUtc, Guid? userId)
    {
        if (IsReversed) throw new ERP.BuildingBlocks.Domain.ConflictException("fixed_asset_depreciation_reversed", "La depreciación ya fue reversada.");
        ReversalJournalEntryId = journalEntryId; ReversedAtUtc = nowUtc; ReversedBy = userId;
    }
}
