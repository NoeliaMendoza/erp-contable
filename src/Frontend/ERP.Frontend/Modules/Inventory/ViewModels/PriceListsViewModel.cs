using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Inventory.ViewModels;

public sealed record PriceTierDraft(Guid ProductId, string Sku, string Name, string UnitCode, decimal MinQuantity, decimal UnitPrice)
{
    public string Display => $"{Sku} — {Name} · desde {MinQuantity:0.####} {UnitCode}: USD {UnitPrice:0.00##}";
}

/// <summary>Administración de listas de precios con vigencia y escalas por cantidad (INV-07).</summary>
public sealed partial class PriceListsViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private readonly InventoryApi _api;
    private int _loadVersion;
    private string? _appliedSearch;

    public PriceListsViewModel(InventoryApi api, SessionState session, InventoryLiveRefresh? live = null)
    {
        _api = api;
        Live = live ?? new();
        CanWrite = session.Can("inventory.pricelists.write");
        CanReadProducts = session.Can("inventory.products.read");
        _ = InitializeAsync();
    }

    public bool CanWrite { get; }
    public InventoryLiveRefresh Live { get; }

    public bool CanReadProducts { get; }

    public ObservableCollection<PriceListRecord> PriceLists { get; } = [];

    public ObservableCollection<ProductItem> Products { get; } = [];

    public ObservableCollection<PriceTierDraft> FormTiers { get; } = [];

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial bool IncludeInactive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial int Page { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyPropertyChangedFor(nameof(HasPagination))]
    public partial int TotalPages { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial int TotalCount { get; set; }

    public bool CanGoPrevious => Page > 1;

    public bool CanGoNext => Page < Math.Max(TotalPages, 1);

    public bool IsEmpty => TotalCount == 0 && !IsBusy && ErrorMessage is null;
    public bool HasPagination => TotalPages > 1;
    public bool HasFeedback => IsBusy || ErrorMessage is not null || SuccessMessage is not null;
    public bool IsCatalogVisible => !IsEditorOpen && !IsSimulationOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCatalogVisible))]
    public partial bool IsEditorOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCatalogVisible))]
    public partial bool IsSimulationOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle))]
    public partial PriceListRecord? Editing { get; set; }

    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Description { get; set; }

    [ObservableProperty]
    public partial string? ValidFromText { get; set; }

    [ObservableProperty]
    public partial string? ValidToText { get; set; }

    [ObservableProperty]
    public partial ProductItem? SelectedTierProduct { get; set; }

    [ObservableProperty]
    public partial string TierMinQuantityText { get; set; } = "1";

    [ObservableProperty]
    public partial string TierUnitPriceText { get; set; } = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedback))]
    public partial string? SuccessMessage { get; set; }

    [ObservableProperty]
    public partial PriceListRecord? PendingToggle { get; set; }

    // ── Consulta rápida de precio sugerido ──
    [ObservableProperty]
    public partial PriceListRecord? SimPriceList { get; set; }

    [ObservableProperty]
    public partial ProductItem? SimProduct { get; set; }

    [ObservableProperty]
    public partial string SimQuantityText { get; set; } = "1";

    [ObservableProperty]
    public partial string? SimDateText { get; set; }

    [ObservableProperty]
    public partial string? SimResultLabel { get; set; }

    public string FormTitle => Editing is null ? "Nueva lista de precios" : $"Editar {Editing.Code}";

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(ErrorMessage))
        {
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(HasFeedback));
        }
    }

    partial void OnIncludeInactiveChanged(bool value) => _ = SearchNowAsync();

    private async Task InitializeAsync()
    {
        if (CanReadProducts)
        {
            await RunAsync(async () =>
            {
                var prodPage = await _api.ListProductsAsync(1, 100, null, null, isActive: true);
                Products.Clear();
                foreach (var p in prodPage.Items)
                {
                    Products.Add(p);
                }
            });
        }

        await LoadAsync();
    }

    [RelayCommand]
    private Task LoadAsync()
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        _appliedSearch = Search;
        return RunAsync(() => RefreshLiveAsync(CancellationToken.None));
    }

    internal async Task RefreshLiveAsync(CancellationToken ct)
    {
        var version = ++_loadVersion;
        var page = Page;
        var search = _appliedSearch;
        bool? active = IncludeInactive ? null : true;
        var result = await _api.ListPriceListsAsync(page, PageSize, search, active, ct);
        var validPage = Math.Clamp(page, 1, Math.Max(result.TotalPages, 1));
        if (page != validPage)
            result = await _api.ListPriceListsAsync(validPage, PageSize, search, active, ct);

        ct.ThrowIfCancellationRequested();
        if (version != _loadVersion || page != Page)
            return;

        var simulationId = SimPriceList?.Id;
        PriceLists.Clear();
        foreach (var list in result.Items)
            PriceLists.Add(list);
        SimPriceList = PriceLists.FirstOrDefault(list => list.Id == simulationId);
        Page = validPage;
        TotalCount = result.TotalCount;
        TotalPages = Math.Max(result.TotalPages, 1);
    }

    [RelayCommand]
    private Task SearchNowAsync()
    {
        Page = 1;
        return LoadAsync();
    }

    [RelayCommand]
    private Task ClearSearchAsync()
    {
        Search = null;
        return SearchNowAsync();
    }

    [RelayCommand]
    private Task NextPageAsync()
    {
        if (Page >= TotalPages)
        {
            return Task.CompletedTask;
        }

        Page++;
        return LoadAsync();
    }

    [RelayCommand]
    private Task PreviousPageAsync()
    {
        if (Page <= 1)
        {
            return Task.CompletedTask;
        }

        Page--;
        return LoadAsync();
    }

    [RelayCommand]
    private void AddTier()
    {
        ErrorMessage = null;
        if (SelectedTierProduct is not { } product)
        {
            ErrorMessage = "Seleccione un artículo para la escala.";
            return;
        }

        if (!PriceParser.TryParse(TierMinQuantityText, out var minQty) || minQty <= 0m || decimal.Round(minQty, 4) != minQty)
        {
            ErrorMessage = "Ingrese una cantidad mínima mayor que cero con hasta 4 decimales.";
            return;
        }

        if (!PriceParser.TryParse(TierUnitPriceText, out var unitPrice) || unitPrice < 0m || decimal.Round(unitPrice, 4) != unitPrice)
        {
            ErrorMessage = "Ingrese un precio unitario válido no negativo con hasta 4 decimales.";
            return;
        }

        if (FormTiers.Any(t => t.ProductId == product.Id && t.MinQuantity == minQty))
        {
            ErrorMessage = $"Ya existe una escala desde {minQty:0.####} para {product.Sku}.";
            return;
        }

        FormTiers.Add(new PriceTierDraft(product.Id, product.Sku, product.Name, product.UnitCode, minQty, unitPrice));
        TierMinQuantityText = "1";
        TierUnitPriceText = "0";
    }

    [RelayCommand]
    private void RemoveTier(PriceTierDraft? tier)
    {
        if (tier is not null)
        {
            FormTiers.Remove(tier);
        }
    }

    [RelayCommand]
    private void Edit(PriceListRecord list)
    {
        Editing = list;
        Code = list.Code;
        Name = list.Name;
        Description = list.Description;
        ValidFromText = list.ValidFrom?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        ValidToText = list.ValidTo?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        FormTiers.Clear();
        foreach (var item in list.Items)
        {
            FormTiers.Add(new PriceTierDraft(item.ProductId, item.ProductSku, item.ProductName, item.UnitCode, item.MinQuantity, item.UnitPrice));
        }

        ErrorMessage = null;
        SuccessMessage = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void NewPriceList()
    {
        ResetEditor();
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        ResetEditor();
        IsEditorOpen = false;
    }

    [RelayCommand]
    private void OpenSimulation()
    {
        ErrorMessage = null;
        SuccessMessage = null;
        IsSimulationOpen = true;
    }

    [RelayCommand]
    private void CloseSimulation()
    {
        ErrorMessage = null;
        IsSimulationOpen = false;
    }

    private void ResetEditor()
    {
        Editing = null;
        Code = string.Empty;
        Name = string.Empty;
        Description = null;
        ValidFromText = null;
        ValidToText = null;
        FormTiers.Clear();
        SelectedTierProduct = null;
        TierMinQuantityText = "1";
        TierUnitPriceText = "0";
        ErrorMessage = null;
        SuccessMessage = null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy)
        {
            return;
        }

        ErrorMessage = null;
        SuccessMessage = null;
        if (string.IsNullOrWhiteSpace(Code) || string.IsNullOrWhiteSpace(Name))
        {
            ErrorMessage = "Ingrese el código y el nombre de la lista de precios.";
            return;
        }

        if (!TryParseOptionalDate(ValidFromText, out var validFrom) || !TryParseOptionalDate(ValidToText, out var validTo))
        {
            ErrorMessage = "Las fechas de vigencia deben usar formato AAAA-MM-DD o quedar vacías.";
            return;
        }

        if (validFrom.HasValue && validTo.HasValue && validTo < validFrom)
        {
            ErrorMessage = "La fecha de fin de vigencia no puede ser anterior a la fecha de inicio.";
            return;
        }

        var request = new SavePriceList(
            Code,
            Name,
            string.IsNullOrWhiteSpace(Description) ? null : Description,
            validFrom,
            validTo,
            FormTiers.Select(t => new SavePriceListTier(t.ProductId, t.MinQuantity, t.UnitPrice)).ToList());

        await RunAsync(async () =>
        {
            var saved = Editing is null
                ? await _api.CreatePriceListAsync(request)
                : await _api.UpdatePriceListAsync(Editing.Id, request);
            ResetEditor();
            IsEditorOpen = false;
            SuccessMessage = $"Lista de precios {saved.Code} guardada.";
        });

        if (ErrorMessage is null)
        {
            await LoadAsync();
        }
    }

    [RelayCommand]
    private void AskToggle(PriceListRecord list) => PendingToggle = list;

    [RelayCommand]
    private void CancelToggle() => PendingToggle = null;

    [RelayCommand]
    private async Task ConfirmToggleAsync()
    {
        if (IsBusy || PendingToggle is not { } list)
        {
            return;
        }

        PendingToggle = null;
        ErrorMessage = null;
        SuccessMessage = null;
        await RunAsync(async () =>
        {
            var updated = await _api.SetPriceListStatusAsync(list.Id, !list.IsActive);
            SuccessMessage = $"Lista {updated.Code} {(updated.IsActive ? "activada" : "desactivada")}.";
        });
        await LoadAsync();
    }

    [RelayCommand]
    private Task SimulateSuggestedPriceAsync() => RunAsync(async () =>
    {
        SimResultLabel = null;
        if (SimProduct is null)
        {
            ErrorMessage = "Seleccione un artículo para consultar su precio sugerido.";
            return;
        }

        if (!PriceParser.TryParse(SimQuantityText, out var qty) || qty <= 0m)
        {
            ErrorMessage = "Ingrese una cantidad mayor que cero.";
            return;
        }

        if (!TryParseOptionalDate(SimDateText, out var date))
        {
            ErrorMessage = "La fecha de consulta debe usar formato AAAA-MM-DD o quedar vacía.";
            return;
        }

        var result = await _api.GetSuggestedPriceAsync(SimProduct.Id, qty, SimPriceList?.Id, date);
        SimResultLabel = result.AppliedPriceListCode is { } code
            ? $"Precio sugerido: USD {result.SuggestedUnitPrice:0.00##} · Lista {code} (escala desde {result.AppliedMinQuantity:0.####})"
            : $"Precio sugerido: USD {result.SuggestedUnitPrice:0.00##} · Precio base de ficha (USD {result.BaseProductPrice:0.00##})";
    });

    private static bool TryParseOptionalDate(string? raw, out DateOnly? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            parsed = value;
            return true;
        }

        return false;
    }
}
