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

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? UnitPrice { get; init; }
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
    public string Display => $"{WithholdingDate:dd/MM/yyyy}, Autorización {Authorization}, Renta USD {IncomeTax:N2}, IVA USD {Vat:N2}";
}

public sealed record SaleLineComponentItem(
    Guid ComponentProductId,
    string Sku,
    string Name,
    decimal QuantityPerKit,
    decimal TotalQuantity);

public sealed record SaleLineResponse(
    Guid Id,
    Guid ProductId,
    string Sku,
    string Name,
    decimal Quantity,
    decimal UnitPrice,
    decimal Discount,
    decimal TaxRate,
    decimal TaxAmount,
    decimal LineTotal,
    Guid? PriceListId = null,
    string? PriceListCode = null,
    decimal? SuggestedUnitPrice = null,
    bool PriceOverridden = false,
    IReadOnlyList<SaleLineComponentItem>? KitComponents = null)
{
    public string Display
    {
        get
        {
            var text = $"{Name}, {Quantity:N2} × USD {UnitPrice:N2}, descuento USD {Discount:N2}, IVA {TaxRate:N0}% (USD {TaxAmount:N2}), USD {LineTotal:N2}";
            if (PriceListCode == "OFERTA")
            {
                text += ", en oferta";
            }
            else if (!string.IsNullOrWhiteSpace(PriceListCode))
            {
                text += $", lista {PriceListCode}";
            }

            if (PriceOverridden)
            {
                text += ", precio autorizado";
            }

            if (KitComponents is { Count: > 0 })
            {
                text += $", kit ({string.Join(", ", KitComponents.Select(c => $"{c.TotalQuantity:0.####}×{c.Sku}"))})";
            }

            return text;
        }
    }
}

public sealed record SaleResponse(Guid Id, string Number, string CustomerName, Guid? CustomerId,
    DateOnly SaleDate, string Status, decimal Subtotal, decimal TaxTotal, decimal Total,
    string ElectronicStatus, Guid? StockMovementId, Guid? JournalEntryId,
    long? InvoiceSequential, string? AccessKey, string? EstablishmentCode, string? EmissionPointCode,
    IReadOnlyList<SaleLineResponse> Lines, bool IsCredit = false, DateOnly? DueDate = null)
{
    public bool CanBeCorrected => Status == "Confirmed" && ElectronicStatus == "NotRequested";
    public bool IsConfirmed => Status == "Confirmed";
    public string StatusLabel => Status switch
    {
        "Confirmed" => "Confirmada",
        "Draft" => "Borrador",
        "Cancelled" => "Anulada",
        _ => Status,
    };
    public string PaymentLabel => IsCredit ? $"Crédito, vence {DueDate:dd/MM/yyyy}" : "Contado";

    /// <summary>Resumen corto de las líneas para listados: «Producto A y 2 más».</summary>
    public string LinesSummary => Lines.Count switch
    {
        0 => "Sin líneas",
        1 => Lines[0].Name,
        _ => $"{Lines[0].Name} y {Lines.Count - 1} más",
    };

    public string ElectronicStatusLabel => ElectronicStatus switch
    {
        "SimulatedGenerated" => "Factura generada (simulación)",
        "SimulatedSigned" => "Firma simulada",
        "SimulatedAuthorized" => "Autorización simulada; sin envío al SRI",
        "NotRequested" => "Sin factura electrónica",
        _ => ElectronicStatus,
    };
}

public sealed record SimulatedInvoiceSummary(
    Guid SaleId,
    string SaleNumber,
    string CustomerName,
    DateOnly IssueDate,
    decimal Total,
    string ElectronicStatus,
    long InvoiceSequential,
    string AccessKey,
    string EstablishmentCode,
    string EmissionPointCode,
    string SchemaVersion)
{
    public string ElectronicStatusLabel => SimulatedInvoiceStatusLabel(ElectronicStatus);

    internal static string SimulatedInvoiceStatusLabel(string status) => status switch
    {
        "SimulatedGenerated" => "XML generado (simulación)",
        "SimulatedSigned" => "Firma simulada",
        "SimulatedAuthorized" => "Autorización simulada; sin envío al SRI",
        _ => "Estado simulado",
    };
}

public sealed record SimulatedInvoiceDetail(
    Guid SaleId,
    string SaleNumber,
    string CustomerName,
    DateOnly IssueDate,
    decimal Total,
    string ElectronicStatus,
    long InvoiceSequential,
    string AccessKey,
    string EstablishmentCode,
    string EmissionPointCode,
    string SchemaVersion,
    string Xml)
{
    public string ElectronicStatusLabel => SimulatedInvoiceSummary.SimulatedInvoiceStatusLabel(ElectronicStatus);
}

public sealed record ReceivableItem(Guid SaleId, string Number, DateOnly SaleDate, DateOnly DueDate,
    decimal Amount, int DaysOverdue, string Status)
{
    private static readonly CultureInfo Ecuador = CultureInfo.GetCultureInfo("es-EC");

    public string Display => $"{Number}, vence {DueDate:dd/MM/yyyy}, {Status}: USD {Amount:N2}";

    public bool IsOverdue => DaysOverdue > 0;

    public string SaleDateLabel => SaleDate.ToString("dd/MM/yyyy", Ecuador);

    public string DueDateLabel => DueDate.ToString("dd/MM/yyyy", Ecuador);

    public string DaysLabel => DaysOverdue == 0 ? "Al día" : $"{DaysOverdue} día(s)";

    public string AmountLabel => Amount.ToString("N2", Ecuador);
}

/// <summary>Cuenta bancaria activa en la que se deposita un cobro.</summary>
public sealed record CollectionBankAccount(Guid Id, string Name, string LastFour, bool IsActive)
{
    public string Label => $"{Name}, terminada en {LastFour}";
}

public sealed record RegisterSaleCollection(Guid IdempotencyKey, DateOnly Date, decimal Amount, Guid BankAccountId, string Reference);

public sealed record SaleCollectionResult(Guid Id, Guid SaleId, DateOnly Date, decimal Amount, decimal BalanceAfter,
    Guid BankAccountId, string Reference, Guid JournalEntryId);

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
    string? IdentificationWarning,
    Guid? PriceListId = null,
    string? PriceListCode = null,
    string? PriceListName = null)
{
    public string Status => IsActive ? "Activo" : "Inactivo";

    public string ToggleLabel => IsActive ? "Desactivar" : "Activar";

    public string IdentificationLabel => IdentificationOption.All.FirstOrDefault(type => type.Value == IdentificationType)?.Label ?? IdentificationType;

    public string ContactLabel => string.Join(", ", new[] { Email, Phone }.Where(value => !string.IsNullOrWhiteSpace(value)));

    public string PriceListLabel => string.IsNullOrWhiteSpace(PriceListCode)
        ? "Sin lista"
        : $"{PriceListName} ({PriceListCode})";

    public string Display
    {
        get
        {
            var identification = $"{IdentificationOption.All.FirstOrDefault(type => type.Value == IdentificationType)?.Label ?? IdentificationType} {IdentificationNumber}";
            return string.IsNullOrWhiteSpace(PriceListCode) ? $"{Name} ({identification})" : $"{Name} ({identification}, lista {PriceListCode})";
        }
    }
}

