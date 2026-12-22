using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Sales.ViewModels;

/// <summary>Tramo de antigüedad de la cartera de un cliente.</summary>
public sealed record AgingBucket(string Label, decimal Amount, bool IsLate)
{
    public string AmountLabel => $"USD {Amount.ToString("N2", CultureInfo.GetCultureInfo("es-EC"))}";

    public bool HasAmount => Amount > 0m;
}

/// <summary>
/// Cartera: facturas vencidas de toda la empresa, estado de cuenta por cliente con antigüedad
/// y registro de cobros con depósito en una cuenta bancaria.
/// </summary>
public sealed partial class ReceivablesViewModel : ViewModelBase
{
    private const int OverduePageSize = 15;
    private static readonly CultureInfo Ecuador = CultureInfo.GetCultureInfo("es-EC");
    private readonly SalesApi _api;
    private readonly TimeProvider _time;
    private int _statementVersion;

    public ReceivablesViewModel(SalesApi api, SessionState session, InventoryLiveRefresh? live = null, TimeProvider? time = null)
    {
        _api = api;
        _time = time ?? TimeProvider.System;
        CanCollect = session.Can("sales.receivables.collect");
        Live = live ?? new();
        _ = LoadCommand.ExecuteAsync(null);
    }

    /// <summary>Abre el detalle de una venta (lo asigna el shell para volver luego a Cartera).</summary>
    public Action<Guid>? OpenSale { get; set; }

    /// <summary>Se dispara cuando se pide el estado de cuenta desde una factura vencida, para mostrarlo en pantalla.</summary>
    public event Action? StatementRequested;

    /// <summary>Recarga la cartera cuando el servidor avisa por WebSocket de ventas nuevas o cobros.</summary>
    public InventoryLiveRefresh Live { get; }

    /// <summary>Solo UX: la API rechaza el cobro si no hay permiso.</summary>
    public bool CanCollect { get; }

    public ObservableCollection<SaleResponse> Overdue { get; } = [];
    public ObservableCollection<CustomerItem> Customers { get; } = [];
    public ObservableCollection<ReceivableItem> Items { get; } = [];
    public ObservableCollection<AgingBucket> Aging { get; } = [];
    public ObservableCollection<CollectionBankAccount> Banks { get; } = [];

