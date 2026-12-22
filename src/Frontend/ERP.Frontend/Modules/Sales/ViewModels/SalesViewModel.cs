using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Ui.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Sales.ViewModels;

public sealed partial class SalesViewModel : ViewModelBase
{
    private readonly SalesApi _api;
    private readonly InventoryApi _inventory;
    private string _idempotencyKey = Guid.CreateVersion7().ToString();
    private int _priceQuoteVersion;
    private string _deliveryIdempotencyKey = Guid.CreateVersion7().ToString();

    public SalesViewModel(SalesApi api, InventoryApi inventory, SessionState session, SalesListFilter? filter = null)
    {
        _api = api;
        _inventory = inventory;
        Filter = filter;
        CanConfirm = session.Can("sales.invoices.issue");
        CanCreateCustomer = session.Can("sales.customers.write");
        CanRead = session.Can("sales.invoices.read");
        CanReadReceivables = session.Can("sales.receivables.read");
        CanReadProformas = session.Can("sales.proformas.read");
        CanWriteProformas = session.Can("sales.proformas.write");
        CanConvertProformas = session.Can("sales.orders.write");
        CanReadOrders = session.Can("sales.orders.read");
        CanApproveOrders = session.Can("sales.orders.approve");
        CanDeliverOrders = session.Can("sales.orders.deliver");
        CanCloseOrders = session.Can("sales.orders.close");
        CanReadTraceability = session.Can("inventory.kardex.read");
        CanReadProducts = session.Can("inventory.products.read");
        CanOverridePrice = session.Can("sales.prices.override");
        Corrections = new DocumentCorrectionViewModel(false, _api.CorrectAsync);
        _ = InitializeAsync();
    }

