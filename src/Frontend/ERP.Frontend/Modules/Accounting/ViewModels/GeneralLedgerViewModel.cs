using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Reporting;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

/// <summary>
/// Libro mayor por cuenta y rango inclusivo de fechas (#55). Muestra saldo anterior, movimientos
/// paginados con saldo acumulado y saldo final, además de navegación al detalle del asiento
/// (<c>GET /api/v1/journal-entries/{id}</c>) y al documento de origen cuando corresponde.
/// </summary>
public sealed partial class GeneralLedgerViewModel : ViewModelBase
{
    private const int SelectorPageSize = 100;
    private const int LedgerPageSize = 20;

    private readonly GeneralLedgerApi _ledgerApi;
    private readonly JournalApi _journalApi;
    private readonly AccountingApi _accountsApi;
    private readonly TrialBalanceApi? _trialBalanceApi;
    private readonly SessionState _session;
    private readonly Action? _goBack;
    private readonly Action? _openTrialBalance;
    private readonly TimeProvider _time;
    private Guid? _requestedAccountId;

    public GeneralLedgerViewModel(
        GeneralLedgerApi ledgerApi,
        JournalApi journalApi,
        AccountingApi accountsApi,
        SessionState session,
        Guid? initialAccountId = null,
        DateOnly? initialFrom = null,
        DateOnly? initialTo = null,
        Action? goBack = null,
        TimeProvider? time = null,
        TrialBalanceApi? trialBalanceApi = null,
        Action? openTrialBalance = null)
    {
        _ledgerApi = ledgerApi;
        _journalApi = journalApi;
        _accountsApi = accountsApi;
        _trialBalanceApi = trialBalanceApi;
        _session = session;
        _goBack = goBack;
        _openTrialBalance = openTrialBalance;
        _time = time ?? TimeProvider.System;
        _requestedAccountId = initialAccountId;
        CanReadAccounts = session.Can("accounting.accounts.read");

        if (initialFrom is { } from && initialTo is { } to)
        {
            From = new DateTime(from.Year, from.Month, from.Day);
            To = new DateTime(to.Year, to.Month, to.Day);
        }
        else
        {
            ResetDefaultDates();
        }

        _ = InitializeCommand.ExecuteAsync(null);
    }

    public bool CanReadAccounts { get; }

    public string CompanyName => _session.TenantName ?? string.Empty;

    public bool HasCompanyName => !string.IsNullOrWhiteSpace(_session.TenantName);

    public bool HasAccountSelector => CanReadAccounts || _trialBalanceApi is not null;

    public bool CanOpenTrialBalance => !HasAccountSelector && _openTrialBalance is not null && Report is null;

    public bool CanGoBack => _goBack is not null;

    public ObservableCollection<AccountItem> SelectableAccounts { get; } = [];

    public ObservableCollection<GeneralLedgerMovementItem> Movements { get; } = [];

    [ObservableProperty]
    public partial AccountItem? SelectedAccount { get; set; }

    [ObservableProperty]
    public partial DateTime? From { get; set; }

    [ObservableProperty]
    public partial DateTime? To { get; set; }

