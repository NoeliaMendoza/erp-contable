using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ERP.Frontend.Modules.Inventory.ViewModels;

public sealed record KitComponentDraft(Guid ProductId, string Sku, string Name, string UnitCode, decimal Quantity)
{
    public string Display => $"{Quantity:0.####} {UnitCode} × {Sku} — {Name}";
}

public sealed record VariantAxisDraft(string Name, IReadOnlyList<string> Values)
{
    public string Display => $"{Name}: {string.Join(", ", Values)}";
}

public sealed partial class VariantPreviewRow(
    IReadOnlyList<VariantAttributeItem> attributes,
    string sku,
    string name,
    string priceText,
    string? costText) : ObservableObject
{
    public IReadOnlyList<VariantAttributeItem> Attributes { get; } = attributes;

    public string AttributesLabel => string.Join(" · ", Attributes.Select(a => $"{a.Name}: {a.Value}"));

    [ObservableProperty]
    public partial string Sku { get; set; } = sku;

    [ObservableProperty]
    public partial string Name { get; set; } = name;

    [ObservableProperty]
    public partial string PriceText { get; set; } = priceText;

    [ObservableProperty]
    public partial string? CostText { get; set; } = costText;

    [ObservableProperty]
    public partial string? Barcode { get; set; }
}

public sealed partial class ProductsViewModel
{
    public ObservableCollection<ProductItem> EligibleKitComponents { get; } = [];

    public ObservableCollection<KitComponentDraft> FormKitComponents { get; } = [];

    public ObservableCollection<WarehouseItem> KitWarehouses { get; } = [];

    public ObservableCollection<VariantAxisDraft> VariantAxes { get; } = [];

    public ObservableCollection<VariantPreviewRow> VariantPreviews { get; } = [];

    [ObservableProperty]
    public partial ProductItem? SelectedComponentProduct { get; set; }

    [ObservableProperty]
    public partial string ComponentQuantityText { get; set; } = "1";

