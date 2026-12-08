using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Accounting.Models;

public sealed class FixedAssetDisposal : ITenantOwned
{
    private FixedAssetDisposal() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid AssetId { get; private set; }
    public Guid OperationId { get; private set; }
    public DateOnly DisposalDate { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public decimal Proceeds { get; private set; }
    public decimal GainOrLoss { get; private set; }
    public Guid JournalEntryId { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public Guid? ReversalJournalEntryId { get; private set; }
    public DateTimeOffset? ReversedAtUtc { get; private set; }
    public Guid? ReversedBy { get; private set; }
    public bool IsReversed => ReversalJournalEntryId.HasValue;

    public static FixedAssetDisposal Create(Guid tenantId, Guid assetId, Guid operationId, DateOnly date, string? reason,
        decimal proceeds, decimal gainOrLoss, Guid journalEntryId, DateTimeOffset nowUtc, Guid? userId)
    {
        var cleanReason = (reason ?? string.Empty).Trim();
        if (operationId == Guid.Empty) throw new DomainException("fixed_asset_operation_id_invalid", "La operación de baja requiere un identificador estable.");
        if (cleanReason.Length is 0 or > 300) throw new DomainException("fixed_asset_disposal_reason_invalid", "Indique un motivo de baja de hasta 300 caracteres.");
        if (proceeds < 0m || !AccountingMoney.HasValidScale(proceeds)) throw new DomainException("fixed_asset_disposal_amount_invalid", "El valor recibido no puede ser negativo ni tener más de dos decimales.");
        return new FixedAssetDisposal { Id = Guid.CreateVersion7(), TenantId = tenantId, AssetId = assetId, OperationId = operationId, DisposalDate = date, Reason = cleanReason, Proceeds = proceeds, GainOrLoss = gainOrLoss, JournalEntryId = journalEntryId, CreatedAtUtc = nowUtc, CreatedBy = userId };
    }

    public void Reverse(Guid journalEntryId, DateTimeOffset nowUtc, Guid? userId)
    {
        if (IsReversed) throw new ConflictException("fixed_asset_disposal_reversed", "La baja ya fue reversada.");
        ReversalJournalEntryId = journalEntryId; ReversedAtUtc = nowUtc; ReversedBy = userId;
    }
}
