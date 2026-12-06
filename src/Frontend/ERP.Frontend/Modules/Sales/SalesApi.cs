using System.Globalization;
using System.Text.Json.Serialization;
using ERP.Frontend.Modules.Ui.ViewModels;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Sales;

public sealed class SaleLineRequest(Guid productId, decimal quantity, decimal discount = 0m)
{
    [JsonRequired]
    public Guid ProductId { get; init; } = productId;

    [JsonRequired]
    public decimal Quantity { get; init; } = quantity;

    public decimal Discount { get; init; } = discount;

    public IReadOnlyList<string>? SerialNumbers { get; init; }
}

public sealed class ConfirmSaleRequest(Guid customerId, DateOnly? saleDate,
    string idempotencyKey, Guid warehouseId, IReadOnlyList<SaleLineRequest> lines,
    bool simulateElectronicInvoice = true, bool isCredit = false, DateOnly? dueDate = null)
{
    [JsonRequired]
    public Guid CustomerId { get; init; } = customerId;

    public DateOnly? SaleDate { get; init; } = saleDate;

    [JsonRequired]
    public string IdempotencyKey { get; init; } = idempotencyKey;

    [JsonRequired]
    public Guid WarehouseId { get; init; } = warehouseId;

    [JsonRequired]
    public IReadOnlyList<SaleLineRequest> Lines { get; init; } = lines;

    public bool SimulateElectronicInvoice { get; init; } = simulateElectronicInvoice;
    public bool IsCredit { get; init; } = isCredit;
    public DateOnly? DueDate { get; init; } = dueDate;
    public SaleFiscalInput? FiscalDocument { get; init; }
}

public sealed record SaleFiscalInput(string DocumentType, string EmissionType, string Establishment, string EmissionPoint,
    string Sequential, string Authorization, bool RelatedParty, decimal NotSubjectBase, decimal ZeroRateBase, decimal TaxedBase,
    decimal Vat, IReadOnlyList<string> PaymentMethodCodes);

public sealed record ReceivedWithholdingInput(DateOnly WithholdingDate, string Authorization, decimal IncomeTax, decimal Vat);

public sealed record ReceivedWithholdingItem(Guid Id, Guid SaleId, DateOnly WithholdingDate, string Authorization,
    decimal IncomeTax, decimal Vat)
{
    public string Display => $"{WithholdingDate:dd/MM/yyyy} · Autorización {Authorization} · Renta USD {IncomeTax:N2} · IVA USD {Vat:N2}";
}

public sealed record SaleLineResponse(Guid Id, Guid ProductId, string Sku, string Name, decimal Quantity,
    decimal UnitPrice, decimal Discount, decimal TaxRate, decimal TaxAmount, decimal LineTotal)
{
    public string Display => $"{Name} · {Quantity:N2} × USD {UnitPrice:N2} · descuento USD {Discount:N2} · IVA {TaxRate:N0}% (USD {TaxAmount:N2}) · USD {LineTotal:N2}";
}

public sealed record SaleResponse(Guid Id, string Number, string CustomerName, Guid? CustomerId,
    DateOnly SaleDate, string Status, decimal Subtotal, decimal TaxTotal, decimal Total,
    string ElectronicStatus, Guid? StockMovementId, Guid? JournalEntryId,
    long? InvoiceSequential, string? AccessKey, string? EstablishmentCode, string? EmissionPointCode,
    IReadOnlyList<SaleLineResponse> Lines, bool IsCredit = false, DateOnly? DueDate = null)
{
    public bool CanBeCorrected => Status == "Confirmed" && ElectronicStatus == "NotRequested";
    public bool IsConfirmed => Status == "Confirmed";
    public string PaymentLabel => IsCredit ? $"Crédito · vence {DueDate:dd/MM/yyyy}" : "Contado";

    public string ElectronicStatusLabel => ElectronicStatus switch
    {
        "SimulatedGenerated" => "Factura generada (simulación)",
        "SimulatedSigned" => "Firma simulada",
        "SimulatedAuthorized" => "Autorización simulada; sin envío al SRI",
        "NotRequested" => "Sin factura electrónica",
        _ => ElectronicStatus,
    };
}