public sealed record SaveCustomer(
    string IdentificationType,
    string IdentificationNumber,
    string Name,
    string? Email,
    string? Phone,
    string? Address,
    Guid? PriceListId = null);

public sealed record SuggestedSalePrice(
    Guid CustomerId,
    Guid ProductId,
    decimal Quantity,
    DateOnly Date,
    decimal SuggestedUnitPrice,
    decimal BaseProductPrice,
    Guid? PriceListId,
    string? PriceListCode,
    string? PriceListName,
    decimal? AppliedMinQuantity,
    bool CanOverridePrice);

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

public sealed record ProformaLineRequest(Guid ProductId, decimal Quantity, decimal Discount = 0m);
public sealed record CreateProformaRequest(Guid CustomerId, DateOnly ValidUntil, IReadOnlyList<ProformaLineRequest> Lines);
public sealed record ConvertProformaRequest(bool IsCredit = false, DateOnly? DueDate = null);
public sealed record ReviewSalesOrderRequest(string? Reason);
public sealed record CloseSalesOrderRequest(string Reason);
public sealed record DeliveryLineRequest(Guid OrderLineId, decimal Quantity);
public sealed record ConfirmSalesOrderDeliveryRequest(string IdempotencyKey, Guid WarehouseId,
    DateOnly DeliveryDate, IReadOnlyList<DeliveryLineRequest> Lines);