    [ObservableProperty]
    public partial string? FilterError { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    [NotifyPropertyChangedFor(nameof(CanOpenTrialBalance))]
    [NotifyPropertyChangedFor(nameof(ShowOpeningRow))]
    [NotifyPropertyChangedFor(nameof(RangeLabel))]
    public partial GeneralLedgerItem? Report { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveRetryCommand))]
    public partial bool SelectorLoadFailed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel))]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyPropertyChangedFor(nameof(ShowOpeningRow))]
    public partial int Page { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel))]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial int TotalPages { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel))]
    [NotifyPropertyChangedFor(nameof(HasNoMovements))]
    public partial int TotalCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedEntry))]
    public partial JournalEntryItem? SelectedEntry { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceDetail))]
    public partial string? SourceDetailTitle { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceDetail))]
    public partial string? SourceDetailBody { get; set; }

    public bool HasReport => Report is not null;

    public IAsyncRelayCommand ActiveRetryCommand =>
        SelectorLoadFailed || (HasAccountSelector && SelectableAccounts.Count == 0 && Report is null)
            ? LoadAccountsCommand
            : LoadCommand;

    public string SelectorSourceNote => CanReadAccounts
        ? "Cuenta contable (incluye inactivas con histórico)"
        : _trialBalanceApi is not null
            ? "Cuenta contable (cargada desde el balance autorizado)"
            : "Cuenta contable (selección directa desde reportes contables)";

    public bool HasNoMovements => HasReport && TotalCount == 0 && !IsBusy && ErrorMessage is null;

    public bool HasSelectedEntry => SelectedEntry is not null;

    public bool HasSourceDetail => !string.IsNullOrWhiteSpace(SourceDetailTitle);

    public string PageLabel => $"Página {Page} de {Math.Max(TotalPages, 1)}, {TotalCount} movimientos";

    /// <summary>El saldo anterior abre el libro, así que solo aparece en la primera página.</summary>
    public bool ShowOpeningRow => Report is not null && Page == 1;

    public string RangeLabel => Report is { } report ? AccountingBookExports.RangeText(report.From, report.To) : string.Empty;

    /// <summary>Reúne todos los movimientos del rango consultado y arma la hoja de Excel del mayor.</summary>
    public async Task<ReportingExportFile?> CreateExcelExportAsync()
    {
        if (IsBusy || Report is not { } current)
        {
            return null;
        }

        SuccessMessage = null;
        ReportingExportFile? file = null;
        await RunAsync(async () =>
        {
            var movements = new List<GeneralLedgerMovementItem>();
            GeneralLedgerItem ledger;
            var page = 1;
            do
            {
                ledger = await _ledgerApi.GetAsync(current.AccountId, current.From, current.To, page++, 100);
                movements.AddRange(ledger.Movements.Items);
            }
            while (ledger.Movements.Items.Count > 0 && page <= ledger.Movements.TotalPages);

            file = AccountingBookExports.GeneralLedger(_session.TenantName, ledger, movements);
        });
        return file;
    }

    public bool CanGoPrevious => !IsBusy && Page > 1;

    public bool CanGoNext => !IsBusy && Page < TotalPages;

    [RelayCommand]
    private async Task InitializeAsync()
    {
        if (HasAccountSelector)
        {
            await LoadAccountsAsync();
        }
        else if (_requestedAccountId is null || _requestedAccountId == Guid.Empty)
        {
            FilterError = "Sin permiso para listar el plan de cuentas; seleccione la cuenta desde «Balance de comprobación», «Estado de resultados» o «Situación financiera».";
        }

        var targetId = SelectedAccount?.Id ?? _requestedAccountId;
        if (targetId is { } selectedId && selectedId != Guid.Empty)
        {
            _requestedAccountId = selectedId;
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task LoadAccountsAsync()
    {
        if (!HasAccountSelector || IsBusy)
        {
            return;
        }

        SelectorLoadFailed = false;
        await RunAsync(async () =>
        {
            var loaded = CanReadAccounts
                ? await FetchFromAccountsCatalogAsync()
                : await FetchFromTrialBalanceAsync();

            SelectableAccounts.Clear();
            foreach (var account in loaded.OrderBy(a => a.Code, AccountCodeComparer.Instance))
            {
                SelectableAccounts.Add(account);
            }

            if (_requestedAccountId is { } id)
            {
                SelectedAccount = SelectableAccounts.FirstOrDefault(a => a.Id == id);
            }
            else if (SelectedAccount is null && SelectableAccounts.Count > 0)
            {
                SelectedAccount = SelectableAccounts.FirstOrDefault(a => a.AllowsPosting) ?? SelectableAccounts[0];
            }
        });

        if (ErrorMessage is not null)
        {
            SelectorLoadFailed = true;
        }

        OnPropertyChanged(nameof(ActiveRetryCommand));
    }

    private async Task<List<AccountItem>> FetchFromAccountsCatalogAsync()
    {
        var all = new List<AccountItem>();
        var page = 1;
        PagedResult<AccountItem> current;
        do
        {
            // Incluye cuentas inactivas para poder consultar el mayor histórico.
            current = await _accountsApi.ListAsync(page++, SelectorPageSize, null, null);
            all.AddRange(current.Items);
        }
        while (page <= current.TotalPages);
        return all;
    }

    private async Task<List<AccountItem>> FetchFromTrialBalanceAsync()
    {
        var (from, to) = From is { } fromDt && To is { } toDt
            ? (DateOnly.FromDateTime(fromDt), DateOnly.FromDateTime(toDt))
            : AccountingClock.EcuadorCurrentMonth(_time);
        if (from > to)
        {
            (from, to) = AccountingClock.EcuadorCurrentMonth(_time);
        }

        var report = await _trialBalanceApi!.GetAsync(from, to, null, includeZero: true);
        return report.Items
            .Select(l => new AccountItem(
                l.AccountId, l.Code, l.Name, l.Kind, l.NormalBalance, null, l.AllowsPosting, l.IsActive))
            .ToList();
    }

    [RelayCommand]
    private void OpenTrialBalance() => _openTrialBalance?.Invoke();

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var targetAccountId = SelectedAccount?.Id ?? _requestedAccountId;
        if (targetAccountId is null || targetAccountId == Guid.Empty)
        {
            FilterError = "Seleccione una cuenta contable para consultar el libro mayor.";
            return;
        }

        if (From is not { } fromDt || To is not { } toDt)
        {
            FilterError = "Indique tanto la fecha inicial como la final.";
            return;
        }

        var from = DateOnly.FromDateTime(fromDt);
        var to = DateOnly.FromDateTime(toDt);
        if (from > to)
        {
            FilterError = "La fecha inicial no puede ser posterior a la final.";
            return;
        }

        FilterError = null;
        SelectedEntry = null;
        ClearSourceDetail();

        await RunAsync(async () =>
        {
            var ledger = await _ledgerApi.GetAsync(targetAccountId.Value, from, to, Page, LedgerPageSize);
            if (ledger.Movements.Items.Count == 0 && Page > 1 && ledger.Movements.TotalPages >= 1)
            {
                Page = ledger.Movements.TotalPages;
                ledger = await _ledgerApi.GetAsync(targetAccountId.Value, from, to, Page, LedgerPageSize);
            }

            Report = ledger;
            Movements.Clear();
            foreach (var movement in ledger.Movements.Items)
            {
                Movements.Add(movement);
            }

            TotalCount = ledger.Movements.TotalCount;
            TotalPages = Math.Max(1, ledger.Movements.TotalPages);
        });

        NotifyPagingAndState();
    }

    [RelayCommand]
    private Task FilterAsync()
    {
        Page = 1;
        return LoadAsync();
    }

    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        ResetDefaultDates();
        Page = 1;
        FilterError = null;
        return LoadAsync();
    }

    [RelayCommand]
    private Task PreviousPageAsync()
    {
        if (!CanGoPrevious)
        {
            return Task.CompletedTask;
        }

        Page--;
        return LoadAsync();
    }

    [RelayCommand]
    private Task NextPageAsync()
    {
        if (!CanGoNext)
        {
            return Task.CompletedTask;
        }

        Page++;
        return LoadAsync();
    }

    [RelayCommand]
    private async Task InspectEntryAsync(GeneralLedgerMovementItem? movement)
    {
        if (movement is null || IsBusy)
        {
            return;
        }

        ClearSourceDetail();
        await RunAsync(async () => SelectedEntry = await _journalApi.GetAsync(movement.JournalEntryId));
        OnPropertyChanged(nameof(HasSelectedEntry));
    }

    [RelayCommand]
    private async Task InspectSourceAsync()
    {
        if (SelectedEntry is not { } entry || IsBusy)
        {
            return;
        }

        ClearSourceDetail();

        if (entry.SourceModule == "sales" && entry.SourceDocumentType == "sale")
        {
            if (!_session.Can("sales.invoices.read"))
            {
                SourceDetailTitle = $"Referencia de origen: {entry.SourceLabel}";
                SourceDetailBody = $"Documento {entry.SourceDocumentId:D}. No dispone del permiso sales.invoices.read para abrir la venta.";
                return;
            }

            await RunAsync(async () =>
            {
                var sale = await _ledgerApi.GetSaleSourceAsync(entry.SourceDocumentId);
                SourceDetailTitle = $"Venta {sale.Number}";
                SourceDetailBody =
                    $"Cliente: {sale.CustomerName}, fecha: {sale.SaleDate.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)}, estado: {sale.Status}, total: USD {sale.Total.ToString("N2", AccountingClock.EcuadorCulture)}, ID: {sale.Id:D}";
            });
            return;
        }

        if (entry.SourceModule == "purchases" && entry.SourceDocumentType == "receipt")
        {
            if (!_session.Can("purchases.documents.read"))
            {
                SourceDetailTitle = $"Referencia de origen: {entry.SourceLabel}";
                SourceDetailBody = $"Documento {entry.SourceDocumentId:D}. No dispone del permiso purchases.documents.read para abrir la compra.";
                return;
            }

            await RunAsync(async () =>
            {
                var purchase = await _ledgerApi.GetPurchaseSourceAsync(entry.SourceDocumentId);
                SourceDetailTitle = $"Compra {purchase.Number}";
                SourceDetailBody =
                    $"Proveedor: {purchase.SupplierName}, fecha: {purchase.PurchaseDate.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)}, estado: {purchase.Status}, total: USD {purchase.TotalCost.ToString("N2", AccountingClock.EcuadorCulture)}, ID: {purchase.Id:D}";
            });
            return;
        }

        if (entry.SourceModule == "accounting" && entry.SourceDocumentType is "reversal" or "partial-reversal")
        {
            await RunAsync(async () =>
            {
                var original = await _journalApi.GetAsync(entry.SourceDocumentId);
                SourceDetailTitle = $"Asiento original referenciado ({original.DateLabel})";
                SourceDetailBody =
                    $"{original.Description}, origen: {original.SourceLabel}, documento: {original.SourceDocumentId:D}, total: USD {original.TotalDebit.ToString("N2", AccountingClock.EcuadorCulture)}";
            });
            return;
        }

        SourceDetailTitle = $"Referencia de origen: {entry.SourceLabel}";
        SourceDetailBody = $"Documento de origen ID: {entry.SourceDocumentId:D}.";
    }

    [RelayCommand]
    private void CloseDetail()
    {
        SelectedEntry = null;
        ClearSourceDetail();
    }

    [RelayCommand]
    private void GoBack() => _goBack?.Invoke();

    private void ClearSourceDetail()
    {
        SourceDetailTitle = null;
        SourceDetailBody = null;
        OnPropertyChanged(nameof(HasSourceDetail));
    }

    private void ResetDefaultDates()
    {
        var (from, to) = AccountingClock.EcuadorCurrentMonth(_time);
        From = new DateTime(from.Year, from.Month, from.Day);
        To = new DateTime(to.Year, to.Month, to.Day);
    }

    private void NotifyPagingAndState()
    {
        OnPropertyChanged(nameof(HasReport));
        OnPropertyChanged(nameof(HasNoMovements));
        OnPropertyChanged(nameof(PageLabel));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
    }
}