    [ObservableProperty]
    public partial string? KitComponentsError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCatalogVisible))]
    public partial KitAvailability? InspectedKitAvailability { get; set; }

    [ObservableProperty]
    public partial ProductItem? InspectedKitProduct { get; set; }

    [ObservableProperty]
    public partial WarehouseItem? SelectedKitWarehouse { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCatalogVisible))]
    public partial bool IsVariantGeneratorOpen { get; set; }

    [ObservableProperty]
    public partial string VariantBaseSku { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string VariantBaseName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial UnitItem? VariantUnit { get; set; }

    [ObservableProperty]
    public partial CategoryOption VariantCategory { get; set; }

    [ObservableProperty]
    public partial VatOption? VariantVat { get; set; }

    [ObservableProperty]
    public partial string VariantPriceText { get; set; } = "0";

    [ObservableProperty]
    public partial string? VariantCostText { get; set; }

    [ObservableProperty]
    public partial bool VariantTracksInventory { get; set; } = true;

    [ObservableProperty]
    public partial TrackingModeOption? VariantTrackingMode { get; set; }

    [ObservableProperty]
    public partial string NewAxisName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewAxisValuesText { get; set; } = string.Empty;

    private void SyncEligibleKitComponents()
    {
        EligibleKitComponents.Clear();
        foreach (var item in Products.Where(p =>
            p.Kind == "Product"
            && p.TracksInventory
            && p.IsActive
            && p.TrackingMode != "Serial"
            && p.Id != Editing?.Id))
        {
            EligibleKitComponents.Add(item);
        }
    }

    [RelayCommand]
    private Task LoadEligibleKitComponentsAsync() => RunAsync(async () =>
    {
        var page = await _api.ListProductsAsync(1, 100, null, "Product", isActive: true);
        EligibleKitComponents.Clear();
        foreach (var item in page.Items.Where(p => p.TracksInventory && p.TrackingMode != "Serial" && p.Id != Editing?.Id))
        {
            EligibleKitComponents.Add(item);
        }
    });

    [RelayCommand]
    private void AddKitComponent()
    {
        KitComponentsError = null;
        if (SelectedComponentProduct is not { } comp)
        {
            KitComponentsError = "Seleccione un producto normal para el kit.";
            return;
        }

        if (Editing is not null && comp.Id == Editing.Id)
        {
            KitComponentsError = "Un kit no puede contenerse a sí mismo.";
            return;
        }

        if (!PriceParser.TryParse(ComponentQuantityText, out var qty) || qty <= 0m || decimal.Round(qty, 4) != qty)
        {
            KitComponentsError = "Ingrese una cantidad mayor que cero con hasta 4 decimales.";
            return;
        }

        if (FormKitComponents.Any(c => c.ProductId == comp.Id))
        {
            KitComponentsError = $"El componente {comp.Sku} ya está agregado al kit.";
            return;
        }

        FormKitComponents.Add(new KitComponentDraft(comp.Id, comp.Sku, comp.Name, comp.UnitCode, qty));
        SelectedComponentProduct = null;
        ComponentQuantityText = "1";
    }

    [RelayCommand]
    private void RemoveKitComponent(KitComponentDraft? item)
    {
        if (item is not null)
        {
            FormKitComponents.Remove(item);
        }
    }

    [RelayCommand]
    private Task CheckKitAvailabilityAsync(ProductItem? kit) => RunAsync(async () =>
    {
        if (kit is not { IsKit: true })
        {
            return;
        }

        InspectedKitProduct = kit;
        if (KitWarehouses.Count == 0)
        {
            var warehouses = await _api.ListWarehousesAsync();
            foreach (var wh in warehouses.Where(w => w.IsActive))
            {
                KitWarehouses.Add(wh);
            }

            SelectedKitWarehouse = KitWarehouses.FirstOrDefault(w => w.IsDefault) ?? KitWarehouses.FirstOrDefault();
        }

        InspectedKitAvailability = await _api.GetKitAvailabilityAsync(kit.Id, SelectedKitWarehouse?.Id);
    });

    partial void OnSelectedKitWarehouseChanged(WarehouseItem? value)
    {
        if (InspectedKitProduct is { } kit && value is not null && !IsBusy)
        {
            _ = RefreshKitAvailabilityForWarehouseAsync(kit.Id, value.Id);
        }
    }

    private Task RefreshKitAvailabilityForWarehouseAsync(Guid kitId, Guid warehouseId) => RunAsync(async () =>
    {
        InspectedKitAvailability = await _api.GetKitAvailabilityAsync(kitId, warehouseId);
    });

    [RelayCommand]
    private void CloseKitAvailability()
    {
        InspectedKitProduct = null;
        InspectedKitAvailability = null;
    }

    [RelayCommand]
    private void OpenVariantGenerator()
    {
        IsVariantGeneratorOpen = true;
        VariantUnit ??= Units.Count > 0 ? Units[0] : null;
        VariantVat ??= VatOptions.Count > 0 ? VatOptions[0] : null;
        VariantTrackingMode ??= TrackingModes[0];
        ErrorMessage = null;
    }

    [RelayCommand]
    private void CloseVariantGenerator()
    {
        IsVariantGeneratorOpen = false;
        VariantAxes.Clear();
        VariantPreviews.Clear();
        NewAxisName = string.Empty;
        NewAxisValuesText = string.Empty;
    }

    [RelayCommand]
    private void AddVariantAxis()
    {
        ErrorMessage = null;
        var name = NewAxisName?.Trim() ?? string.Empty;
        var values = (NewAxisValuesText ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (name.Length == 0 || values.Count == 0)
        {
            ErrorMessage = "Indique el nombre del atributo y sus valores separados por comas (ej. S, M, L).";
            return;
        }

        if (VariantAxes.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorMessage = $"El atributo '{name}' ya fue agregado.";
            return;
        }

        VariantAxes.Add(new VariantAxisDraft(name, values));
        NewAxisName = string.Empty;
        NewAxisValuesText = string.Empty;
        BuildVariantPreviewRows();
    }

    [RelayCommand]
    private void RemoveVariantAxis(VariantAxisDraft? axis)
    {
        if (axis is not null)
        {
            VariantAxes.Remove(axis);
            BuildVariantPreviewRows();
        }
    }

    [RelayCommand]
    private void PreviewVariants()
    {
        ErrorMessage = null;
        BuildVariantPreviewRows();
    }

    private void BuildVariantPreviewRows()
    {
        VariantPreviews.Clear();
        if (VariantAxes.Count == 0)
        {
            return;
        }

        var baseSku = string.IsNullOrWhiteSpace(VariantBaseSku) ? "SKU" : VariantBaseSku.Trim().ToUpperInvariant();
        var baseName = string.IsNullOrWhiteSpace(VariantBaseName) ? "Variante" : VariantBaseName.Trim();
        var combinations = new List<List<VariantAttributeItem>> { new() };
        foreach (var axis in VariantAxes)
        {
            var next = new List<List<VariantAttributeItem>>();
            foreach (var prefix in combinations)
            {
                foreach (var val in axis.Values)
                {
                    var copy = new List<VariantAttributeItem>(prefix) { new(axis.Name, val) };
                    next.Add(copy);
                }
            }

            combinations = next;
        }

        foreach (var combo in combinations)
        {
            var suffix = string.Join('-', combo.Select(a => SlugifyVariantPart(a.Value)));
            var label = string.Join(" / ", combo.Select(a => a.Value));
            VariantPreviews.Add(new VariantPreviewRow(
                combo,
                $"{baseSku}-{suffix}",
                $"{baseName} ({label})",
                VariantPriceText,
                VariantCostText));
        }
    }

    [RelayCommand]
    private async Task GenerateVariantsAsync()
    {
        if (IsBusy)
        {
            return;
        }

        ErrorMessage = null;
        SuccessMessage = null;
        if (string.IsNullOrWhiteSpace(VariantBaseSku) || string.IsNullOrWhiteSpace(VariantBaseName))
        {
            ErrorMessage = "Indique el SKU base y el nombre base para las variantes.";
            return;
        }

        if (VariantUnit is null || VariantVat is null)
        {
            ErrorMessage = "Seleccione unidad de medida y tratamiento de IVA para las variantes.";
            return;
        }

        if (!PriceParser.TryParse(VariantPriceText, out var basePrice) || basePrice < 0m)
        {
            ErrorMessage = "Ingrese un precio base válido no negativo.";
            return;
        }

        decimal? baseCost = null;
        if (!string.IsNullOrWhiteSpace(VariantCostText))
        {
            if (!PriceParser.TryParse(VariantCostText, out var parsedCost) || parsedCost < 0m)
            {
                ErrorMessage = "Ingrese un costo base válido o déjelo vacío.";
                return;
            }

            baseCost = parsedCost;
        }

        if (VariantAxes.Count == 0)
        {
            ErrorMessage = "Agregue al menos un atributo con valores antes de generar variantes.";
            return;
        }

        var overrides = new List<VariantItemOverride>();
        foreach (var row in VariantPreviews)
        {
            if (!PriceParser.TryParse(row.PriceText, out var rowPrice) || rowPrice < 0m)
            {
                ErrorMessage = $"Precio inválido en la variante {row.Sku}.";
                return;
            }

            decimal? rowCost = null;
            if (!string.IsNullOrWhiteSpace(row.CostText))
            {
                if (!PriceParser.TryParse(row.CostText, out var parsedRowCost) || parsedRowCost < 0m)
                {
                    ErrorMessage = $"Costo inválido en la variante {row.Sku}.";
                    return;
                }

                rowCost = parsedRowCost;
            }

            overrides.Add(new VariantItemOverride(
                row.Attributes,
                row.Sku,
                row.Name,
                rowPrice,
                rowCost,
                string.IsNullOrWhiteSpace(row.Barcode) ? null : row.Barcode));
        }

        var request = new GenerateVariants(
            VariantBaseSku,
            VariantBaseName,
            VariantUnit.Id,
            basePrice,
            VariantVat.Value,
            VariantAxes.Select(a => new VariantAttributeAxis(a.Name, a.Values)).ToList(),
            CategoryId: VariantCategory?.Id,
            Cost: baseCost,
            TracksInventory: VariantTracksInventory,
            TrackingMode: VariantTracksInventory ? VariantTrackingMode?.Value ?? "None" : "None",
            Overrides: overrides.Count > 0 ? overrides : null);

        await RunAsync(async () =>
        {
            var generated = await _api.GenerateVariantsAsync(request);
            CloseVariantGenerator();
            SuccessMessage = $"Se generaron {generated.Variants.Count} variantes independientes.";
        });

        if (ErrorMessage is null)
        {
            await LoadAsync();
        }
    }

    private static string SlugifyVariantPart(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToUpperInvariant(ch));
            }
        }

        return sb.Length == 0 ? "VAR" : sb.ToString();
    }
}