public sealed record ProformaListItem(Guid Id, string CustomerName, DateOnly CreatedOn,
    DateOnly ValidUntil, string Status, decimal Total, Guid? ConvertedOrderId)
{
    public string TotalLabel => $"{Status}, USD {Total:N2}";
    public bool IsOpen => Status == "Vigente";
    public string StatusLabel => Status == "Convertida" ? "Convertida en pedido" : Status;
}
public sealed record ProformaLineResponse(Guid Id, Guid ProductId, string Sku, string Name,
    decimal Quantity, decimal UnitPrice, decimal Discount, decimal TaxRate, decimal Subtotal,
    decimal TaxAmount, decimal Total);
public sealed record ProformaResponse(Guid Id, Guid CustomerId, string CustomerName,
    DateOnly CreatedOn, DateOnly ValidUntil, string Status, Guid? ConvertedOrderId,
    decimal Subtotal, decimal TaxTotal, decimal Total, IReadOnlyList<ProformaLineResponse> Lines);
public sealed record SalesOrderListItem(Guid Id, Guid ProformaId, string CustomerName,
    DateOnly OrderedOn, string Status, decimal Total, decimal PendingQuantity,
    bool IsCredit, DateOnly? DueDate)
{
    public string Summary => $"{Status}, pendiente {PendingQuantity:N2}, USD {Total:N2}";
    public string StatusLabel => SalesOrderStatusText.Label(Status);
    public bool IsCompleted => Status is "Entregado" or "Cerrado";
    public bool NeedsAttention => Status is "PendienteAprobacion" or "Rechazado";
}

public static class SalesOrderStatusText
{
    public static string Label(string status) => status switch
    {
        "PendienteAprobacion" => "Pendiente de aprobación",
        "Aprobado" => "Aprobado",
        "Rechazado" => "Rechazado",
        "Parcial" => "Entrega parcial",
        "Entregado" => "Entregado",
        "Cerrado" => "Cerrado",
        _ => status,
    };
}
public sealed record SalesOrderLineResponse(Guid Id, Guid ProductId, string Sku, string Name,
    bool TracksInventory, decimal Quantity, decimal DeliveredQuantity, decimal CancelledQuantity,
    decimal PendingQuantity, decimal UnitPrice, decimal Discount, decimal TaxRate, decimal Total)
{
    public string QuantitySummary =>
        $"{Name}, solicitado {Quantity:N2}, entregado {DeliveredQuantity:N2}, cancelado {CancelledQuantity:N2}, pendiente {PendingQuantity:N2}";
}
public sealed record SalesOrderDeliveryLineResponse(Guid OrderLineId, Guid ProductId, string Sku,
    string Name, decimal Quantity, decimal UnitPrice, decimal Discount, decimal TaxRate,
    decimal Subtotal, decimal TaxAmount, decimal Total);
