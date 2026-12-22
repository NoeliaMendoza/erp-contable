using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Sales.ViewModels;

public sealed partial class SriIssuanceViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private readonly SalesApi _api;
    private readonly SessionState _session;

    public SriIssuanceViewModel(SalesApi api, SessionState session)
    {
        _api = api;
        _session = session;
        CanRead = session.Can("sales.invoices.read");
        if (CanRead)
        {
            _ = LoadCommand.ExecuteAsync(null);
        }
    }

    public bool CanRead { get; }
    public ObservableCollection<SimulatedInvoiceSummary> Invoices { get; } = [];
    public bool IsEmpty => CanRead && Invoices.Count == 0 && !IsBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    public partial int Page { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious), nameof(CanGoNext))]
    public partial int TotalPages { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedInvoice))]
    public partial SimulatedInvoiceSummary? SelectedInvoice { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedInvoice))]
    public partial SimulatedInvoiceDetail? SelectedDetails { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    public bool HasSelectedInvoice => SelectedInvoice is not null;
    public bool CanGoPrevious => Page > 1;
    public bool CanGoNext => Page < TotalPages;

    [RelayCommand]
    private Task LoadAsync() => !CanRead || IsBusy ? Task.CompletedTask : RunAsync(async () =>
    {
        var tenantId = _session.TenantId;
        if (tenantId is null)
        {
            return;
        }

        var result = await _api.ListSimulatedInvoicesAsync(Page, PageSize);
        if (_session.TenantId != tenantId || Page != result.Page)
        {
            return;
        }

        Invoices.Clear();
        foreach (var invoice in result.Items)
        {
            Invoices.Add(invoice);
        }
        TotalPages = Math.Max(1, (int)Math.Ceiling(result.TotalCount / (double)result.PageSize));
        if (SelectedInvoice is not null && Invoices.All(invoice => invoice.SaleId != SelectedInvoice.SaleId))
        {
            SelectedInvoice = null;
            SelectedDetails = null;
        }
        OnPropertyChanged(nameof(IsEmpty));
    });

    [RelayCommand]
    private Task SelectInvoiceAsync(SimulatedInvoiceSummary? invoice) =>
        !CanRead || IsBusy || invoice is null ? Task.CompletedTask : RunAsync(async () =>
        {
            SelectedInvoice = invoice;
            SelectedDetails = null;
            var detail = await _api.GetSimulatedInvoiceAsync(invoice.SaleId);
            if (SelectedInvoice?.SaleId == invoice.SaleId)
            {
                SelectedDetails = detail;
            }
        });

    [RelayCommand]
    private Task PreviousPageAsync()
    {
        if (IsBusy || !CanGoPrevious)
        {
            return Task.CompletedTask;
        }

        Page--;
        return LoadCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private Task NextPageAsync()
    {
        if (IsBusy || !CanGoNext)
        {
            return Task.CompletedTask;
        }

        Page++;
        return LoadCommand.ExecuteAsync(null);
    }

}
