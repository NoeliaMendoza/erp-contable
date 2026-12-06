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

    public SalesViewModel(SalesApi api, InventoryApi inventory, SessionState session)
    {
        _api = api;
        _inventory = inventory;
        CanConfirm = session.Can("sales.invoices.issue");
        CanRead = session.Can("sales.invoices.read");
        CanReadReceivables = session.Can("sales.receivables.read");
        CanReadTraceability = session.Can("inventory.kardex.read");
        Corrections = new DocumentCorrectionViewModel(false, _api.CorrectAsync);
        _ = InitializeAsync();
    }

    public bool CanConfirm { get; }
    public bool CanRead { get; }
    public bool CanReadReceivables { get; }
    public bool CanReadTraceability { get; }
    public bool CanConsultStock => CanReadTraceability && SelectedProduct is { } product && (product.TracksLots || product.TracksSerials);
    public DocumentCorrectionViewModel Corrections { get; }
    public ObservableCollection<ProductItem> Products { get; } = [];
    public ObservableCollection<CustomerItem> Customers { get; } = [];
    public ObservableCollection<WarehouseItem> Warehouses { get; } = [];
    public ObservableCollection<SaleResponse> Sales { get; } = [];
    public ObservableCollection<SalesDraftLine> DraftLines { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConsultStock))]
    public partial ProductItem? SelectedProduct { get; set; }

    [ObservableProperty] public partial CustomerItem? SelectedCustomer { get; set; }

    [ObservableProperty] public partial WarehouseItem? SelectedWarehouse { get; set; }

    [ObservableProperty]
    public partial string QuantityText { get; set; } = "1";

    [ObservableProperty]
    public partial string? SerialNumbersText { get; set; }

    [ObservableProperty]
    public partial string? StockAvailability { get; set; }

    partial void OnSelectedProductChanged(ProductItem? value)
    {
        StockAvailability = null;
        SerialNumbersText = null;
    }

    partial void OnSelectedWarehouseChanged(WarehouseItem? value) => StockAvailability = null;

    partial void OnQuantityTextChanged(string value) => StockAvailability = null;

    [ObservableProperty] public partial string DiscountText { get; set; } = "0";
    [ObservableProperty] public partial bool IsCredit { get; set; }
    [ObservableProperty] public partial bool IncludeFiscalDocument { get; set; }
    [ObservableProperty] public partial SaleFiscalForm FiscalForm { get; private set; } = new();
    [ObservableProperty] public partial string DueDateText { get; set; } = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    [ObservableProperty] public partial CustomerStatement? Statement { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial string? SelectedStatus { get; set; }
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

    public string SalesPageLabel => $"Página {SalesPage} de {Math.Max(SalesTotalPages, 1)}";
    public bool CanGoPrevious => !IsBusy && SalesPage > 1;
    public bool CanGoNext => !IsBusy && SalesPage < Math.Max(SalesTotalPages, 1);
    public decimal DraftTotal => DraftLines.Sum(line => line.LineTotal);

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
        DraftLines.Add(new SalesDraftLine(SelectedProduct, quantity, discount, ReadSerials(SelectedProduct)));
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

    [RelayCommand]
    private Task ConsultStockAsync() => RunAsync(async () =>
    {
        if (!CanConsultStock || SelectedProduct is not { } product || SelectedWarehouse is not { } warehouse)
            return;

        var enteredQuantity = QuantityText;
        string message;
        if (product.TracksSerials)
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
                : $"Propuesta: {string.Join(", ", proposal.Allocations.Select(lot => $"{lot.LotCode} × {lot.AllocatedQuantity:0.####} · vence {lot.ExpirationDate:dd/MM/yyyy}"))}";
            if (proposal.AllocatedQuantity > 0m && proposal.AllocatedQuantity < quantity)
                message += $" · Solo hay {proposal.AllocatedQuantity:0.####} disponibles.";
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
            lines.Add(new SalesDraftLine(SelectedProduct, currentQuantity, currentDiscount, ReadSerials(SelectedProduct)));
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
    private Task LoadStatementAsync() => RunAsync(async () =>
    {
        if (SelectedCustomer is null) { ErrorMessage = "Seleccione un cliente para consultar su cartera."; return; }
        Statement = await _api.GetCustomerStatementAsync(SelectedCustomer.Id);
    });

    private async Task LoadSalesCoreAsync()
    {
        var result = await _api.ListSalesAsync(SalesPage, 20, SearchText,
            customerId: SelectedCustomer?.Id, status: SelectedStatus == "Todos" ? null : SelectedStatus);
        Sales.Clear();
        foreach (var sale in result.Items)
        {
            Sales.Add(sale);
        }
        SalesTotalPages = Math.Max(1, (int)Math.Ceiling(result.TotalCount / (double)result.PageSize));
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

public sealed record SalesDraftLine(ERP.Frontend.Modules.Inventory.ProductItem Product, decimal Quantity, decimal Discount,
    IReadOnlyList<string>? SerialNumbers = null)
{
    public decimal TaxRate => Product.VatTreatment == "Standard" ? 15m : 0m;
    public decimal LineSubtotal => decimal.Round(Quantity * Product.Price - Discount, 2);
    public decimal Tax => decimal.Round(LineSubtotal * TaxRate / 100m, 2);
    public decimal LineTotal => LineSubtotal + Tax;
    public string Details => $"{Quantity:N2} × USD {Product.Price:N2} · descuento USD {Discount:N2} · IVA {TaxRate:N0}% (USD {Tax:N2}) · total USD {LineTotal:N2}";
}