public sealed record SalesOrderDeliveryResponse(Guid Id, string IdempotencyKey, Guid WarehouseId,
    DateOnly DeliveryDate, DateTimeOffset ConfirmedAtUtc, Guid? ConfirmedBy, Guid SaleId,
    Guid? StockMovementId, Guid? JournalEntryId, decimal Total,
    IReadOnlyList<SalesOrderDeliveryLineResponse> Lines)
{
    public string Display => $"{DeliveryDate:dd/MM/yyyy}, {Lines.Count} línea(s), USD {Total:N2}";
}
public sealed record SalesOrderResponse(Guid Id, Guid ProformaId, Guid CustomerId,
    string CustomerName, DateOnly OrderedOn, string Status, bool IsCredit, DateOnly? DueDate,
    decimal Total, Guid? ReviewedBy, DateTimeOffset? ReviewedAtUtc, string? ReviewDecision,
    string? ReviewReason, Guid? ClosedBy, DateTimeOffset? ClosedAtUtc, string? CloseReason,
    IReadOnlyList<SalesOrderLineResponse> Lines, IReadOnlyList<SalesOrderDeliveryResponse> Deliveries)
{
    public string StatusLabel => SalesOrderStatusText.Label(Status);
}

public sealed record SalesListFilter(DateOnly? From = null, DateOnly? To = null, bool OverdueOnly = false)
{
    public string Title => OverdueOnly ? "Facturas vencidas" : "Ventas confirmadas";
    public string Description => OverdueOnly
        ? "Facturas a crédito vencidas con saldo pendiente."
        : $"{From:dd/MM/yyyy} – {To:dd/MM/yyyy}";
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

    public Task<PagedResult<SimulatedInvoiceSummary>> ListSimulatedInvoicesAsync(int page, int pageSize,
        CancellationToken ct = default) =>
        api.GetAsync<PagedResult<SimulatedInvoiceSummary>>(
            $"api/v1/sales/simulated-invoices?page={page}&pageSize={pageSize}", ct);

    public Task<SimulatedInvoiceDetail> GetSimulatedInvoiceAsync(Guid saleId, CancellationToken ct = default) =>
        api.GetAsync<SimulatedInvoiceDetail>($"api/v1/sales/{saleId:D}/simulated-invoice", ct);

    public Task<List<ReceivedWithholdingItem>> ListReceivedWithholdingsAsync(Guid saleId, CancellationToken ct = default) =>
        api.GetAsync<List<ReceivedWithholdingItem>>($"api/v1/sales/{saleId:D}/received-withholdings", ct);

    public Task<ReceivedWithholdingItem> RegisterReceivedWithholdingAsync(Guid saleId, ReceivedWithholdingInput input,
        CancellationToken ct = default) =>
        api.SendJsonAsync<ReceivedWithholdingItem>(HttpMethod.Post, $"api/v1/sales/{saleId:D}/received-withholdings", input, ct);

    public Task<PagedResult<SaleResponse>> ListSalesAsync(int page, int pageSize, string? search,
        CancellationToken ct = default) => ListSalesAsync(page, pageSize, search, null, null, ct);

    public Task<PagedResult<SaleResponse>> ListSalesAsync(int page, int pageSize, string? search,
        Guid? customerId, string? status, CancellationToken ct = default) =>
        ListSalesAsync(page, pageSize, search, customerId, status, null, ct);

    public Task<PagedResult<SaleResponse>> ListSalesAsync(int page, int pageSize, string? search,
        Guid? customerId, string? status, SalesListFilter? filter, CancellationToken ct = default)
    {
        var path = filter?.OverdueOnly == true ? "api/v1/sales/overdue" : "api/v1/sales";
        var query = $"{path}?page={page}&pageSize={pageSize}";
        if (!string.IsNullOrWhiteSpace(search))
        {
            query += "&search=" + Uri.EscapeDataString(search.Trim());
        }
        if (customerId is not null) query += $"&customerId={customerId:D}";
        if (!string.IsNullOrWhiteSpace(status)) query += "&status=" + Uri.EscapeDataString(status);
        if (filter?.From is { } from)
            query += "&from=" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (filter?.To is { } to)
            query += "&to=" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return api.GetAsync<PagedResult<SaleResponse>>(query, ct);
    }

