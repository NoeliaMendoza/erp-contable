using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Inventory.ViewModels;

/// <summary>Bodegas de la empresa: listado con búsqueda, alta, cambio de nombre y activar o desactivar.</summary>
public sealed partial class WarehousesViewModel : ViewModelBase
{
    private readonly InventoryApi _api;
    private readonly List<WarehouseItem> _all = [];

    public WarehousesViewModel(InventoryApi api, SessionState session, InventoryLiveRefresh? live = null)
    {
        _api = api;
        Live = live ?? new();
        CanWrite = session.Can("inventory.warehouses.manage");
        _ = LoadCommand.ExecuteAsync(null);
    }

    /// <summary>Recarga el listado cuando el servidor avisa por WebSocket que cambió el inventario.</summary>
    public InventoryLiveRefresh Live { get; }

    /// <summary>Solo UX: la API rechaza la escritura si no hay permiso.</summary>
    public bool CanWrite { get; }

    public ObservableCollection<WarehouseItem> Warehouses { get; } = [];

    public ClientPager<WarehouseItem> WarehousesPage => _page ??= new(Warehouses, 15);
    private ClientPager<WarehouseItem>? _page;

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial bool IncludeInactive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle), nameof(IsEditing), nameof(CanEditCode))]
    public partial WarehouseItem? Editing { get; set; }

    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? CodeError { get; set; }

    [ObservableProperty]
    public partial string? NameError { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    [ObservableProperty]
    public partial WarehouseItem? PendingToggle { get; set; }

    public bool IsEditing => Editing is not null;

    /// <summary>El código identifica la bodega en documentos y no se cambia después de crearla.</summary>
    public bool CanEditCode => Editing is null;

    public string FormTitle => Editing is null ? "Nueva bodega" : $"Editar {Editing.Code}";

    public bool IsEmpty => !IsBusy && Warehouses.Count == 0;

    public string CountLabel => $"{Warehouses.Count} bodega(s), {Warehouses.Count(w => w.IsActive)} activa(s)";

    partial void OnSearchChanged(string? value) => Filter();

    partial void OnIncludeInactiveChanged(bool value) => Filter();

    [RelayCommand]
    private Task LoadAsync() => RunAsync(() => RefreshLiveAsync(CancellationToken.None));

    internal async Task RefreshLiveAsync(CancellationToken ct)
    {
        var warehouses = await _api.ListWarehousesAsync(ct);
        ct.ThrowIfCancellationRequested();
        _all.Clear();
        _all.AddRange(warehouses);
        Filter();
    }

    private void Filter()
    {
        var text = Search?.Trim();
        var rows = _all
            .Where(w => IncludeInactive || w.IsActive)
            .Where(w => string.IsNullOrEmpty(text)
                || w.Code.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                || w.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(w => w.IsDefault)
            .ThenBy(w => w.Code, StringComparer.Ordinal);
        Warehouses.Clear();
        foreach (var warehouse in rows)
        {
            Warehouses.Add(warehouse);
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CountLabel));
    }

    [RelayCommand]
    private void ClearSearch() => Search = null;

    [RelayCommand]
    private void Edit(WarehouseItem warehouse)
    {
        Editing = warehouse;
        Code = warehouse.Code;
        Name = warehouse.Name;
        ClearMessages();
    }

    [RelayCommand]
    private void NewWarehouse()
    {
        Editing = null;
        Code = string.Empty;
        Name = string.Empty;
        ClearMessages();
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy)
        {
            return;
        }

        ClearMessages();
        if (Editing is null && string.IsNullOrWhiteSpace(Code))
        {
            CodeError = "Ingrese el código de la bodega.";
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            NameError = "Ingrese el nombre de la bodega.";
        }

        if (CodeError is not null || NameError is not null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            try
            {
                var saved = Editing is null
                    ? await _api.CreateWarehouseAsync(new CreateWarehouse(Code.Trim(), Name.Trim()))
                    : await _api.RenameWarehouseAsync(Editing.Id, new RenameWarehouse(Name.Trim()));
                NewWarehouse();
                SuccessMessage = $"Bodega {saved.Code} guardada.";
            }
            catch (ApiException ex) when (ex.Problem?.Errors is { Count: > 0 } errors)
            {
                CodeError = FieldError.For(errors, "Code");
                NameError = FieldError.For(errors, "Name");
                throw;
            }
        });

        if (ErrorMessage is null)
        {
            await LoadAsync();
        }
    }

    /// <summary>Primer clic: pide confirmación. La confirmación ejecuta el cambio.</summary>
    [RelayCommand]
    private void AskToggle(WarehouseItem warehouse)
    {
        if (warehouse.CanToggle)
        {
            PendingToggle = warehouse;
        }
    }

    [RelayCommand]
    private void CancelToggle() => PendingToggle = null;

    [RelayCommand]
    private async Task ConfirmToggleAsync()
    {
        if (IsBusy || PendingToggle is not { } warehouse)
        {
            return;
        }

        PendingToggle = null;
        ClearMessages();
        await RunAsync(async () =>
        {
            var updated = await _api.SetWarehouseStatusAsync(warehouse.Id, !warehouse.IsActive);
            SuccessMessage = $"Bodega {updated.Code} {(updated.IsActive ? "activada" : "desactivada")}.";
        });
        if (ErrorMessage is null)
        {
            await LoadAsync();
        }
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(IsEmpty)));
        }
    }

    private void ClearMessages()
    {
        ErrorMessage = null;
        SuccessMessage = null;
        CodeError = null;
        NameError = null;
    }
}
