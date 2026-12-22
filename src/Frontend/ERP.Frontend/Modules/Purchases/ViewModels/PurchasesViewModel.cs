using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Ui.ViewModels;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Purchases.ViewModels;

public sealed partial class PurchasesViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private readonly PurchasesApi _purchases;
    private readonly InventoryApi _inventory;

    public PurchasesViewModel(PurchasesApi purchases, InventoryApi inventory, SessionState session)
    {
        _purchases = purchases;
        _inventory = inventory;
        CanRegister = session.Can("purchases.documents.register");
        CanRead = session.Can("purchases.documents.read");
        CanSelectWarehouse = session.Can("inventory.kardex.read");
        Corrections = new DocumentCorrectionViewModel(true, _purchases.CorrectAsync);
        _ = InitializeAsync();
    }

    public bool CanRegister { get; }
    public bool CanRead { get; }
    public bool CanSelectWarehouse { get; }
    public bool CanViewPurchases => CanRead || CanRegister;
    public DocumentCorrectionViewModel Corrections { get; }
    public ObservableCollection<SupplierItem> Suppliers { get; } = [];
    public ObservableCollection<ProductItem> Products { get; } = [];
    public ObservableCollection<WarehouseItem> Warehouses { get; } = [];
    public ObservableCollection<PurchaseDraftLine> Lines { get; } = [];
    public ObservableCollection<PurchaseItem> Purchases { get; } = [];

    [ObservableProperty] public partial SupplierItem? SelectedSupplier { get; set; }
    [ObservableProperty] public partial ProductItem? SelectedProduct { get; set; }
    [ObservableProperty] public partial WarehouseItem? SelectedWarehouse { get; set; }
    [ObservableProperty] public partial PurchaseDraftLine? SelectedLine { get; set; }
    [ObservableProperty] public partial string QuantityText { get; set; } = "1";
    [ObservableProperty] public partial string? LotCode { get; set; }
    [ObservableProperty] public partial DateTime? LotExpiration { get; set; }
    [ObservableProperty] public partial string? SerialNumbersText { get; set; }
    [ObservableProperty] public partial string UnitCostText { get; set; } = "0.00";
    [ObservableProperty] public partial bool IsCredit { get; set; }
    [ObservableProperty] public partial DateTime? DueDate { get; set; }
    [ObservableProperty] public partial bool IncludeFiscalDocument { get; set; }
    [ObservableProperty] public partial PurchaseFiscalForm FiscalForm { get; private set; } = new();
    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial string? SuccessMessage { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGoPrevious)), NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial int Page { get; set; } = 1;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial int TotalPages { get; set; } = 1;
    [ObservableProperty] public partial int TotalCount { get; set; }
    [ObservableProperty] public partial PurchaseItem? PendingConfirmation { get; set; }
    [ObservableProperty] public partial PurchaseItem? CompletingFiscalPurchase { get; private set; }
    [ObservableProperty] public partial PurchaseFiscalForm FiscalCorrectionForm { get; private set; } = new();

    /// <summary>Compra cuyo detalle de artículos se muestra bajo el historial.</summary>
    [ObservableProperty] public partial PurchaseItem? ViewingPurchase { get; set; }

    public decimal DraftTotal => Lines.Sum(line => line.LineCost);
    public bool IsEmpty => CanRead && TotalCount == 0 && !IsBusy;
    public bool CanGoPrevious => Page > 1;
    public bool CanGoNext => Page < TotalPages;

    private async Task InitializeAsync()
    {
        await RunAsync(async () =>
        {
            if (CanRegister)
            {
                var suppliersTask = _purchases.ListSuppliersAsync(1, 100, null, true);
                var productsTask = _inventory.ListProductsAsync(1, 100, null, "Product", true);
                await Task.WhenAll(suppliersTask, productsTask);
                Suppliers.Clear();
                foreach (var supplier in (await suppliersTask).Items) Suppliers.Add(supplier);
                Products.Clear();
                foreach (var product in (await productsTask).Items.Where(item => item.TracksInventory)) Products.Add(product);
                if (CanSelectWarehouse)
                {
                    var warehouses = await _inventory.ListWarehousesAsync();
                    Warehouses.Clear();
                    foreach (var warehouse in warehouses.Where(w => w.IsActive)) Warehouses.Add(warehouse);
                    SelectedWarehouse = Warehouses.FirstOrDefault(w => w.IsDefault);
                }
            }
        });
        if (CanRead) await LoadAsync();
    }

    [RelayCommand]
    private void AddLine()
    {
        SuccessMessage = null;
        if (SelectedProduct is null)
        {
            ErrorMessage = "Seleccione un artículo.";
            return;
        }
        if (!decimal.TryParse(QuantityText, out var quantity) || quantity <= 0 || decimal.Round(quantity, 4) != quantity)
        {
            ErrorMessage = "Ingrese una cantidad positiva con máximo 4 decimales.";
            return;
        }
        if (!decimal.TryParse(UnitCostText, out var unitCost) || unitCost < 0 || decimal.Round(unitCost, 4) != unitCost)
        {
            ErrorMessage = "Ingrese un costo unitario válido con máximo 4 decimales.";
            return;
        }
        var existing = Lines.FirstOrDefault(line => line.Product.Id == SelectedProduct.Id);
        if (existing is not null && !SelectedProduct.TracksLots)
        {
            ErrorMessage = "El artículo ya está agregado; cada artículo aparece una sola vez.";
            return;
        }

        PurchaseLotRequest[]? lots = null;
        if (SelectedProduct.TracksLots)
        {
            if (string.IsNullOrWhiteSpace(LotCode) || LotExpiration is not { } expiration)
            {
                ErrorMessage = "Indique el código y el vencimiento del lote.";
                return;
            }
            lots = [new PurchaseLotRequest(LotCode.Trim(), quantity, DateOnly.FromDateTime(expiration))];
        }
        var serials = SelectedProduct.TracksSerials
            ? SerialNumbersText?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? []
            : null;
        if (serials is not null && serials.Length != quantity)
        {
            ErrorMessage = "Ingrese un número de serie por unidad, con una serie por línea.";
            return;
        }

        if (existing is not null && lots is not null)
        {
            var existingLots = existing.Lots ?? [];
            if (existing.UnitCost != unitCost || existingLots.Any(lot =>
                    string.Equals(lot.LotCode, lots[0].LotCode, StringComparison.OrdinalIgnoreCase)))
            {
                ErrorMessage = "Use un código distinto por lote y el mismo costo unitario para los lotes del artículo en esta compra.";
                return;
            }
            Lines[Lines.IndexOf(existing)] = existing with
            {
                Quantity = existing.Quantity + quantity,
                Lots = [.. existingLots, .. lots],
            };
        }
        else
        {
            Lines.Add(new PurchaseDraftLine(SelectedProduct, quantity, unitCost, lots, serials));
        }
        LotCode = null;
        LotExpiration = null;
        SerialNumbersText = null;
        OnPropertyChanged(nameof(DraftTotal));
        ErrorMessage = null;
    }

    [RelayCommand]
    private void RemoveLine(PurchaseDraftLine line)
    {
        Lines.Remove(line);
        OnPropertyChanged(nameof(DraftTotal));
    }

    [RelayCommand]
    private async Task RegisterAsync()
    {
        if (IsBusy || !CanRegister) return;
        SuccessMessage = null;
        if (SelectedSupplier is null)
        {
            ErrorMessage = "Seleccione un proveedor activo.";
            return;
        }
        if (Lines.Count == 0)
        {
            ErrorMessage = "Agregue al menos un artículo.";
            return;
        }
        if (IsCredit && DueDate is null)
        {
            ErrorMessage = "Indique la fecha de vencimiento de la compra a crédito.";
            return;
        }

        var includeIncome = IncludeFiscalDocument && FiscalForm.IncomeWithholding.Include;
        var includeVat = IncludeFiscalDocument && FiscalForm.VatWithholding.Include;
        var incomeWithholding = includeIncome ? FiscalForm.IncomeWithholding.Read() : null;
        var vatWithholding = includeVat ? FiscalForm.VatWithholding.Read() : null;
        if ((includeIncome && incomeWithholding is null) || (includeVat && vatWithholding is null))
        {
            ErrorMessage = "Complete el comprobante de retención y agregue todos los conceptos antes de registrar la compra.";
            return;
        }

        var fiscalDocument = IncludeFiscalDocument ? FiscalForm.Read(incomeWithholding, vatWithholding) : null;
        var registrationDate = IncludeFiscalDocument && FiscalForm.RegistrationDate is { } registration
            ? DateOnly.FromDateTime(registration) : (DateOnly?)null;
        if (IncludeFiscalDocument && (fiscalDocument is null || registrationDate is null))
        {
            ErrorMessage = "Complete los datos fiscales y la fecha de registro. Ingrese cero en los importes que no apliquen.";
            return;
        }

        await RunAsync(async () =>
        {
            DateOnly? dueDate = IsCredit && DueDate is { } date ? DateOnly.FromDateTime(date) : null;
            var created = await _purchases.RegisterPurchaseAsync(new RegisterPurchaseRequest(SelectedSupplier.Id,
                registrationDate,
                Lines.Select(line => new PurchaseLineRequest(
                    line.Product.Id,
                    line.Quantity,
                    line.UnitCost,
                    line.Lots,
                    line.SerialNumbers)).ToArray(),
                dueDate,
                WarehouseId: SelectedWarehouse?.Id,
                FiscalDocument: fiscalDocument));
            SuccessMessage = $"Borrador {created.Number} registrado por USD {created.TotalCost:0.00}.";
            if (!CanRead) Purchases.Insert(0, created);
            Search = null;
            Page = 1;
            Lines.Clear();
            SelectedSupplier = null;
            IsCredit = false;
            DueDate = null;
            IncludeFiscalDocument = false;
            FiscalForm = new PurchaseFiscalForm();
            OnPropertyChanged(nameof(DraftTotal));
        });
        if (ErrorMessage is null && CanRead) await LoadAsync();
    }

    [RelayCommand]
    private void AskConfirmation(PurchaseItem? purchase)
    {
        if (CanRegister && !IsBusy && purchase is { IsDraft: true } && Purchases.Contains(purchase))
            PendingConfirmation = purchase;
    }

    [RelayCommand]
    private void CancelConfirmation() => PendingConfirmation = null;

    [RelayCommand]
    private Task ConfirmAsync()
    {
        if (!CanRegister || IsBusy || PendingConfirmation is not { } purchase)
            return Task.CompletedTask;

        PendingConfirmation = null;
        SuccessMessage = null;
        return RunAsync(async () =>
        {
            var confirmed = await _purchases.ConfirmPurchaseAsync(purchase.Id);
            var index = Purchases.IndexOf(purchase);
            if (index >= 0) Purchases[index] = confirmed;
            if (ViewingPurchase?.Id == confirmed.Id) ViewingPurchase = confirmed;
            SuccessMessage = $"Recepción {confirmed.Number} confirmada por USD {confirmed.TotalCost:0.00}.";
        });
    }

    [RelayCommand]
    private void OpenCorrection(PurchaseItem? purchase)
    {
        if (CanRegister && purchase is { Status: "Confirmed" })
        {
            Corrections.Open(purchase.Id, purchase.Number, purchase.PurchaseDate,
                purchase.Lines.Select(l => new CorrectionLineInput(l.Id, l.Name, l.Quantity,
                    Products.FirstOrDefault(p => p.Id == l.ProductId)?.TrackingMode ?? "None")).ToList());
        }
    }

    [RelayCommand]
    private void OpenFiscalCorrection(PurchaseItem? purchase)
    {
        if (!CanRegister || IsBusy || purchase is not { NeedsFiscalDocument: true }) return;
        CompletingFiscalPurchase = purchase;
        FiscalCorrectionForm = new PurchaseFiscalForm();
        FiscalCorrectionForm.SetDefaultDate(purchase.PurchaseDate);
        ErrorMessage = null;
        SuccessMessage = null;
    }

    [RelayCommand]
    private void CancelFiscalCorrection()
    {
        CompletingFiscalPurchase = null;
        FiscalCorrectionForm = new PurchaseFiscalForm();
        ErrorMessage = null;
    }

    [RelayCommand]
    private async Task CompleteFiscalDocumentAsync()
    {
        if (IsBusy || !CanRegister || CompletingFiscalPurchase is not { } purchase) return;

        var form = FiscalCorrectionForm;
        var includeIncome = form.IncomeWithholding.Include;
        var includeVat = form.VatWithholding.Include;
        var incomeWithholding = includeIncome ? form.IncomeWithholding.Read() : null;
        var vatWithholding = includeVat ? form.VatWithholding.Read() : null;
        if ((includeIncome && incomeWithholding is null) || (includeVat && vatWithholding is null))
        {
            ErrorMessage = "Complete cada retención y agregue sus conceptos antes de guardar.";
            return;
        }

        var fiscalDocument = form.Read(incomeWithholding, vatWithholding);
        if (fiscalDocument is null)
        {
            ErrorMessage = "Complete los datos del comprobante fiscal. Ingrese cero en los importes que no apliquen.";
            return;
        }

        SuccessMessage = null;
        await RunAsync(async () =>
        {
            var updated = await _purchases.CompleteFiscalDocumentAsync(purchase.Id, fiscalDocument);
            var index = Purchases.IndexOf(purchase);
            if (index >= 0) Purchases[index] = updated;
            if (ViewingPurchase?.Id == purchase.Id) ViewingPurchase = updated;
            CompletingFiscalPurchase = null;
            FiscalCorrectionForm = new PurchaseFiscalForm();
            SuccessMessage = $"Datos fiscales agregados a la compra {updated.Number}.";
        });
    }

    [RelayCommand]
    private Task LoadAsync()
    {
        if (IsBusy || !CanRead) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var result = await _purchases.ListPurchasesAsync(Page, PageSize, Search, null);
            ViewingPurchase = null;
            Purchases.Clear();
            foreach (var purchase in result.Items) Purchases.Add(purchase);
            TotalCount = result.TotalCount;
            TotalPages = result.TotalPages;
            OnPropertyChanged(nameof(IsEmpty));
        });
    }

    [RelayCommand] private Task SearchNowAsync() => GoToPageAsync(1);
    [RelayCommand] private Task ClearSearchAsync() { Search = null; return GoToPageAsync(1); }

    [RelayCommand]
    private void ViewPurchase(PurchaseItem? purchase) =>
        ViewingPurchase = purchase is null || ViewingPurchase?.Id == purchase.Id ? null : purchase;
    [RelayCommand] private Task PreviousPageAsync() => CanGoPrevious ? GoToPageAsync(Page - 1) : Task.CompletedTask;
    [RelayCommand] private Task NextPageAsync() => CanGoNext ? GoToPageAsync(Page + 1) : Task.CompletedTask;

    private Task GoToPageAsync(int page)
    {
        if (IsBusy || !CanRead) return Task.CompletedTask;
        Page = page;
        return LoadAsync();
    }
}

public sealed record PurchaseDraftLine(ProductItem Product, decimal Quantity, decimal UnitCost,
    IReadOnlyList<PurchaseLotRequest>? Lots = null, IReadOnlyList<string>? SerialNumbers = null)
{
    public string LotSummary => string.Join(", ", (Lots ?? []).Select(lot => $"{lot.LotCode} × {lot.Quantity:0.####}"));

    public decimal LineCost => decimal.Round(Quantity * UnitCost, 2, MidpointRounding.AwayFromZero);
}
