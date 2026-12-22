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

    public string ToggleLabel => IsActive ? "Desactivar" : "Activar";

    /// <summary>Nombre del tipo según la tabla del SRI (04 RUC, 05 cédula, 06 pasaporte…).</summary>
    public string IdentificationTypeLabel => IdentificationType switch
    {
        "04" => "RUC",
        "05" => "Cédula",
        "06" => "Pasaporte",
        "07" => "Consumidor final",
        "08" => "Identificación del exterior",
        _ => IdentificationType,
    };

    public string ContactLabel => string.Join(", ", new[] { Email, Phone }.Where(value => !string.IsNullOrWhiteSpace(value)));
}

public sealed record SaveSupplier(
    string IdentificationType,
    string IdentificationNumber,
    string Name,
    string? Email,
    string? Phone,
    string? Address);

public sealed record ChangeSupplierStatus(bool IsActive);

public sealed record PurchaseLotRequest(string LotCode, decimal Quantity, DateOnly ExpirationDate);

public sealed record PurchaseLineRequest(Guid ProductId, decimal Quantity, decimal UnitCost,
    IReadOnlyList<PurchaseLotRequest>? Lots = null, IReadOnlyList<string>? SerialNumbers = null);

public sealed record RegisterPurchaseRequest(Guid SupplierId, DateOnly? PurchaseDate,
    IReadOnlyList<PurchaseLineRequest> Lines,
    DateOnly? DueDate = null,
    Guid? WarehouseId = null,
    PurchaseFiscalRequest? FiscalDocument = null);

public sealed record PurchaseFiscalRequest(string DocumentType, string SupportCode, DateOnly IssueDate,
    string Establishment, string EmissionPoint, string Sequential, string Authorization,
    decimal NotSubjectBase, decimal ZeroRateBase, decimal TaxedBase, decimal ExemptBase, decimal Ice, decimal Vat, decimal DocumentTotal,
    IReadOnlyList<string>? PaymentMethodCodes = null, PurchaseWithholdingInput? IncomeWithholding = null,
    PurchaseWithholdingInput? VatWithholding = null, PurchaseAtsClassificationInput? AtsClassification = null);

public sealed record PurchaseAtsClassificationInput(bool RelatedParty, bool ResidentPayment, bool WithholdingsComplete);

public sealed record PurchaseWithholdingInput(DateOnly IssueDate, string Establishment, string EmissionPoint,
    string Sequential, string Authorization, IReadOnlyList<PurchaseWithholdingLineInput> Lines);

public sealed record PurchaseWithholdingLineInput(string Code, decimal Basis, decimal Rate, decimal Amount);

public sealed record PurchaseLineItem(Guid Id, Guid ProductId, string Code, string Name, string UnitCode,
    decimal Quantity, decimal UnitCost, decimal LineCost);

public sealed record PurchaseItem(Guid Id, string Number, Guid SupplierId, string SupplierName,
    DateOnly PurchaseDate, Guid WarehouseId, string Status, decimal TotalCost,
    Guid? StockMovementId, Guid? JournalEntryId, IReadOnlyList<PurchaseLineItem> Lines, DateOnly? DueDate = null,
    PurchaseFiscalDocumentRecord? FiscalDocument = null)
{
    public bool IsDraft => Status == "Draft";
    public bool IsConfirmed => Status == "Confirmed";
    public bool NeedsFiscalDocument => IsConfirmed && FiscalDocument is null;

    public string StatusLabel => Status switch
    {
        "Draft" => "Borrador",
        "Confirmed" => "Confirmada",
        _ => Status,
    };

    public string PaymentLabel => DueDate is { } due ? $"Crédito, vence {due:dd/MM/yyyy}" : "Contado";

    /// <summary>Resumen corto de artículos para la fila del historial («Resma A4 y 2 más»).</summary>
    public string LinesSummary => Lines.Count switch
    {
        0 => "Sin artículos",
        1 => Lines[0].Name,
        _ => $"{Lines[0].Name} y {Lines.Count - 1} más",
    };
}

public sealed record PurchaseFiscalDocumentRecord(string DocumentType, string SupportCode, DateOnly IssueDate,
    string Establishment, string EmissionPoint, string Sequential, string Authorization,
    decimal NotSubjectBase, decimal ZeroRateBase, decimal TaxedBase, decimal ExemptBase,
    decimal Ice, decimal Vat, decimal DocumentTotal, string SupplierIdentificationType, string SupplierIdentificationNumber,
    IReadOnlyList<string>? PaymentMethodCodes = null, PurchaseWithholdingRecord? IncomeWithholding = null,
    PurchaseWithholdingRecord? VatWithholding = null, bool? RelatedParty = null, bool? ResidentPayment = null,
    bool? WithholdingsComplete = null);

