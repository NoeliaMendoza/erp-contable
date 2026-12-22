using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Inventory.ViewModels;

public sealed partial class ProductionViewModel : ViewModelBase
{
    private readonly ProductionApi _api;
    private Guid? _pendingCreateId;
    private Guid? _pendingCompleteId;
    private Guid? _pendingCancelId;
    public ProductionViewModel(ProductionApi api, SessionState session)
    {
        _api = api;
        CanWrite = session.Can("inventory.production.write");
        CanComplete = session.Can("inventory.production.complete");
        CanCancel = session.Can("inventory.production.cancel");
        OrderDate = DateTime.Today;
        _ = LoadCommand.ExecuteAsync(null);
    }
    public bool CanWrite { get; }
    public bool CanComplete { get; }
    public bool CanCancel { get; }
    public ObservableCollection<ProductionOrderSummary> Orders { get; } = [];
    public ObservableCollection<ProductionOption> Products { get; } = [];
    public ObservableCollection<ProductionRecipeOption> Recipes { get; } = [];
    public ObservableCollection<ProductionWarehouse> Warehouses { get; } = [];
    public ObservableCollection<ProductionMaterialInput> Materials { get; } = [];
    [ObservableProperty] public partial ProductionOrderSummary? SelectedOrder { get; set; }
    [ObservableProperty] public partial ProductionOption? SelectedProduct { get; set; }
    [ObservableProperty] public partial ProductionRecipeOption? SelectedRecipe { get; set; }
    [ObservableProperty] public partial ProductionWarehouse? SelectedWarehouse { get; set; }
    [ObservableProperty] public partial decimal Quantity { get; set; } = 1;
    [ObservableProperty] public partial decimal ActualQuantity { get; set; } = 1;
    [ObservableProperty] public partial decimal OverheadCost { get; set; }
    [ObservableProperty] public partial string? CancellationReason { get; set; }
    [ObservableProperty] public partial DateTime? OrderDate { get; set; }
    [ObservableProperty] public partial ProductionOrder? Detail { get; private set; }
    [ObservableProperty] public partial bool ConfirmCreate { get; set; }
    [ObservableProperty] public partial bool ConfirmComplete { get; set; }
    [ObservableProperty] public partial bool ConfirmCancel { get; set; }
    [ObservableProperty] public partial string? SuccessMessage { get; set; }
    public bool IsEmpty => Orders.Count == 0 && !IsBusy;
    public bool CanCompleteSelected => CanComplete && Detail?.Order.Status == "Draft";
    public bool CanCancelSelected => CanCancel && Detail is not null && Detail.Order.Status != "Cancelled";
    partial void OnDetailChanged(ProductionOrder? value)
    {
        OnPropertyChanged(nameof(CanCompleteSelected));
        OnPropertyChanged(nameof(CanCancelSelected));
    }

    [RelayCommand]
    private Task LoadAsync()
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            var optionsTask = _api.OptionsAsync();
            var ordersTask = _api.OrdersAsync();
            var recipesTask = _api.RecipesAsync();
            await Task.WhenAll(optionsTask, ordersTask, recipesTask);
            Products.Clear(); foreach (var product in (await optionsTask).Products) Products.Add(product);
            Warehouses.Clear(); foreach (var warehouse in (await optionsTask).Warehouses) Warehouses.Add(warehouse);
            SelectedWarehouse ??= Warehouses.FirstOrDefault(w => w.IsDefault) ?? Warehouses.FirstOrDefault();
            Orders.Clear(); foreach (var order in (await ordersTask).Items) Orders.Add(order);
            Recipes.Clear(); foreach (var recipe in (await recipesTask).Items) Recipes.Add(recipe);
            OnPropertyChanged(nameof(IsEmpty));
        });
    }

    partial void OnSelectedOrderChanged(ProductionOrderSummary? value) => _ = SelectOrderAsync(value);
    private async Task SelectOrderAsync(ProductionOrderSummary? value)
    {
        Detail = null; Materials.Clear();
        if (value is null || IsBusy)
        {
            return;
        }
        await RunAsync(async () =>
        {
            Detail = await _api.OrderAsync(value.Id);
            foreach (var material in Detail.Materials)
            {
                Materials.Add(new(material.ProductId, material.Name, material.Unit, material.ExpectedQuantity,
                    material.Available, material.Missing, material.ExpectedCost));
            }
        });
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (!CanWrite || !ConfirmCreate || IsBusy || SelectedRecipe is null || SelectedWarehouse is null || Quantity <= 0)
        {
            return;
        }
        ConfirmCreate = false;
        await RunAsync(async () =>
        {
            _pendingCreateId ??= Guid.NewGuid();
            var order = await _api.CreateAsync(new(_pendingCreateId.Value, SelectedRecipe.Id, SelectedWarehouse.Id,
                DateOnly.FromDateTime(OrderDate ?? DateTime.Today), Quantity));
            _pendingCreateId = null;
            SelectedOrder = order.Order;
            SuccessMessage = $"Orden {order.Order.Id:D} creada como borrador.";
        });
        if (ErrorMessage is null)
        {
            await LoadCommand.ExecuteAsync(null);
            await SelectOrderAsync(SelectedOrder);
        }
    }

    [RelayCommand]
    private async Task CompleteAsync()
    {
        if (!CanComplete || !ConfirmComplete || IsBusy || Detail is null || ActualQuantity <= 0)
        {
            return;
        }
        ConfirmComplete = false;
        await RunAsync(async () =>
        {
            if (Materials.All(m => m.Quantity <= 0))
            {
                ErrorMessage = "Registre al menos un consumo real positivo.";
                return;
            }
            _pendingCompleteId ??= Guid.NewGuid();
            Detail = await _api.CompleteAsync(Detail.Order.Id, new(_pendingCompleteId.Value, DateOnly.FromDateTime(OrderDate ?? DateTime.Today),
                ActualQuantity, OverheadCost, Materials.Select(m => new ProductionComponentRequest(m.ProductId, m.Quantity)).ToArray()));
            _pendingCompleteId = null;
            SuccessMessage = "Producción confirmada; se generaron movimientos y asiento.";
        });
        if (ErrorMessage is null)
        {
            await LoadCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private async Task CancelAsync()
    {
        if (!CanCancel || !ConfirmCancel || IsBusy || Detail is null || string.IsNullOrWhiteSpace(CancellationReason))
        {
            return;
        }
        ConfirmCancel = false;
        await RunAsync(async () =>
        {
            _pendingCancelId ??= Guid.NewGuid();
            Detail = await _api.CancelAsync(Detail.Order.Id, new(_pendingCancelId.Value, DateOnly.FromDateTime(OrderDate ?? DateTime.Today), CancellationReason.Trim()));
            _pendingCancelId = null;
            SuccessMessage = "Orden cancelada con trazabilidad de reversos.";
        });
        if (ErrorMessage is null)
        {
            await LoadCommand.ExecuteAsync(null);
        }
    }
}

public sealed partial class ProductionMaterialInput(Guid productId, string name, string unit, decimal expectedQuantity,
    decimal? available, decimal? missing, decimal expectedCost) : ObservableObject
{
    public Guid ProductId { get; } = productId;
    public string Name { get; } = name;
    public string Unit { get; } = unit;
    public decimal ExpectedQuantity { get; } = expectedQuantity;
    public decimal? Available { get; } = available;
    public decimal? Missing { get; } = missing;
    public decimal ExpectedCost { get; } = expectedCost;
    [ObservableProperty] public partial decimal Quantity { get; set; }
}
