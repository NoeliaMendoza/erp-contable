using ERP.Frontend.Modules.Ui.ViewModels;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Purchases;

public sealed record SupplierIdentificationTypeOption(string SriCode, string Name);

public sealed record SupplierItem(
    Guid Id,
    string IdentificationType,
    string IdentificationNumber,
    string Name,
    string? Email,
    string? Phone,
    string? Address,
    bool IsActive)
{
    public string Identification => $"{IdentificationType}: {IdentificationNumber}";

    public string Status => IsActive ? "Activo" : "Inactivo";
}

public sealed record SaveSupplier(
    string IdentificationType,
    string IdentificationNumber,
    string Name,
    string? Email,
    string? Phone,
    string? Address);

public sealed record ChangeSupplierStatus(bool IsActive);

public sealed record PurchaseLineRequest(Guid ProductId, decimal Quantity, decimal UnitCost);

public sealed record RegisterPurchaseRequest(Guid SupplierId, DateOnly? PurchaseDate,
    IReadOnlyList<PurchaseLineRequest> Lines, DateOnly? DueDate = null);

public sealed record PurchaseLineItem(Guid Id, Guid ProductId, string Code, string Name, string UnitCode,
    decimal Quantity, decimal UnitCost, decimal LineCost);

public sealed record PurchaseItem(Guid Id, string Number, Guid SupplierId, string SupplierName,
    DateOnly PurchaseDate, Guid WarehouseId, string Status, decimal TotalCost,
    Guid? StockMovementId, Guid? JournalEntryId, IReadOnlyList<PurchaseLineItem> Lines, DateOnly? DueDate = null)
{
    public bool IsDraft => Status == "Draft";
    public bool IsConfirmed => Status == "Confirmed";

    public string StatusLabel => Status switch
    {
        "Draft" => "Borrador",
        "Confirmed" => "Confirmada",
        _ => Status,
    };
}

public sealed record PayableDocument(Guid Id, string Number, Guid SupplierId, string SupplierName,
    DateOnly PurchaseDate, DateOnly DueDate, decimal TotalCost, decimal Balance);

public sealed record SupplierBalance(Guid SupplierId, string SupplierName, decimal Balance, int PendingDocuments);

public sealed record RegisterPurchasePayment(Guid IdempotencyKey, decimal Amount, DateOnly? PaymentDate);

public sealed record PurchasePayment(Guid Id, Guid PurchaseId, DateOnly PaymentDate,
    decimal Amount, decimal BalanceAfter, Guid JournalEntryId);

/// <summary>Cliente del módulo Compras sobre el cliente HTTP autenticado y tenant-aware compartido.</summary>
public sealed class PurchasesApi(ErpApiClient api)
{
    public async Task<DocumentCorrectionResult> CorrectAsync(Guid id, DocumentCorrectionRequest request)
    {
        var result = await api.SendJsonAsync<PurchaseCorrectionResult>(HttpMethod.Post,
            $"api/v1/purchases/{id:D}/{(request.IsFull ? "cancel" : "returns")}", new
            {
                request.CorrectionId,
                request.Date,
                request.Reason,
                SupplierCreditNoteReference = request.SupplierReference,
                RefundConfirmed = true,
                Lines = request.Lines.Select(l => new { PurchaseLineId = l.LineId, l.Quantity }).ToList(),
            });
        return new DocumentCorrectionResult(result.StockMovementId, result.JournalEntryId, result.TotalCost);
    }

    private sealed record PurchaseCorrectionResult(Guid StockMovementId, Guid JournalEntryId, decimal TotalCost);

    public Task<PurchaseItem> RegisterPurchaseAsync(RegisterPurchaseRequest request, CancellationToken ct = default) =>
        api.SendJsonAsync<PurchaseItem>(HttpMethod.Post, "api/v1/purchases", request, ct);

    public Task<PurchaseItem> ConfirmPurchaseAsync(Guid id, CancellationToken ct = default) =>
        api.SendJsonAsync<PurchaseItem>(HttpMethod.Post, $"api/v1/purchases/{id:D}/confirm", new { }, ct);

    public Task<PagedResult<PayableDocument>> ListPayableDocumentsAsync(int page, int pageSize, Guid? supplierId,
        CancellationToken ct = default)
    {
        var supplier = supplierId is { } id ? $"&supplierId={id:D}" : string.Empty;
        return api.GetAsync<PagedResult<PayableDocument>>($"api/v1/purchase-payables/documents?page={page}&pageSize={pageSize}{supplier}", ct);
    }

    public Task<PagedResult<SupplierBalance>> ListSupplierBalancesAsync(int page, int pageSize, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<SupplierBalance>>($"api/v1/purchase-payables/suppliers?page={page}&pageSize={pageSize}", ct);

    public Task<PurchasePayment> RegisterPaymentAsync(Guid purchaseId, RegisterPurchasePayment request, CancellationToken ct = default) =>
        api.SendJsonAsync<PurchasePayment>(HttpMethod.Post, $"api/v1/purchase-payables/documents/{purchaseId:D}/payments", request, ct);

    public Task<PagedResult<PurchaseItem>> ListPurchasesAsync(int page, int pageSize, string? search,
        string? status, CancellationToken ct = default)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(search)) query.Add("search=" + Uri.EscapeDataString(search.Trim()));
        if (!string.IsNullOrWhiteSpace(status)) query.Add("status=" + Uri.EscapeDataString(status.Trim()));
        return api.GetAsync<PagedResult<PurchaseItem>>($"api/v1/purchases?{string.Join('&', query)}", ct);
    }

    public Task<IReadOnlyList<SupplierIdentificationTypeOption>> GetSupplierIdentificationTypesAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<SupplierIdentificationTypeOption>>("api/v1/suppliers/identification-types", ct);

    public Task<PagedResult<SupplierItem>> ListSuppliersAsync(
        int page, int pageSize, string? search, bool? isActive, CancellationToken ct = default)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(search))
        {
            query.Add("search=" + Uri.EscapeDataString(search.Trim()));
        }

        if (isActive is not null)
        {
            query.Add("isActive=" + (isActive.Value ? "true" : "false"));
        }

        return api.GetAsync<PagedResult<SupplierItem>>($"api/v1/suppliers?{string.Join('&', query)}", ct);
    }

    public Task<SupplierItem> CreateSupplierAsync(SaveSupplier request, CancellationToken ct = default) =>
        api.SendJsonAsync<SupplierItem>(HttpMethod.Post, "api/v1/suppliers", request, ct);

    public Task<SupplierItem> UpdateSupplierAsync(Guid id, SaveSupplier request, CancellationToken ct = default) =>
        api.SendJsonAsync<SupplierItem>(HttpMethod.Put, $"api/v1/suppliers/{id}", request, ct);

    public Task<SupplierItem> SetSupplierStatusAsync(Guid id, bool isActive, CancellationToken ct = default) =>
        api.SendJsonAsync<SupplierItem>(HttpMethod.Patch, $"api/v1/suppliers/{id}/status", new ChangeSupplierStatus(isActive), ct);
}