    public bool CanConfirm { get; }
    public bool CanCreateCustomer { get; }
    public SalesListFilter? Filter { get; }
    public bool IsListOnly => Filter is not null;
    public string ListTitle => Filter?.Title ?? "Historial de ventas";
    public bool ShowProformas => !IsListOnly && CanReadProformas;
    public bool ShowOrders => !IsListOnly && CanReadOrders;
    public bool ShowReceivables => !IsListOnly && CanReadReceivables;
    public bool CanRead { get; }
    public bool CanReadReceivables { get; }
    public bool CanReadProformas { get; }
    public bool CanWriteProformas { get; }
    public bool CanConvertProformas { get; }
    public bool CanReadOrders { get; }
    public bool CanApproveOrders { get; }
    public bool CanDeliverOrders { get; }
    public bool CanCloseOrders { get; }
    public bool CanCreateSalesOrProformas => CanConfirm || CanWriteProformas;
    public bool CanReadTraceability { get; }
    public bool CanReadProducts { get; }
    public bool CanOverridePrice { get; }
    public bool CanConsultStock => SelectedProduct is { } product
        && ((CanReadTraceability && (product.TracksLots || product.TracksSerials))
            || ((CanReadTraceability || CanReadProducts) && product.IsKit));
    public DocumentCorrectionViewModel Corrections { get; }
    public ObservableCollection<ProductItem> Products { get; } = [];
    public ObservableCollection<CustomerItem> Customers { get; } = [];
    public ObservableCollection<WarehouseItem> Warehouses { get; } = [];
    public ObservableCollection<SaleResponse> Sales { get; } = [];
    public ObservableCollection<SalesDraftLine> DraftLines { get; } = [];
    public ObservableCollection<ProformaListItem> Proformas { get; } = [];
    public ObservableCollection<SalesOrderListItem> Orders { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConsultStock))]
    public partial ProductItem? SelectedProduct { get; set; }

    [ObservableProperty] public partial CustomerItem? SelectedCustomer { get; set; }

    public IReadOnlyList<IdentificationOption> CustomerIdentificationTypes => IdentificationOption.All;
    [ObservableProperty] public partial bool IsCustomerFormOpen { get; set; }
    [ObservableProperty] public partial IdentificationOption NewCustomerType { get; set; } = IdentificationOption.All[0];
    [ObservableProperty] public partial string NewCustomerNumber { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewCustomerName { get; set; } = string.Empty;
    [ObservableProperty] public partial string? CustomerFormError { get; set; }

    [RelayCommand]
    private void OpenCustomerForm()
    {
        if (CanCreateCustomer)
        {
            CustomerFormError = null;
            IsCustomerFormOpen = true;
        }
    }

    [RelayCommand]
    private void CancelCustomerForm() => ResetCustomerForm();

    private void ResetCustomerForm()
    {
        IsCustomerFormOpen = false;
        NewCustomerType = IdentificationOption.All[0];
        NewCustomerNumber = string.Empty;
        NewCustomerName = string.Empty;
        CustomerFormError = null;
    }

    [RelayCommand]
    private Task CreateCustomerInSaleAsync() => RunAsync(async () =>
    {
        if (!CanCreateCustomer || !IsCustomerFormOpen)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(NewCustomerNumber) || string.IsNullOrWhiteSpace(NewCustomerName))
        {
            CustomerFormError = "Ingrese la identificación y el nombre del cliente.";
            return;
        }
        CustomerFormError = null;
        var request = new SaveCustomer(NewCustomerType.Value, NewCustomerNumber.Trim(),
            NewCustomerName.Trim(), null, null, null);
        var customer = await _api.CreateCustomerAsync(request);
        Customers.Add(customer);
        SelectedCustomer = customer;
        ResetCustomerForm();
        SuccessMessage = $"Cliente {customer.Name} creado y seleccionado.";
    });

    [ObservableProperty] public partial WarehouseItem? SelectedWarehouse { get; set; }

    [ObservableProperty]
    public partial string QuantityText { get; set; } = "1";

    [ObservableProperty]
    public partial string? SerialNumbersText { get; set; }

    [ObservableProperty]
    public partial string? StockAvailability { get; set; }

    [ObservableProperty]
    public partial decimal? SuggestedUnitPrice { get; set; }

    /// <summary>Código con que el servidor marca un precio que viene de una oferta anti-pérdidas.</summary>
    public const string OfferPriceCode = "OFERTA";

    [ObservableProperty]
    public partial string? AppliedPriceListCode { get; set; }

    [ObservableProperty]
    public partial string UnitPriceText { get; set; } = "0";

    [ObservableProperty]
    public partial string? SuggestedPriceHint { get; set; }

    partial void OnSelectedProductChanged(ProductItem? value)
    {
        StockAvailability = null;
        SerialNumbersText = null;
        UpdatePricingFromSelection();
    }

    partial void OnSelectedCustomerChanged(CustomerItem? value) => UpdatePricingFromSelection();

    partial void OnSelectedWarehouseChanged(WarehouseItem? value) => StockAvailability = null;

    partial void OnQuantityTextChanged(string value)
    {
        StockAvailability = null;
        // Siempre se consulta: además de la lista del cliente puede haber una oferta anti-pérdidas vigente.
        if (SelectedCustomer is not null && SelectedProduct is not null)
        {
            _ = ConsultSuggestedPriceAsync();
        }
    }

    private void UpdatePricingFromSelection()
    {
        if (SelectedProduct is not { } product)
        {
            SuggestedUnitPrice = null;
            AppliedPriceListCode = null;
            UnitPriceText = "0";
            SuggestedPriceHint = null;
            return;
        }

        SuggestedUnitPrice = product.Price;
        AppliedPriceListCode = null;
        UnitPriceText = product.Price.ToString(CultureInfo.CurrentCulture);
        SuggestedPriceHint = $"Precio sugerido (ficha): USD {product.Price:0.00##}";

        if (SelectedCustomer is not null)
        {
            _ = ConsultSuggestedPriceAsync();
        }
    }

    [ObservableProperty] public partial string DiscountText { get; set; } = "0";
    [ObservableProperty] public partial bool IsCredit { get; set; }
    [ObservableProperty] public partial bool IncludeFiscalDocument { get; set; }
    [ObservableProperty] public partial SaleFiscalForm FiscalForm { get; private set; } = new();
    [ObservableProperty] public partial string DueDateText { get; set; } = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    [ObservableProperty] public partial CustomerStatement? Statement { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial string? SelectedStatus { get; set; } = "Todos";
    [ObservableProperty] public partial string ProformaValidUntilText { get; set; } = DateTime.Today.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    [ObservableProperty] public partial ProformaResponse? SelectedProforma { get; set; }
    [ObservableProperty] public partial SalesOrderListItem? SelectedOrderItem { get; set; }
    [ObservableProperty] public partial SalesOrderResponse? SelectedOrder { get; set; }
    [ObservableProperty] public partial SalesOrderLineResponse? SelectedOrderLine { get; set; }
    [ObservableProperty] public partial string DeliveryQuantityText { get; set; } = "1";
    [ObservableProperty] public partial string OrderReviewReason { get; set; } = string.Empty;
    [ObservableProperty] public partial string CloseOrderReason { get; set; } = string.Empty;
    [ObservableProperty] public partial SaleResponse? WithholdingSale { get; private set; }
    [ObservableProperty] public partial DateTime? WithholdingDate { get; set; }
    [ObservableProperty] public partial string? WithholdingAuthorization { get; set; }
    [ObservableProperty] public partial decimal? WithholdingIncomeTax { get; set; } = 0m;
    [ObservableProperty] public partial decimal? WithholdingVat { get; set; } = 0m;
    [ObservableProperty] public partial string? WithholdingMessage { get; private set; }
    public ObservableCollection<ReceivedWithholdingItem> ReceivedWithholdings { get; } = [];
    public IReadOnlyList<string> SaleStatuses { get; } = ["Todos", "Confirmed", "Draft"];

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    [ObservableProperty]
    public partial SaleResponse? LastSale { get; set; }

    [ObservableProperty]
    public partial bool CanSubmit { get; set; } = true;

    [ObservableProperty] public partial int SalesPage { get; set; } = 1;
    [ObservableProperty] public partial int SalesTotalPages { get; set; } = 1;
    [ObservableProperty] public partial int SalesTotalCount { get; set; }

    public string SalesPageLabel => $"Página {SalesPage} de {Math.Max(SalesTotalPages, 1)}";
    public bool CanGoPrevious => !IsBusy && SalesPage > 1;
    public bool CanGoNext => !IsBusy && SalesPage < Math.Max(SalesTotalPages, 1);
    public decimal DraftTotal => DraftLines.Sum(line => line.LineTotal);

    /// <summary>Texto en español para los valores del filtro de estado.</summary>
    public static readonly Avalonia.Data.Converters.IValueConverter SaleStatusLabel =
        new Avalonia.Data.Converters.FuncValueConverter<string?, string>(status => status switch
        {
            "Confirmed" => "Confirmadas",
            "Draft" => "Borradores",
            "Todos" or null => "Todos los estados",
            _ => status,
        });

    partial void OnSelectedStatusChanged(string? value)
    {
        if (CanRead && !IsListOnly)
        {
            SalesPage = 1;
            _ = LoadSalesCommand.ExecuteAsync(null);
        }
    }

    partial void OnSalesPageChanged(int value)
    {
        OnPropertyChanged(nameof(SalesPageLabel));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
    }

    partial void OnSalesTotalPagesChanged(int value)
    {
        OnPropertyChanged(nameof(SalesPageLabel));
        OnPropertyChanged(nameof(CanGoNext));
    }

    private async Task InitializeAsync()
    {
        if (IsListOnly)
        {
            await LoadSalesAsync();
            return;
        }

        await RunAsync(async () =>
        {
            var page = await _inventory.ListProductsAsync(1, 100, null, null, true);
            Products.Clear();
            foreach (var product in page.Items)
            {
                Products.Add(product);
            }
            var customers = await _api.ListCustomersAsync(1, 100, null, true);
            Customers.Clear();
            foreach (var customer in customers.Items)
            {
                Customers.Add(customer);
            }
            var warehouses = await _inventory.ListWarehousesAsync();
            Warehouses.Clear();
            foreach (var warehouse in warehouses.Where(w => w.IsActive))
            {
                Warehouses.Add(warehouse);
            }
            SelectedWarehouse = Warehouses.FirstOrDefault(w => w.IsDefault) ?? Warehouses.FirstOrDefault();
            if (CanRead)
            {
                await LoadSalesCoreAsync();
            }
            if (CanReadProformas || CanReadOrders)
                await LoadSalesOrderFlowCoreAsync();
        });
    }

    [RelayCommand]
    private void AddLine()
    {
        if (SelectedProduct is null || !decimal.TryParse(QuantityText, out var quantity) || quantity <= 0
            || !decimal.TryParse(DiscountText, out var discount) || discount < 0)
        {
            ErrorMessage = "Seleccione un producto e ingrese cantidad y descuento válidos.";
            return;
        }

        if (!TryResolveLinePricing(SelectedProduct, out var displayPrice, out var overridePrice))
        {
            return;
        }

        DraftLines.Add(new SalesDraftLine(
            SelectedProduct, quantity, discount, ReadSerials(SelectedProduct), displayPrice, overridePrice, AppliedPriceListCode));
        SelectedProduct = null;
        SerialNumbersText = null;
        QuantityText = "1";
        DiscountText = "0";
        OnPropertyChanged(nameof(DraftTotal));
        ErrorMessage = null;
    }

    [RelayCommand]
    private void RemoveLine(SalesDraftLine? line)
    {
        if (line is not null) DraftLines.Remove(line);
        OnPropertyChanged(nameof(DraftTotal));
    }

    private string[]? ReadSerials(ProductItem product) => product.TracksSerials
        ? SerialNumbersText?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? []
        : null;

    private bool TryResolveLinePricing(ProductItem product, out decimal displayPrice, out decimal? overridePrice)
    {
        var suggested = SuggestedUnitPrice ?? product.Price;
        displayPrice = suggested;
        overridePrice = null;

        if (string.IsNullOrWhiteSpace(UnitPriceText))
        {
            return true;
        }

        if (!PriceParser.TryParse(UnitPriceText, out var enteredPrice) || enteredPrice < 0m || decimal.Round(enteredPrice, 4) != enteredPrice)
        {
            ErrorMessage = "Ingrese un precio unitario válido no negativo con hasta 4 decimales.";
            return false;
        }

        if (enteredPrice != suggested)
        {
            if (!CanOverridePrice)
            {
                ErrorMessage = "No tiene permiso para modificar el precio sugerido.";
                return false;
            }

            displayPrice = enteredPrice;
            overridePrice = enteredPrice;
        }

        return true;
    }

    [RelayCommand]
    private Task ConsultSuggestedPriceAsync() => RunAsync(async () =>
    {
        if (SelectedCustomer is not { } customer || SelectedProduct is not { } product)
        {
            return;
        }

        if (!PriceParser.TryParse(QuantityText, out var quantity) || quantity <= 0m)
        {
            return;
        }

        var quoteVersion = ++_priceQuoteVersion;
        var quote = await _api.GetSuggestedPriceAsync(customer.Id, product.Id, quantity);
        if (quoteVersion == _priceQuoteVersion && SelectedCustomer == customer && SelectedProduct == product
            && PriceParser.TryParse(QuantityText, out var currentQuantity) && currentQuantity == quantity)
        {
            SuggestedUnitPrice = quote.SuggestedUnitPrice;
            AppliedPriceListCode = quote.PriceListCode;
            UnitPriceText = quote.SuggestedUnitPrice.ToString(CultureInfo.CurrentCulture);
            SuggestedPriceHint = quote.PriceListCode switch
            {
                OfferPriceCode => $"Precio de oferta ({quote.PriceListName}): USD {quote.SuggestedUnitPrice:0.00##}, antes USD {quote.BaseProductPrice:0.00##}",
                { } code => $"Precio sugerido de la lista {code} (desde {quote.AppliedMinQuantity:0.####}): USD {quote.SuggestedUnitPrice:0.00##}",
                _ => $"Precio sugerido (ficha): USD {quote.SuggestedUnitPrice:0.00##}",
            };
        }
    });

    [RelayCommand]
    private Task ConsultStockAsync() => RunAsync(async () =>
    {
        if (!CanConsultStock || SelectedProduct is not { } product || SelectedWarehouse is not { } warehouse)
            return;

        var enteredQuantity = QuantityText;
        string message;
        if (product.IsKit)
        {
            var availability = await _inventory.GetKitAvailabilityAsync(product.Id, warehouse.Id);
            message = $"Disponibilidad del kit: {availability.MaxAvailable:0} armables, costo est. USD {availability.EstimatedUnitCost:0.0000}";
        }
        else if (product.TracksSerials)
        {
            var stock = await _inventory.GetAvailableSerialsAsync(product.Id, warehouse.Id);
            message = stock.Serials.Count == 0
                ? "No hay series disponibles en esta bodega."
                : $"Disponibles: {string.Join(", ", stock.Serials.Select(serial => serial.SerialNumber))}";
        }
        else
        {
            if (!decimal.TryParse(enteredQuantity, out var quantity) || quantity <= 0m)
            {
                ErrorMessage = "Ingrese una cantidad válida para consultar los lotes.";
                return;
            }

            var proposal = await _inventory.ProposeFefoAsync(product.Id, warehouse.Id, quantity);
            message = proposal.Allocations.Count == 0
                ? "No hay lotes vigentes con saldo en esta bodega."
                : $"Propuesta: {string.Join(", ", proposal.Allocations.Select(lot => $"{lot.LotCode} × {lot.AllocatedQuantity:0.####}, vence {lot.ExpirationDate:dd/MM/yyyy}"))}";
            if (proposal.AllocatedQuantity > 0m && proposal.AllocatedQuantity < quantity)
                message += $", Solo hay {proposal.AllocatedQuantity:0.####} disponibles.";
        }

        if (SelectedProduct == product && SelectedWarehouse == warehouse && QuantityText == enteredQuantity)
            StockAvailability = message;
    });

    [RelayCommand]
    private Task ConfirmAsync() => RunAsync(async () =>
    {
        if (!CanSubmit)
        {
            return;
        }
        if (SelectedCustomer is null)
        {
            ErrorMessage = "Seleccione un cliente registrado.";
            return;
        }
        if (DraftLines.Count == 0 && SelectedProduct is null)
        {
            ErrorMessage = "Seleccione un producto o servicio.";
            return;
        }
        if (DraftLines.Count == 0 && (!decimal.TryParse(QuantityText, out var enteredQuantity) || enteredQuantity <= 0))
        {
            ErrorMessage = "Ingrese una cantidad válida mayor que cero.";
            return;
        }
        if (DraftLines.Count == 0 && (!decimal.TryParse(DiscountText, out var enteredDiscount) || enteredDiscount < 0))
        {
            ErrorMessage = "Ingrese un descuento válido no negativo.";
            return;
        }
        var lines = DraftLines.ToList();
        if (lines.Count == 0 && SelectedProduct is not null
            && decimal.TryParse(QuantityText, out var currentQuantity) && currentQuantity > 0
            && decimal.TryParse(DiscountText, out var currentDiscount) && currentDiscount >= 0)
        {
            if (!TryResolveLinePricing(SelectedProduct, out var displayPrice, out var overridePrice))
            {
                return;
            }

            lines.Add(new SalesDraftLine(
                SelectedProduct, currentQuantity, currentDiscount, ReadSerials(SelectedProduct), displayPrice, overridePrice, AppliedPriceListCode));
        }
        if (lines.Count == 0)
        {
            ErrorMessage = SelectedProduct is null
                ? "Seleccione un producto o servicio."
                : "Ingrese cantidad y descuento válidos para la línea.";
            return;
        }
        if (lines.Any(line => line.Product.TracksSerials && line.SerialNumbers?.Count != line.Quantity))
        {
            ErrorMessage = "Ingrese un número de serie por unidad, con una serie por línea.";
            return;
        }

        var fiscalDocument = IncludeFiscalDocument ? FiscalForm.Read() : null;
        var fiscalDate = IncludeFiscalDocument && FiscalForm.Date is { } date
            ? DateOnly.FromDateTime(date)
            : (DateOnly?)null;
        if (IncludeFiscalDocument && (fiscalDocument is null || fiscalDate is null))
        {
            ErrorMessage = "Complete los datos de la factura y su fecha. Ingrese cero en los importes que no apliquen.";
            return;
        }
        DateOnly? dueDate = null;
        if (IsCredit)
        {
            if (!DateOnly.TryParse(DueDateText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDueDate)
                || parsedDueDate < (fiscalDate ?? DateOnly.FromDateTime(DateTime.Today)))
            {
                ErrorMessage = "Ingrese un vencimiento válido para la venta a crédito.";
                return;
            }
            dueDate = parsedDueDate;
        }
        if (SelectedWarehouse is null)
        {
            ErrorMessage = "Seleccione una bodega activa.";
            return;
        }

        CanSubmit = false;
        try
        {
            var saleLines = lines.Select(line => new SaleLineRequest(line.Product.Id, line.Quantity, line.Discount)
            {
                SerialNumbers = line.SerialNumbers,
                UnitPrice = line.RequestedUnitPrice,
            }).ToList();

            var request = new ConfirmSaleRequest(SelectedCustomer.Id, fiscalDate, _idempotencyKey,
                SelectedWarehouse.Id, saleLines, simulateElectronicInvoice: !IncludeFiscalDocument,
                isCredit: IsCredit, dueDate: dueDate)
            {
                FiscalDocument = fiscalDocument,
            };
            var sale = await _api.ConfirmAsync(request);
            LastSale = sale;
            SuccessMessage = sale.Status == "Confirmed"
                ? $"Venta confirmada {sale.Number}: USD {sale.Total:0.00}. {sale.ElectronicStatusLabel}."
                : $"Venta registrada en estado {sale.Status}.";
            _idempotencyKey = Guid.CreateVersion7().ToString();
            DraftLines.Clear();
            IsCredit = false;
            IncludeFiscalDocument = false;
            FiscalForm = new SaleFiscalForm();
            Statement = null;
            SalesPage = 1;
            if (CanRead)
            {
                await LoadSalesCoreAsync();
            }
        }
        finally
        {
            CanSubmit = true;
        }
    });

    [RelayCommand]
    private void Reset()
    {
        SuccessMessage = null;
        LastSale = null;
        SelectedCustomer = null;
        QuantityText = "1";
        DiscountText = "0";
        IsCredit = false;
        IncludeFiscalDocument = false;
        FiscalForm = new SaleFiscalForm();
        DueDateText = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        DraftLines.Clear();
        Statement = null;
        OnPropertyChanged(nameof(DraftTotal));
        SelectedProduct = null;
        SelectedWarehouse = Warehouses.FirstOrDefault(w => w.IsDefault) ?? Warehouses.FirstOrDefault();
        _idempotencyKey = Guid.CreateVersion7().ToString();
        CanSubmit = true;
    }

    [RelayCommand]
    private void OpenCorrection(SaleResponse? sale)
    {
        if (CanConfirm && sale is { CanBeCorrected: true })
        {
            Corrections.Open(sale.Id, sale.Number, sale.SaleDate,
                sale.Lines.Select(l => new CorrectionLineInput(l.Id, l.Name, l.Quantity,
                    Products.FirstOrDefault(p => p.Id == l.ProductId)?.TrackingMode ?? "None")).ToList());
        }
    }

    [RelayCommand]
    private Task OpenWithholdingsAsync(SaleResponse? sale) => RunAsync(async () =>
    {
        if (!CanRead || sale is not { IsConfirmed: true })
            return;

        CloseWithholdings();
        var items = await _api.ListReceivedWithholdingsAsync(sale.Id);
        foreach (var item in items)
            ReceivedWithholdings.Add(item);
        WithholdingDate = DateTime.Today;
        WithholdingAuthorization = null;
        WithholdingIncomeTax = 0m;
        WithholdingVat = 0m;
        WithholdingSale = sale;
    });

    [RelayCommand]
    private void CloseWithholdings()
    {
        WithholdingSale = null;
        WithholdingMessage = null;
        ReceivedWithholdings.Clear();
    }

    [RelayCommand]
    private Task RegisterWithholdingAsync() => RunAsync(async () =>
    {
        if (!CanConfirm || WithholdingSale is not { } sale)
            return;

        WithholdingMessage = null;
        var authorization = WithholdingAuthorization?.Trim() ?? string.Empty;
        if (WithholdingDate is not { } date || authorization.Length is < 10 or > 49 || !authorization.All(char.IsAsciiDigit)
            || WithholdingIncomeTax is not { } incomeTax || WithholdingVat is not { } vat
            || incomeTax < 0m || vat < 0m || incomeTax + vat == 0m)
        {
            ErrorMessage = "Indique la fecha, la autorización y al menos un importe positivo de retención.";
            return;
        }

        var item = await _api.RegisterReceivedWithholdingAsync(sale.Id,
            new ReceivedWithholdingInput(DateOnly.FromDateTime(date), authorization, incomeTax, vat));
        if (!ReceivedWithholdings.Any(row => row.Id == item.Id))
            ReceivedWithholdings.Add(item);
        WithholdingAuthorization = null;
        WithholdingIncomeTax = 0m;
        WithholdingVat = 0m;
        WithholdingMessage = "Retención guardada.";
    });

    [RelayCommand]
    private Task LoadSalesAsync() => RunAsync(LoadSalesCoreAsync);

    [RelayCommand]
    private Task ClearSalesSearchAsync()
    {
        SearchText = string.Empty;
        SalesPage = 1;
        return LoadSalesAsync();
    }

    [RelayCommand]
    private Task LoadStatementAsync() => RunAsync(async () =>
    {
        if (SelectedCustomer is null) { ErrorMessage = "Seleccione un cliente para consultar su cartera."; return; }
        Statement = await _api.GetCustomerStatementAsync(SelectedCustomer.Id);
    });

    private async Task LoadSalesCoreAsync()
    {
        var result = await _api.ListSalesAsync(SalesPage, 20, SearchText,
            customerId: SelectedCustomer?.Id,
            status: Filter is { OverdueOnly: false } ? "Confirmed" : SelectedStatus == "Todos" ? null : SelectedStatus,
            filter: Filter);
        Sales.Clear();
        foreach (var sale in result.Items)
        {
            Sales.Add(sale);
        }
        SalesTotalPages = Math.Max(1, (int)Math.Ceiling(result.TotalCount / (double)result.PageSize));
        SalesTotalCount = result.TotalCount;
    }

    [RelayCommand]
    private Task CreateProformaAsync() => RunAsync(async () =>
    {
        if (!CanWriteProformas)
        {
            ErrorMessage = "No tiene permiso para crear proformas.";
            return;
        }
        if (SelectedCustomer is null)
        {
            ErrorMessage = "Seleccione un cliente registrado.";
            return;
        }
        if (DraftLines.Count == 0)
        {
            ErrorMessage = "Agregue al menos una línea a la proforma.";
            return;
        }
        if (!DateOnly.TryParse(ProformaValidUntilText, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var validUntil)
            || validUntil < DateOnly.FromDateTime(DateTime.UtcNow))
        {
            ErrorMessage = "Ingrese una fecha de vigencia válida desde hoy.";
            return;
        }

        var request = new CreateProformaRequest(SelectedCustomer.Id, validUntil,
            DraftLines.Select(line => new ProformaLineRequest(line.Product.Id, line.Quantity, line.Discount)).ToList());
        var proforma = await _api.CreateProformaAsync(request);
        SuccessMessage = $"Proforma {proforma.Id:N} creada por USD {proforma.Total:0.00}.";
        DraftLines.Clear();
        OnPropertyChanged(nameof(DraftTotal));
        await LoadSalesOrderFlowCoreAsync();
    });

    [RelayCommand]
    private Task ConvertProformaAsync(ProformaListItem? proforma) => RunAsync(async () =>
    {
        if (!CanConvertProformas || proforma is null || proforma.Status != "Vigente")
            return;
        DateOnly? dueDate = null;
        if (IsCredit)
        {
            if (!DateOnly.TryParse(DueDateText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDueDate)
                || parsedDueDate < DateOnly.FromDateTime(DateTime.UtcNow))
            {
                ErrorMessage = "Ingrese un vencimiento válido para el pedido a crédito.";
                return;
            }
            dueDate = parsedDueDate;
        }
        var request = new ConvertProformaRequest(IsCredit, dueDate);
        var order = await _api.ConvertProformaAsync(proforma.Id, request);
        SelectedOrderItem = new SalesOrderListItem(order.Id, order.ProformaId, order.CustomerName,
            order.OrderedOn, order.Status, order.Total, order.Lines.Sum(line => line.PendingQuantity),
            order.IsCredit, order.DueDate);
        SelectedOrder = order;
        SelectedOrderLine = order.Lines.FirstOrDefault(line => line.PendingQuantity > 0m);
        SuccessMessage = $"Pedido creado en estado {order.Status}.";
        await LoadSalesOrderFlowCoreAsync();
    });

    [RelayCommand]
    private Task SelectProformaAsync(ProformaListItem? proforma) => RunAsync(async () =>
    {
        if (proforma is not null)
            SelectedProforma = await _api.GetProformaAsync(proforma.Id);
    });

    [RelayCommand]
    private Task SelectOrderAsync(SalesOrderListItem? order) => RunAsync(async () =>
    {
        if (order is null)
            return;
        SelectedOrderItem = order;
        SelectedOrder = await _api.GetOrderAsync(order.Id);
        SelectedOrderLine = SelectedOrder.Lines.FirstOrDefault(line => line.PendingQuantity > 0m);
        DeliveryQuantityText = SelectedOrderLine is null
            ? "0" : SelectedOrderLine.PendingQuantity.ToString(CultureInfo.InvariantCulture);
    });

    [RelayCommand]
    private Task ApproveOrderAsync() => ReviewOrderCoreAsync(approve: true);

    [RelayCommand]
    private Task RejectOrderAsync() => ReviewOrderCoreAsync(approve: false);

    private Task ReviewOrderCoreAsync(bool approve) => RunAsync(async () =>
    {
        if (!CanApproveOrders || SelectedOrder is null)
            return;
        var order = await _api.ReviewOrderAsync(SelectedOrder.Id, approve, OrderReviewReason);
        SelectedOrder = order;
        SuccessMessage = approve ? "Pedido aprobado." : "Pedido rechazado.";
        await LoadSalesOrderFlowCoreAsync();
    });

    [RelayCommand]
    private Task ConfirmOrderDeliveryAsync() => RunAsync(async () =>
    {
        if (!CanDeliverOrders || SelectedOrder is null || SelectedOrderLine is null
            || SelectedWarehouse is null
            || !decimal.TryParse(DeliveryQuantityText, NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity)
            || quantity <= 0m)
        {
            ErrorMessage = "Seleccione un pedido, línea, bodega e ingrese una cantidad válida.";
            return;
        }
        var request = new ConfirmSalesOrderDeliveryRequest(_deliveryIdempotencyKey,
            SelectedWarehouse.Id, DateOnly.FromDateTime(DateTime.UtcNow),
            [new DeliveryLineRequest(SelectedOrderLine.Id, quantity)]);
        var delivery = await _api.ConfirmDeliveryAsync(SelectedOrder.Id, request);
        _deliveryIdempotencyKey = Guid.CreateVersion7().ToString();
        SuccessMessage = $"Entrega confirmada. Venta {delivery.SaleId:D}; total USD {delivery.Total:0.00}.";
        SelectedOrder = await _api.GetOrderAsync(SelectedOrder.Id);
        SelectedOrderLine = SelectedOrder.Lines.FirstOrDefault(line => line.PendingQuantity > 0m);
        DeliveryQuantityText = SelectedOrderLine is null
            ? "0" : SelectedOrderLine.PendingQuantity.ToString(CultureInfo.InvariantCulture);
        await LoadSalesOrderFlowCoreAsync();
    });

    [RelayCommand]
    private Task CloseOrderAsync() => RunAsync(async () =>
    {
        if (!CanCloseOrders || SelectedOrder is null)
            return;
        var order = await _api.CloseOrderAsync(SelectedOrder.Id, CloseOrderReason);
        SelectedOrder = order;
        SuccessMessage = "Pedido cerrado; el saldo pendiente quedó cancelado con motivo.";
        await LoadSalesOrderFlowCoreAsync();
    });

    private const int FlowPageSize = 10;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPreviousProformas), nameof(CanGoNextProformas))]
    public partial int ProformasPage { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPreviousProformas), nameof(CanGoNextProformas))]
    public partial int ProformasTotalPages { get; set; } = 1;

    [ObservableProperty] public partial int ProformasTotalCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPreviousOrders), nameof(CanGoNextOrders))]
    public partial int OrdersPage { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPreviousOrders), nameof(CanGoNextOrders))]
    public partial int OrdersTotalPages { get; set; } = 1;

    [ObservableProperty] public partial int OrdersTotalCount { get; set; }

    public bool CanGoPreviousProformas => ProformasPage > 1;
    public bool CanGoNextProformas => ProformasPage < ProformasTotalPages;
    public bool CanGoPreviousOrders => OrdersPage > 1;
    public bool CanGoNextOrders => OrdersPage < OrdersTotalPages;

    [RelayCommand]
    private Task PreviousProformasPageAsync()
    {
        if (!CanGoPreviousProformas)
            return Task.CompletedTask;
        ProformasPage--;
        return RunAsync(LoadSalesOrderFlowCoreAsync);
    }

    [RelayCommand]
    private Task NextProformasPageAsync()
    {
        if (!CanGoNextProformas)
            return Task.CompletedTask;
        ProformasPage++;
        return RunAsync(LoadSalesOrderFlowCoreAsync);
    }

    [RelayCommand]
    private Task PreviousOrdersPageAsync()
    {
        if (!CanGoPreviousOrders)
            return Task.CompletedTask;
        OrdersPage--;
        return RunAsync(LoadSalesOrderFlowCoreAsync);
    }

    [RelayCommand]
    private Task NextOrdersPageAsync()
    {
        if (!CanGoNextOrders)
            return Task.CompletedTask;
        OrdersPage++;
        return RunAsync(LoadSalesOrderFlowCoreAsync);
    }

    private async Task LoadSalesOrderFlowCoreAsync()
    {
        if (CanReadProformas)
        {
            var page = await _api.ListProformasAsync(ProformasPage, FlowPageSize);
            Proformas.Clear();
            foreach (var item in page.Items)
                Proformas.Add(item);
            ProformasTotalCount = page.TotalCount;
            ProformasTotalPages = Math.Max(1, (int)Math.Ceiling(page.TotalCount / (double)FlowPageSize));
        }
        if (CanReadOrders)
        {
            var page = await _api.ListOrdersAsync(OrdersPage, FlowPageSize);
            Orders.Clear();
            foreach (var item in page.Items)
                Orders.Add(item);
            OrdersTotalCount = page.TotalCount;
            OrdersTotalPages = Math.Max(1, (int)Math.Ceiling(page.TotalCount / (double)FlowPageSize));
        }
    }

    /// <summary>La página que aloja la vista decide cómo abrir el detalle (y cómo volver).</summary>
    internal Action<SaleResponse>? OpenSaleDetail { get; set; }

    public bool CanOpenSaleDetail => OpenSaleDetail is not null;

    [RelayCommand]
    private void ViewSale(SaleResponse? sale)
    {
        if (sale is not null)
            OpenSaleDetail?.Invoke(sale);
    }

    [RelayCommand]
    private async Task PreviousSalesPageAsync()
    {
        if (CanGoPrevious)
        {
            SalesPage--;
            await LoadSalesAsync();
        }
    }

    [RelayCommand]
    private async Task NextSalesPageAsync()
    {
        if (CanGoNext)
        {
            SalesPage++;
            await LoadSalesAsync();
        }
    }
}

