using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Sales.ViewModels;

/// <summary>
/// Comprobantes electrónicos de la empresa: cada venta confirmada genera su factura con número SRI, clave de acceso
/// de 49 dígitos y XML según el esquema oficial. Por ahora se trabaja en el ambiente de pruebas con autorización simulada:
/// no se envía nada al SRI hasta configurar la firma electrónica de la empresa.
/// </summary>
public sealed partial class SriIssuancePendingViewModel : ViewModelBase
{
    private const int PageSize = 15;
    private readonly SalesApi? _api;

    public SriIssuancePendingViewModel(SalesApi? api = null)
    {
        _api = api;
        if (_api is not null)
            _ = LoadCommand.ExecuteAsync(null);
    }

    public ObservableCollection<ElectronicInvoiceRow> Invoices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious), nameof(CanGoNext))]
    public partial int Page { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial int TotalPages { get; set; } = 1;

    [ObservableProperty] public partial int TotalCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool Loaded { get; set; }

    public bool CanGoPrevious => Page > 1;

    public bool CanGoNext => Page < TotalPages;

    public bool IsEmpty => Loaded && Invoices.Count == 0;

    /// <summary>Explica en qué ambiente se trabaja y qué falta para emitir con validez tributaria.</summary>
    public string EnvironmentNote =>
        "Ambiente de pruebas. Las facturas se generan con su número, clave de acceso y XML del SRI, pero la autorización es simulada: no se envían al SRI hasta registrar la firma electrónica (.p12) de la empresa.";

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        if (_api is null) return;
        var result = await _api.ListSalesAsync(Page, PageSize, null);
        Invoices.Clear();
        foreach (var sale in result.Items.Where(s => s.AccessKey is not null))
            Invoices.Add(new ElectronicInvoiceRow(sale));
        TotalCount = result.TotalCount;
        TotalPages = Math.Max(1, result.TotalPages);
        Loaded = true;
        OnPropertyChanged(nameof(IsEmpty));
    });

    [RelayCommand]
    private Task PreviousAsync()
    {
        if (!CanGoPrevious) return Task.CompletedTask;
        Page--;
        return LoadAsync();
    }

    [RelayCommand]
    private Task NextAsync()
    {
        if (!CanGoNext) return Task.CompletedTask;
        Page++;
        return LoadAsync();
    }
}

/// <summary>Una factura electrónica en la lista: número SRI, cliente, total, clave de acceso y estado.</summary>
public sealed class ElectronicInvoiceRow(SaleResponse sale)
{
    private static readonly CultureInfo Ecuador = CultureInfo.GetCultureInfo("es-EC");

    public SaleResponse Sale { get; } = sale;

    /// <summary>Número como lo imprime el SRI: establecimiento, punto de emisión y secuencial de nueve dígitos.</summary>
    public string InvoiceNumber => Sale.InvoiceSequential is { } sequential
        ? $"{Sale.EstablishmentCode ?? "001"}-{Sale.EmissionPointCode ?? "001"}-{sequential:D9}"
        : Sale.Number;

    public string Detail => $"{Sale.CustomerName}, {Sale.SaleDate.ToString("dd/MM/yyyy", Ecuador)}, venta {Sale.Number}";

    public string TotalLabel => $"USD {Sale.Total.ToString("N2", Ecuador)}";

    /// <summary>La clave de acceso en grupos para leerla sin perderse.</summary>
    public string AccessKeyLabel => Sale.AccessKey is { Length: 49 } key
        ? string.Join(" ", Enumerable.Range(0, 7).Select(i => key.Substring(i * 7, 7)))
        : Sale.AccessKey ?? string.Empty;

    public string StatusLabel => Sale.Status == "Cancelled" ? "Anulada" : Sale.ElectronicStatus switch
    {
        "SimulatedAuthorized" => "Autorizada (pruebas)",
        "SimulatedSigned" => "Firmada (pruebas)",
        "SimulatedGenerated" => "Generada",
        _ => Sale.ElectronicStatusLabel,
    };
}