    public ClientPager<ReceivableItem> ItemsPage => _itemsPage ??= new(Items, 10);
    private ClientPager<ReceivableItem>? _itemsPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPreviousOverdue), nameof(CanGoNextOverdue))]
    public partial int OverduePage { get; private set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPreviousOverdue), nameof(CanGoNextOverdue))]
    public partial int OverdueTotalPages { get; private set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverdueLabel), nameof(ShowOverdueEmpty))]
    public partial int OverdueCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomer))]
    public partial CustomerItem? SelectedCustomer { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatement), nameof(StatementTitle), nameof(OutstandingLabel), nameof(ShowStatementEmpty))]
    public partial CustomerStatement? Statement { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCollecting), nameof(CollectTitle))]
    public partial ReceivableItem? Collecting { get; private set; }

    [ObservableProperty]
    public partial DateTime? CollectionDate { get; set; }

    [ObservableProperty]
    public partial string AmountText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial CollectionBankAccount? SelectedBank { get; set; }

    [ObservableProperty]
    public partial string Reference { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? AmountError { get; set; }

    [ObservableProperty]
    public partial string? BankError { get; set; }

    [ObservableProperty]
    public partial string? ReferenceError { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    private Guid _collectionKey = Guid.NewGuid();

    public bool CanGoPreviousOverdue => OverduePage > 1;
    public bool CanGoNextOverdue => OverduePage < OverdueTotalPages;
    public string OverdueLabel => $"{OverdueCount} factura(s) vencida(s)";
    public bool ShowOverdueEmpty => !IsBusy && OverdueCount == 0;
    public bool HasCustomer => SelectedCustomer is not null;
    public bool HasStatement => Statement is not null;
    public bool ShowStatementEmpty => Statement is { Items.Count: 0 };
    public bool IsCollecting => Collecting is not null;
    public bool HasBanks => Banks.Count > 0;
    public string StatementTitle => Statement is { } s ? $"Estado de cuenta de {s.CustomerName}" : "Estado de cuenta";
    public string OutstandingLabel => Statement is { } s ? $"Saldo pendiente USD {s.Outstanding.ToString("N2", Ecuador)}" : string.Empty;
    public string CollectTitle => Collecting is { } item ? $"Cobrar {item.Number}" : "Registrar cobro";

    partial void OnSelectedCustomerChanged(CustomerItem? value) => _ = LoadStatementCommand.ExecuteAsync(null);

    /// <summary>Al corregir el monto desaparece el error anterior; se vuelve a validar al registrar.</summary>
    partial void OnAmountTextChanged(string value) => AmountError = null;

    partial void OnReferenceChanged(string value) => ReferenceError = null;

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        var customers = new List<CustomerItem>();
        for (var page = 1; page <= 20; page++)
        {
            var result = await _api.ListCustomersAsync(page, 100, null, true);
            customers.AddRange(result.Items);
            if (page >= result.TotalPages)
            {
                break;
            }
        }

        var previous = SelectedCustomer?.Id;
        Customers.Clear();
        foreach (var customer in customers.OrderBy(c => c.Name, StringComparer.CurrentCulture))
        {
            Customers.Add(customer);
        }

        await FetchOverdueAsync(CancellationToken.None);
        if (CanCollect)
        {
            await LoadBanksAsync();
        }

        if (Customers.FirstOrDefault(c => c.Id == previous) is { } kept)
        {
            if (!ReferenceEquals(kept, SelectedCustomer))
            {
                SelectedCustomer = kept;
            }
            else
            {
                await FetchStatementAsync(CancellationToken.None);
            }
        }
    });

    internal Task RefreshLiveAsync(CancellationToken ct) => RunAsync(async () =>
    {
        await FetchOverdueAsync(ct);
        await FetchStatementAsync(ct);
    });

    private async Task LoadBanksAsync()
    {
        BankError = null;
        try
        {
            var banks = await _api.ListCollectionBanksAsync();
            Banks.Clear();
            foreach (var bank in banks.Where(b => b.IsActive))
            {
                Banks.Add(bank);
            }

            SelectedBank = Banks.FirstOrDefault(b => b.Id == SelectedBank?.Id) ?? Banks.FirstOrDefault();
        }
        catch (ApiException)
        {
            Banks.Clear();
            BankError = "No tiene acceso a las cuentas bancarias de Tesorería; pida el permiso para registrar cobros.";
        }

        OnPropertyChanged(nameof(HasBanks));
    }

    private async Task FetchOverdueAsync(CancellationToken ct)
    {
        var result = await _api.ListSalesAsync(OverduePage, OverduePageSize, null, null, null, new SalesListFilter(OverdueOnly: true), ct);
        ct.ThrowIfCancellationRequested();
        Overdue.Clear();
        foreach (var sale in result.Items)
        {
            Overdue.Add(sale);
        }

        OverdueCount = result.TotalCount;
        OverdueTotalPages = Math.Max(1, result.TotalPages);
    }

    [RelayCommand]
    private Task NextOverduePageAsync()
    {
        if (!CanGoNextOverdue)
        {
            return Task.CompletedTask;
        }

        OverduePage++;
        return RunAsync(() => FetchOverdueAsync(CancellationToken.None));
    }

    [RelayCommand]
    private Task PreviousOverduePageAsync()
    {
        if (!CanGoPreviousOverdue)
        {
            return Task.CompletedTask;
        }

        OverduePage--;
        return RunAsync(() => FetchOverdueAsync(CancellationToken.None));
    }

    [RelayCommand]
    private Task LoadStatementAsync() => RunAsync(() => FetchStatementAsync(CancellationToken.None));

    private async Task FetchStatementAsync(CancellationToken ct)
    {
        var version = ++_statementVersion;
        if (SelectedCustomer is not { } customer)
        {
            ApplyStatement(null);
            return;
        }

        var statement = await _api.GetCustomerStatementAsync(customer.Id, ct);
        if (version == _statementVersion)
        {
            ApplyStatement(statement);
        }
    }

    private void ApplyStatement(CustomerStatement? statement)
    {
        Statement = statement;
        Items.Clear();
        Aging.Clear();
        if (statement is null)
        {
            CancelCollection();
            return;
        }

        foreach (var item in statement.Items)
        {
            Items.Add(item);
        }

        Aging.Add(new("Por vencer", statement.Aging.Current, false));
        Aging.Add(new("1 a 30 días", statement.Aging.Days1To30, true));
        Aging.Add(new("31 a 60 días", statement.Aging.Days31To60, true));
        Aging.Add(new("61 a 90 días", statement.Aging.Days61To90, true));
        Aging.Add(new("Más de 90 días", statement.Aging.Over90, true));
        if (Collecting is { } current)
        {
            // Mantiene el formulario con el saldo nuevo, o lo cierra si la factura ya quedó pagada.
            var refreshed = Items.FirstOrDefault(i => i.SaleId == current.SaleId);
            if (refreshed is null)
            {
                CancelCollection();
            }
            else
            {
                Collecting = refreshed;
            }
        }
    }

    /// <summary>Desde una factura vencida abre el estado de cuenta de su cliente.</summary>
    [RelayCommand]
    private void ShowCustomer(SaleResponse sale)
    {
        if (sale.CustomerId is { } id && Customers.FirstOrDefault(c => c.Id == id) is { } customer)
        {
            SelectedCustomer = customer;
            StatementRequested?.Invoke();
        }
    }

    [RelayCommand]
    private void OpenSaleDetail(Guid saleId) => OpenSale?.Invoke(saleId);

    [RelayCommand]
    private void StartCollection(ReceivableItem item)
    {
        Collecting = item;
        CollectionDate = null;
        AmountText = item.Amount.ToString("0.00", Ecuador);
        Reference = string.Empty;
        _collectionKey = Guid.NewGuid();
        ClearMessages();
    }

    [RelayCommand]
    private void CancelCollection()
    {
        Collecting = null;
        AmountText = string.Empty;
        Reference = string.Empty;
        AmountError = null;
        ReferenceError = null;
    }

    [RelayCommand]
    private async Task CollectAsync()
    {
        if (IsBusy || Collecting is not { } item)
        {
            return;
        }

        ClearMessages();
        var validAmount = TryParseAmount(AmountText, out var amount)
            && amount > 0m && decimal.Round(amount, 2) == amount;
        if (!validAmount)
        {
            AmountError = "Ingrese un valor mayor a cero, con hasta dos decimales, por ejemplo 74,35.";
        }
        else if (amount > item.Amount)
        {
            AmountError = $"El cobro no puede superar el saldo de USD {item.Amount.ToString("N2", Ecuador)}.";
        }

        if (SelectedBank is null)
        {
            BankError ??= "Elija la cuenta bancaria del depósito.";
        }

        if (string.IsNullOrWhiteSpace(Reference))
        {
            ReferenceError = "Ingrese la referencia del depósito o transferencia.";
        }

        if (AmountError is not null || SelectedBank is null || ReferenceError is not null)
        {
            return;
        }

        var date = CollectionDate is { } chosen ? DateOnly.FromDateTime(chosen) : EcuadorToday();
        await RunAsync(async () =>
        {
            var result = await _api.RegisterCollectionAsync(item.SaleId,
                new RegisterSaleCollection(_collectionKey, date, amount, SelectedBank!.Id, Reference.Trim()));
            CancelCollection();
            SuccessMessage = $"Cobro de USD {result.Amount.ToString("N2", Ecuador)} registrado en {item.Number}. "
                + $"Saldo pendiente USD {result.BalanceAfter.ToString("N2", Ecuador)}.";
            await FetchStatementAsync(CancellationToken.None);
            await FetchOverdueAsync(CancellationToken.None);
        });
    }

    private DateOnly EcuadorToday() => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(_time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil")).DateTime);

    private void ClearMessages()
    {
        ErrorMessage = null;
        SuccessMessage = null;
        AmountError = null;
        ReferenceError = null;
        if (HasBanks)
        {
            BankError = null;
        }
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowOverdueEmpty)));
        }
    }

    /// <summary>
    /// Lee el monto escrito por el usuario con coma decimal (74,35) o punto (74.35), sin separadores de miles,
    /// igual que el resto de formularios del sistema.
    /// </summary>
    internal static bool TryParseAmount(string? text, out decimal amount)
    {
        amount = 0m;
        var normalized = text?.Trim().Replace(',', '.');
        return !string.IsNullOrEmpty(normalized)
            && normalized.Count(c => c == '.') <= 1
            && decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }
}