public sealed record ReceivableItem(Guid SaleId, string Number, DateOnly SaleDate, DateOnly DueDate,
    decimal Amount, int DaysOverdue, string Status)
{
    public string Display => $"{Number} · vence {DueDate:dd/MM/yyyy} · {Status}: USD {Amount:N2}";
}

public sealed record ReceivablesAging(decimal Current, decimal Days1To30, decimal Days31To60,
    decimal Days61To90, decimal Over90);

public sealed record CustomerStatement(Guid CustomerId, string CustomerName, decimal TotalCredit,
    decimal Outstanding, ReceivablesAging Aging, IReadOnlyList<ReceivableItem> Items);

public sealed record SalesReportItem(Guid Id, string Number, string CustomerName, DateOnly SaleDate,
    string Status, decimal Subtotal, decimal TaxTotal, decimal Total)
{
    public string SaleDateLabel => SaleDate.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("es-EC"));

    public string StatusLabel => Status switch
    {
        "Confirmed" => "Confirmada",
        "Draft" => "Borrador",
        _ => Status,
    };

    public string TotalLabel => $"USD {Total.ToString("N2", CultureInfo.GetCultureInfo("es-EC"))}";
}

public sealed record SalesReportSummary(int Count, decimal Subtotal, decimal TaxTotal, decimal Total)
{
    public string TotalLabel => $"USD {Total.ToString("N2", CultureInfo.GetCultureInfo("es-EC"))}";
}

public sealed record SalesReport(DateOnly From, DateOnly To, SalesReportSummary Summary,
    PagedResult<SalesReportItem> Items);

public sealed record CustomerItem(
    Guid Id,
    string IdentificationType,
    string IdentificationNumber,
    string Name,
    string? Email,
    string? Phone,
    string? Address,
    bool IsActive,
    string? IdentificationWarning)
{
    public string Status => IsActive ? "Activo" : "Inactivo";

    public string Display => $"{Name} — {IdentificationOption.All.FirstOrDefault(type => type.Value == IdentificationType)?.Label ?? IdentificationType} {IdentificationNumber}";
}

public sealed record SaveCustomer(
    string IdentificationType,
    string IdentificationNumber,
    string Name,
    string? Email,
    string? Phone,
    string? Address);

public sealed record IdentificationOption(string Value, string Label)
{
    public static readonly IReadOnlyList<IdentificationOption> All =
    [
        new("04", "RUC"),
        new("05", "Cédula"),
        new("06", "Pasaporte"),
        new("07", "Consumidor final"),
        new("08", "Identificación del exterior"),
    ];
}

public sealed class SalesApi(ErpApiClient api)
{
    public async Task<DocumentCorrectionResult> CorrectAsync(Guid id, DocumentCorrectionRequest request)
    {
        var result = await api.SendJsonAsync<SaleCorrectionResult>(HttpMethod.Post,
            $"api/v1/sales/{id:D}/{(request.IsFull ? "cancel" : "returns")}", new
            {
                request.CorrectionId,
                request.Date,
                request.Reason,
                RefundConfirmed = true,
                Lines = request.Lines.Select(l => new { SaleLineId = l.LineId, l.Quantity, l.Lots, l.SerialNumbers }).ToList(),
            });
        return new DocumentCorrectionResult(result.StockMovementId, result.JournalEntryId, result.StockCost,
            result.CreditNote.Reference, result.CreditNote.Total);
    }

    private sealed record SaleCorrectionResult(Guid? StockMovementId, Guid? JournalEntryId, decimal StockCost, CreditNote CreditNote);
    private sealed record CreditNote(string Reference, decimal Total);

