using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Modules.Inventory.Contracts;

namespace ERP.Modules.Sales.Models;

public enum SaleStatus { Draft = 1, Confirmed = 2 }

public sealed class Sale : ITenantOwned
{
    private readonly List<SaleLine> _lines = [];
    private Sale() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Number { get; private set; } = string.Empty;
    public string CustomerName { get; private set; } = string.Empty;
    public Guid? CustomerId { get; private set; }
    public DateOnly SaleDate { get; private set; }
    public bool IsCredit { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public SaleStatus Status { get; private set; }
    public decimal Subtotal { get; private set; }
    public decimal TaxTotal { get; private set; }
    public decimal Total { get; private set; }
    public SaleFiscalDocument? FiscalDocument { get; private set; }

    internal void RecordFiscalDocument(SaleFiscalDocument document) => FiscalDocument = document;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public Guid? JournalEntryId { get; private set; }
    public Guid? StockMovementId { get; private set; }
    public string ElectronicStatus { get; private set; } = "NotRequested";
    public string? EstablishmentCode { get; private set; }
    public string? EmissionPointCode { get; private set; }
    public long? InvoiceSequential { get; private set; }
    public string? AccessKey { get; private set; }
    public string? InvoiceXml { get; private set; }
    public string? InvoiceSchemaVersion { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public IReadOnlyList<SaleLine> Lines => _lines;

    internal void AddLine(SaleLine line) => _lines.Add(line);

    public static Sale Create(Guid id, Guid tenantId, string number, string customerName, Guid? customerId,
        DateOnly saleDate, string idempotencyKey, DateTimeOffset nowUtc, Guid? userId,
        bool isCredit = false, DateOnly? dueDate = null)
    {
        var name = customerName?.Trim() ?? string.Empty;
        if (name.Length is 0 or > 200)
            throw new DomainException("sale_customer_invalid", "El nombre del cliente es obligatorio y admite máximo 200 caracteres.");
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new DomainException("sale_idempotency_required", "La operación requiere una clave de idempotencia.");
        if (isCredit && (dueDate is null || dueDate < saleDate))
            throw new DomainException("sale_due_date_invalid", "Una venta a crédito requiere vencimiento igual o posterior a la fecha de venta.");
        if (!isCredit && dueDate is not null)
            throw new DomainException("sale_due_date_cash_invalid", "Las ventas de contado no admiten fecha de vencimiento.");

        return new Sale
        {
            Id = id,
            TenantId = tenantId,
            Number = number,
            CustomerName = name,
            CustomerId = customerId,
            SaleDate = saleDate,
            IsCredit = isCredit,
            DueDate = dueDate,
            Status = SaleStatus.Draft,
            IdempotencyKey = idempotencyKey.Trim(),
            CreatedAtUtc = nowUtc,
            CreatedBy = userId,
        };
    }

    public void SetTotals(decimal subtotal, decimal taxTotal)
    {
        if (Status != SaleStatus.Draft)
            throw new DomainException("sale_confirmed", "Una venta confirmada no puede modificarse.");
        Subtotal = decimal.Round(subtotal, 2);
        TaxTotal = decimal.Round(taxTotal, 2);
        Total = decimal.Round(Subtotal + TaxTotal, 2);
    }

    public void Confirm(Guid stockMovementId, Guid journalEntryId)
    {
        if (Status == SaleStatus.Confirmed) return;
        if (_lines.Count == 0)
            throw new DomainException("sale_no_lines", "La venta debe tener al menos un producto o servicio.");
        Status = SaleStatus.Confirmed;
        StockMovementId = stockMovementId;
        JournalEntryId = journalEntryId;
    }

    public void RecordSimulatedInvoice(long sequential, string accessKey, string xml, string schemaVersion,
        string establishmentCode, string emissionPointCode)
    {
        if (ElectronicStatus != "NotRequested")
            throw new DomainException("sale_electronic_invoice_already_requested", "La factura electrónica simulada ya fue generada.");
        InvoiceSequential = sequential;
        AccessKey = accessKey;
        InvoiceXml = xml;
        InvoiceSchemaVersion = schemaVersion;
        EstablishmentCode = establishmentCode;
        EmissionPointCode = emissionPointCode;
        ElectronicStatus = "SimulatedGenerated";
    }

    public void MarkSimulatedInvoiceSigned()
    {
        if (ElectronicStatus != "SimulatedGenerated")
            throw new DomainException("sale_electronic_invoice_state_invalid", "La factura debe estar generada antes de simular la firma.");
        ElectronicStatus = "SimulatedSigned";
    }

    public void MarkSimulatedInvoiceAuthorized()
    {
        if (ElectronicStatus != "SimulatedSigned")
            throw new DomainException("sale_electronic_invoice_state_invalid", "La firma simulada debe completarse antes de simular autorización.");
        ElectronicStatus = "SimulatedAuthorized";
    }
}

public sealed class SaleLine
{
    private readonly List<SaleLineComponent> _components = [];

    private SaleLine() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid SaleId { get; private set; }
    public Guid ProductId { get; private set; }
    public string Sku { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public decimal Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal Discount { get; private set; }
    public decimal TaxRate { get; private set; }
    public decimal TaxAmount { get; private set; }
    public decimal LineTotal { get; private set; }
    public Guid? PriceListId { get; private set; }
    public string? PriceListCode { get; private set; }
    public decimal SuggestedUnitPrice { get; private set; }
    public bool PriceOverridden { get; private set; }
    public IReadOnlyList<SaleLineComponent> Components => _components;

    public string? LotAllocationsJson { get; internal set; }

    internal void AddComponent(SaleLineComponent component) => _components.Add(component);

    public static SaleLine Create(
        Guid tenantId,
        Guid saleId,
        ProductSummary product,
        decimal quantity,
        decimal unitPrice,
        decimal discount,
        decimal taxRate,
        Guid? priceListId = null,
        string? priceListCode = null,
        decimal? suggestedUnitPrice = null,
        bool priceOverridden = false)
    {
        if (quantity <= 0 || decimal.Round(quantity, 4) != quantity)
            throw new DomainException("sale_quantity_invalid", "La cantidad debe ser mayor que cero y tener máximo 4 decimales.");
        if (unitPrice < 0 || decimal.Round(unitPrice, 4) != unitPrice)
            throw new DomainException("sale_price_invalid", "El precio no puede ser negativo y admite máximo 4 decimales.");
        if (discount < 0 || decimal.Round(discount, 2) != discount)
            throw new DomainException("sale_discount_invalid", "El descuento no puede ser negativo y admite máximo 2 decimales.");
        var baseAmount = decimal.Round(quantity * unitPrice - discount, 2);
        if (baseAmount < 0)
            throw new DomainException("sale_discount_too_high", "El descuento no puede superar el importe de la línea.");
        var taxAmount = decimal.Round(baseAmount * taxRate / 100m, 2);
        return new SaleLine
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            SaleId = saleId,
            ProductId = product.ProductId,
            Sku = product.Code,
            Name = product.Name,
            Quantity = quantity,
            UnitPrice = unitPrice,
            Discount = discount,
            TaxRate = taxRate,
            TaxAmount = taxAmount,
            LineTotal = baseAmount + taxAmount,
            PriceListId = priceListId == Guid.Empty ? null : priceListId,
            PriceListCode = string.IsNullOrWhiteSpace(priceListCode) ? null : priceListCode.Trim(),
            SuggestedUnitPrice = suggestedUnitPrice ?? unitPrice,
            PriceOverridden = priceOverridden,
        };
    }
}

public sealed class SaleLineComponent : ITenantOwned
{
    private SaleLineComponent() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid SaleId { get; private set; }
    public Guid SaleLineId { get; private set; }
    public Guid ComponentProductId { get; private set; }
    public string ComponentSku { get; private set; } = string.Empty;
    public string ComponentName { get; private set; } = string.Empty;
    public decimal QuantityPerKit { get; private set; }
    public decimal TotalQuantity { get; private set; }

    internal static SaleLineComponent Create(
        Guid tenantId,
        Guid saleId,
        Guid saleLineId,
        Guid componentProductId,
        string componentSku,
        string componentName,
        decimal quantityPerKit,
        decimal totalQuantity) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            SaleId = saleId,
            SaleLineId = saleLineId,
            ComponentProductId = componentProductId,
            ComponentSku = componentSku,
            ComponentName = componentName,
            QuantityPerKit = quantityPerKit,
            TotalQuantity = totalQuantity,
        };
}