public sealed record PurchaseWithholdingRecord(DateOnly IssueDate, string Establishment, string EmissionPoint,
    string Sequential, string Authorization, IReadOnlyList<PurchaseWithholdingLineRecord> Lines);

public sealed record PurchaseWithholdingLineRecord(string Code, decimal Basis, decimal Rate, decimal Amount);

public sealed record PayableDocument(Guid Id, string Number, Guid SupplierId, string SupplierName,
    DateOnly PurchaseDate, DateOnly DueDate, decimal TotalCost, decimal Balance)
{
    public bool IsOverdue => DueDate < DateOnly.FromDateTime(DateTime.Today);

    public string DueLabel => IsOverdue ? "Vencida" : "Al día";
}

public sealed record SupplierBalance(Guid SupplierId, string SupplierName, decimal Balance, int PendingDocuments)
{
    public string DocumentsLabel => PendingDocuments == 1 ? "1 documento pendiente" : $"{PendingDocuments} documentos pendientes";
}

public sealed record RegisterPurchasePayment(Guid IdempotencyKey, decimal Amount, DateOnly? PaymentDate,
    string? Method = null, Guid? BankAccountId = null, string? Reference = null);

public sealed record PurchasePayment(Guid Id, Guid PurchaseId, DateOnly PaymentDate,
    decimal Amount, decimal BalanceAfter, Guid JournalEntryId,
    string Method = "Cash", Guid? BankAccountId = null, string? Reference = null);

public sealed record PurchaseBankAccount(Guid Id, string Name, string LastFour, bool IsActive)
{
    public string Label => $"{Name}, terminada en {LastFour}{(IsActive ? string.Empty : " (inactiva)")}";
}

public sealed record PayablesAging(decimal Current, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90);

public sealed record SupplierStatementDocument(Guid Id, string Number, DateOnly PurchaseDate, DateOnly DueDate,
    decimal TotalCost, decimal Paid, decimal Balance);

public sealed record SupplierStatement(Guid SupplierId, string SupplierName, DateOnly AsOf,
    decimal TotalCredit, decimal TotalPaid, decimal Outstanding, PayablesAging Aging, PagedResult<SupplierStatementDocument> Documents);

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
                Lines = request.Lines.Select(l => new { PurchaseLineId = l.LineId, l.Quantity, l.Lots, l.SerialNumbers }).ToList(),
            });
        return new DocumentCorrectionResult(result.StockMovementId, result.JournalEntryId, result.TotalCost);
    }

    private sealed record PurchaseCorrectionResult(Guid StockMovementId, Guid JournalEntryId, decimal TotalCost);

    public Task<PurchaseItem> RegisterPurchaseAsync(RegisterPurchaseRequest request, CancellationToken ct = default) =>
        api.SendJsonAsync<PurchaseItem>(HttpMethod.Post, "api/v1/purchases", request, ct);

    public Task<PurchaseItem> ConfirmPurchaseAsync(Guid id, CancellationToken ct = default) =>
        api.SendJsonAsync<PurchaseItem>(HttpMethod.Post, $"api/v1/purchases/{id:D}/confirm", new { }, ct);

    public Task<PurchaseItem> CompleteFiscalDocumentAsync(Guid id, PurchaseFiscalRequest request, CancellationToken ct = default) =>
        api.SendJsonAsync<PurchaseItem>(HttpMethod.Put, $"api/v1/purchases/{id:D}/fiscal-document", request, ct);

    public Task<PagedResult<PayableDocument>> ListPayableDocumentsAsync(int page, int pageSize, Guid? supplierId,
        CancellationToken ct = default)
    {
        var supplier = supplierId is { } id ? $"&supplierId={id:D}" : string.Empty;
        return api.GetAsync<PagedResult<PayableDocument>>($"api/v1/purchase-payables/documents?page={page}&pageSize={pageSize}{supplier}", ct);
    }

    public Task<PagedResult<SupplierBalance>> ListSupplierBalancesAsync(int page, int pageSize, bool includeSettled = false,
        CancellationToken ct = default) =>
        api.GetAsync<PagedResult<SupplierBalance>>($"api/v1/purchase-payables/suppliers?page={page}&pageSize={pageSize}&includeSettled={includeSettled.ToString().ToLowerInvariant()}", ct);

    public Task<SupplierStatement> GetSupplierStatementAsync(Guid id, DateOnly? asOf, int page, int pageSize, CancellationToken ct = default)
    {
        var cutoff = asOf is { } date ? $"&asOf={date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}" : string.Empty;
        return api.GetAsync<SupplierStatement>($"api/v1/purchase-payables/suppliers/{id:D}/statement?page={page}&pageSize={pageSize}{cutoff}", ct);
    }

    public Task<IReadOnlyList<PurchaseBankAccount>> ListPaymentBanksAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<PurchaseBankAccount>>("api/v1/purchase-bank-accounts", ct);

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