public sealed record SalesDraftLine(
    ERP.Frontend.Modules.Inventory.ProductItem Product,
    decimal Quantity,
    decimal Discount,
    IReadOnlyList<string>? SerialNumbers = null,
    decimal? DisplayUnitPrice = null,
    decimal? RequestedUnitPrice = null,
    string? PriceListCode = null)
{
    public decimal UnitPrice => DisplayUnitPrice ?? Product.Price;
    public decimal TaxRate => Product.VatTreatment == "Standard" ? 15m : 0m;
    public decimal LineSubtotal => decimal.Round(Quantity * UnitPrice - Discount, 2);
    public decimal Tax => decimal.Round(LineSubtotal * TaxRate / 100m, 2);
    public decimal LineTotal => LineSubtotal + Tax;
    public string Details
    {
        get
        {
            var text = $"{Quantity:N2} × USD {UnitPrice:N2}, descuento USD {Discount:N2}, IVA {TaxRate:N0}% (USD {Tax:N2}), total USD {LineTotal:N2}";
            if (!string.IsNullOrWhiteSpace(PriceListCode))
            {
                text += $", lista {PriceListCode}";
            }

            if (RequestedUnitPrice.HasValue)
            {
                text += ", precio modificado";
            }

            return text;
        }
    }
}