    public Task<SaleCollectionResult> RegisterCollectionAsync(Guid saleId, RegisterSaleCollection request, CancellationToken ct = default) =>
        api.SendJsonAsync<SaleCollectionResult>(HttpMethod.Post, $"api/v1/sales/{saleId:D}/collections", request, ct);

    /// <summary>Cuentas bancarias activas de la empresa (las mismas de Tesorería).</summary>
    public Task<List<CollectionBankAccount>> ListCollectionBanksAsync(CancellationToken ct = default) =>
        api.GetAsync<List<CollectionBankAccount>>("api/v1/purchase-bank-accounts", ct);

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

    public Task<ProformaResponse> CreateProformaAsync(CreateProformaRequest request, CancellationToken ct = default) =>
        api.SendJsonAsync<ProformaResponse>(HttpMethod.Post, "api/v1/sales/proformas", request, ct);

    public Task<PagedResult<ProformaListItem>> ListProformasAsync(int page, int pageSize, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<ProformaListItem>>($"api/v1/sales/proformas?page={page}&pageSize={pageSize}", ct);

    public Task<ProformaResponse> GetProformaAsync(Guid id, CancellationToken ct = default) =>
        api.GetAsync<ProformaResponse>($"api/v1/sales/proformas/{id:D}", ct);

    public Task<SalesOrderResponse> ConvertProformaAsync(Guid id, ConvertProformaRequest request,
        CancellationToken ct = default) =>
        api.SendJsonAsync<SalesOrderResponse>(HttpMethod.Post, $"api/v1/sales/proformas/{id:D}/convert", request, ct);

    public Task<PagedResult<SalesOrderListItem>> ListOrdersAsync(int page, int pageSize, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<SalesOrderListItem>>($"api/v1/sales/orders?page={page}&pageSize={pageSize}", ct);

    public Task<SalesOrderResponse> GetOrderAsync(Guid id, CancellationToken ct = default) =>
        api.GetAsync<SalesOrderResponse>($"api/v1/sales/orders/{id:D}", ct);

    public Task<SalesOrderResponse> ReviewOrderAsync(Guid id, bool approve, string? reason,
        CancellationToken ct = default) =>
        api.SendJsonAsync<SalesOrderResponse>(HttpMethod.Post,
            $"api/v1/sales/orders/{id:D}/{(approve ? "approve" : "reject")}", new ReviewSalesOrderRequest(reason), ct);

    public Task<SalesOrderDeliveryResponse> ConfirmDeliveryAsync(Guid id,
        ConfirmSalesOrderDeliveryRequest request, CancellationToken ct = default) =>
        api.SendJsonAsync<SalesOrderDeliveryResponse>(HttpMethod.Post,
            $"api/v1/sales/orders/{id:D}/deliveries", request, ct);

    public Task<SalesOrderResponse> CloseOrderAsync(Guid id, string reason, CancellationToken ct = default) =>
        api.SendJsonAsync<SalesOrderResponse>(HttpMethod.Post,
            $"api/v1/sales/orders/{id:D}/close", new CloseSalesOrderRequest(reason), ct);
    public Task<SuggestedSalePrice> GetSuggestedPriceAsync(
        Guid customerId, Guid productId, decimal quantity, DateOnly? date = null, CancellationToken ct = default)
    {
        var query = $"api/v1/sales/suggested-price?customerId={customerId:D}&productId={productId:D}&quantity={quantity.ToString(CultureInfo.InvariantCulture)}";
        if (date is { } d)
        {
            query += $"&date={d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        }

        return api.GetAsync<SuggestedSalePrice>(query, ct);
    }
}