    public Task<SaleResponse> ConfirmAsync(ConfirmSaleRequest request, CancellationToken ct = default) =>
        api.SendJsonAsync<SaleResponse>(HttpMethod.Post, "api/v1/sales/confirm", request, ct);

    public Task<SaleResponse> GetAsync(Guid id, CancellationToken ct = default) =>
        api.GetAsync<SaleResponse>($"api/v1/sales/{id}", ct);

    public Task<List<ReceivedWithholdingItem>> ListReceivedWithholdingsAsync(Guid saleId, CancellationToken ct = default) =>
        api.GetAsync<List<ReceivedWithholdingItem>>($"api/v1/sales/{saleId:D}/received-withholdings", ct);

    public Task<ReceivedWithholdingItem> RegisterReceivedWithholdingAsync(Guid saleId, ReceivedWithholdingInput input,
        CancellationToken ct = default) =>
        api.SendJsonAsync<ReceivedWithholdingItem>(HttpMethod.Post, $"api/v1/sales/{saleId:D}/received-withholdings", input, ct);

    public Task<PagedResult<SaleResponse>> ListSalesAsync(int page, int pageSize, string? search,
        CancellationToken ct = default) => ListSalesAsync(page, pageSize, search, null, null, ct);

    public Task<PagedResult<SaleResponse>> ListSalesAsync(int page, int pageSize, string? search,
        Guid? customerId, string? status, CancellationToken ct = default)
    {
        var query = $"api/v1/sales?page={page}&pageSize={pageSize}";
        if (!string.IsNullOrWhiteSpace(search))
        {
            query += "&search=" + Uri.EscapeDataString(search.Trim());
        }
        if (customerId is not null) query += $"&customerId={customerId:D}";
        if (!string.IsNullOrWhiteSpace(status)) query += "&status=" + Uri.EscapeDataString(status);
        return api.GetAsync<PagedResult<SaleResponse>>(query, ct);
    }

    public Task<CustomerStatement> GetCustomerStatementAsync(Guid customerId, CancellationToken ct = default) =>
        api.GetAsync<CustomerStatement>($"api/v1/sales/customers/{customerId:D}/statement", ct);

    public Task<SalesReport> GetReportAsync(DateOnly from, DateOnly to, int page, int pageSize, CancellationToken ct = default)
    {
        var fromValue = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var toValue = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var query = $"api/v1/sales/report?from={fromValue}&to={toValue}&page={page}&pageSize={pageSize}";
        return api.GetAsync<SalesReport>(query, ct);
    }

    public Task<PagedResult<CustomerItem>> ListCustomersAsync(
        int page, int pageSize, string? search, bool? isActive, CancellationToken ct = default)
    {
        var query = $"api/v1/customers?page={page}&pageSize={pageSize}";
        if (!string.IsNullOrWhiteSpace(search))
        {
            query += "&search=" + Uri.EscapeDataString(search.Trim());
        }
        if (isActive is not null)
        {
            query += "&isActive=" + (isActive.Value ? "true" : "false");
        }
        return api.GetAsync<PagedResult<CustomerItem>>(query, ct);
    }

    public Task<CustomerItem> CreateCustomerAsync(SaveCustomer request, CancellationToken ct = default) =>
        api.SendJsonAsync<CustomerItem>(HttpMethod.Post, "api/v1/customers", request, ct);

    public Task<CustomerItem> UpdateCustomerAsync(Guid id, SaveCustomer request, CancellationToken ct = default) =>
        api.SendJsonAsync<CustomerItem>(HttpMethod.Put, $"api/v1/customers/{id}", request, ct);

    public Task<CustomerItem> SetCustomerStatusAsync(Guid id, bool isActive, CancellationToken ct = default) =>
        api.SendJsonAsync<CustomerItem>(HttpMethod.Patch, $"api/v1/customers/{id}/status", new { isActive }, ct);
}
