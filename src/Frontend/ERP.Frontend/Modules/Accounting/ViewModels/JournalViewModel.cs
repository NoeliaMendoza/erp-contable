using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Reporting;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

/// <summary>
/// Libro diario de la empresa activa. Solo consulta: los asientos no se editan ni se borran,
/// de modo que la pantalla no ofrece acciones de escritura. El filtro usa la fecha contable.
/// </summary>
public sealed partial class JournalViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private readonly JournalApi _api;
    private readonly GeneralLedgerApi? _sources;
    private readonly bool _canReadSales;
    private readonly bool _canReadPurchases;

    public JournalViewModel(JournalApi api, GeneralLedgerApi? sources = null, SessionState? session = null,
        Action<Guid>? openSale = null)
    {
        _api = api;
        OpenSale = openSale;
        _sources = sources;
        _canReadSales = session?.Can("sales.invoices.read") ?? false;
        _canReadPurchases = sources is not null && (session?.Can("purchases.documents.read") ?? false);
        _ = LoadCommand.ExecuteAsync(null);
    }

    /// <summary>Abre el detalle de la venta que originó un asiento (lo asigna el shell para volver al libro).</summary>
    public Action<Guid>? OpenSale { get; }

    /// <summary>Resumen del documento de origen consultado desde una partida (compra o asiento original).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSource))]
    public partial JournalSourceSummary? Source { get; private set; }

    public bool HasSource => Source is not null;

    public ObservableCollection<JournalEntryItem> Entries { get; } = [];

    /// <summary>Asientos de la página con su número de partida, en el formato del libro diario.</summary>
    public ObservableCollection<JournalBookEntry> BookEntries { get; } = [];

    /// <summary>Sumas de la página: en un libro cuadrado, Debe y Haber coinciden.</summary>
    public string PageDebitLabel => Entries.Sum(e => e.TotalDebit).ToString("N2", System.Globalization.CultureInfo.CurrentCulture);

    public string PageCreditLabel => Entries.Sum(e => e.TotalCredit).ToString("N2", System.Globalization.CultureInfo.CurrentCulture);

    [ObservableProperty]
    public partial DateTime? From { get; set; }

    [ObservableProperty]
    public partial DateTime? To { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel))]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial int Page { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel))]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial int TotalPages { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial int TotalCount { get; set; }

    [ObservableProperty]
    public partial string? FilterError { get; set; }

    public string PageLabel => $"Página {Page} de {Math.Max(TotalPages, 1)}, {TotalCount} asiento(s)";

    public bool CanGoPrevious => !IsBusy && Page > 1;

    public bool CanGoNext => !IsBusy && Page < TotalPages;

    public bool IsEmpty => TotalCount == 0 && !IsBusy && ErrorMessage is null;

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    /// <summary>
    /// Arma el libro diario completo del filtro actual (todas las páginas) como hoja de Excel,
    /// una fila por línea de asiento. Devuelve null si el filtro es inválido o la consulta falla.
    /// </summary>
    public async Task<ReportingExportFile?> CreateExcelExportAsync()
    {
        if (IsBusy)
        {
            return null;
        }

        var from = AsDate(From);
        var to = AsDate(To);
        if (from is { } start && to is { } end && start > end)
        {
            FilterError = "La fecha inicial no puede ser posterior a la final.";
            return null;
        }

        SuccessMessage = null;
        ReportingExportFile? file = null;
        await RunAsync(async () =>
        {
            var entries = new List<JournalEntryItem>();
            for (var page = 1; ; page++)
            {
                var result = await _api.ListAsync(page, 100, from, to);
                entries.AddRange(result.Items);
                if (result.Items.Count == 0 || page >= Math.Max(result.TotalPages, 1))
                {
                    break;
                }
            }

            file = JournalExcelExport.Create(entries, from, to);
        });

        return file;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var from = AsDate(From);
        var to = AsDate(To);
        if (from is { } start && to is { } end && start > end)
        {
            FilterError = "La fecha inicial no puede ser posterior a la final.";
            return;
        }

        FilterError = null;
        await RunAsync(async () =>
        {
            var result = await _api.ListAsync(Page, PageSize, from, to);
            if (result.Items.Count == 0 && Page > 1)
            {
                Page = Math.Max(1, result.TotalPages);
                result = await _api.ListAsync(Page, PageSize, from, to);
            }

            Entries.Clear();
            BookEntries.Clear();
            var firstIndex = (Page - 1) * PageSize;
            for (var i = 0; i < result.Items.Count; i++)
            {
                var entry = result.Items[i];
                Entries.Add(entry);
                // El servidor entrega del más reciente al más antiguo: la partida 1 es la más antigua del rango.
                BookEntries.Add(new JournalBookEntry(result.TotalCount - (firstIndex + i), entry, SourceActionFor(entry)));
            }

            TotalCount = result.TotalCount;
            TotalPages = result.TotalPages;
        });

        OnPropertyChanged(nameof(PageDebitLabel));
        OnPropertyChanged(nameof(PageCreditLabel));

        OnPropertyChanged(nameof(PageLabel));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
    }

    /// <summary>Un cambio de filtro vuelve a la primera página para no mostrar una página vacía.</summary>
    [RelayCommand]
    private Task FilterAsync()
    {
        Page = 1;
        return LoadAsync();
    }

    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        From = null;
        To = null;
        Page = 1;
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
    private Task NextPageAsync()
    {
        if (Page >= TotalPages)
        {
            return Task.CompletedTask;
        }

        Page++;
        return LoadAsync();
    }

    private static DateOnly? AsDate(DateTime? value) => value is { } date ? DateOnly.FromDateTime(date) : null;

    /// <summary>Texto del botón que lleva al documento de origen, o null si no hay a dónde ir o falta el permiso.</summary>
    private string? SourceActionFor(JournalEntryItem entry) => (entry.SourceModule, entry.SourceDocumentType) switch
    {
        ("sales", "sale") when _canReadSales && OpenSale is not null => "Ver venta",
        ("purchases", "receipt") when _canReadPurchases => "Ver compra",
        (_, "reversal" or "partial-reversal") => "Ver asiento original",
        _ => null,
    };

    [RelayCommand]
    private async Task OpenSourceAsync(JournalBookEntry? book)
    {
        if (book is null || IsBusy)
        {
            return;
        }

        var entry = book.Entry;
        Source = null;
        switch (entry.SourceDocumentType)
        {
            case "sale" when entry.SourceModule == "sales" && OpenSale is not null:
                OpenSale(entry.SourceDocumentId);
                return;
            case "receipt" when entry.SourceModule == "purchases" && _sources is not null:
                await RunAsync(async () =>
                {
                    var purchase = await _sources.GetPurchaseSourceAsync(entry.SourceDocumentId);
                    Source = new JournalSourceSummary($"Compra {purchase.Number}", book.NumberLabel,
                    [
                        ("Proveedor", purchase.SupplierName),
                        ("Fecha", purchase.PurchaseDate.ToString("dd/MM/yyyy", AccountingClock.EcuadorCulture)),
                        ("Estado", purchase.Status switch
                        {
                            "Confirmed" => "Confirmada",
                            "Draft" => "Borrador",
                            "Cancelled" => "Anulada",
                            _ => purchase.Status,
                        }),
                        ("Total", $"USD {purchase.TotalCost.ToString("N2", AccountingClock.EcuadorCulture)}"),
                    ]);
                });
                return;
            case "reversal" or "partial-reversal":
                await RunAsync(async () =>
                {
                    var original = await _api.GetAsync(entry.SourceDocumentId);
                    Source = new JournalSourceSummary("Asiento original", book.NumberLabel,
                    [
                        ("Fecha", original.DateLabel),
                        ("Detalle", original.Description),
                        ("Origen", original.OriginLabel),
                        ("Total", $"USD {original.TotalDebit.ToString("N2", AccountingClock.EcuadorCulture)}"),
                    ]);
                });
                return;
        }
    }

    [RelayCommand]
    private void CloseSource() => Source = null;
}

/// <summary>Resumen de solo lectura del documento que originó una partida.</summary>
public sealed record JournalSourceSummary(string Title, string FromLabel, IReadOnlyList<(string Label, string Value)> Fields)
{
    public string Caption => $"Origen de la {FromLabel.ToLowerInvariant()}";

    public IReadOnlyList<JournalSourceField> Rows => Fields.Select(f => new JournalSourceField(f.Label, f.Value)).ToList();
}

public sealed record JournalSourceField(string Label, string Value);

/// <summary>Un asiento con su número correlativo de partida dentro del rango consultado.</summary>
public sealed record JournalBookEntry(int Number, JournalEntryItem Entry, string? SourceAction = null)
{
    public bool HasSourceAction => SourceAction is not null;

    public string NumberLabel => $"Partida {Number}";
}
