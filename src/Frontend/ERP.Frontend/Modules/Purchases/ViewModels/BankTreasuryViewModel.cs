using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Purchases.ViewModels;

public sealed partial class BankTreasuryViewModel : ViewModelBase
{
    internal const int MaxCsvLength = 256_000;
    private const string Pending = "Pendientes";
    private const string Reconciled = "Conciliadas";
    private const string Discarded = "Descartadas";
    private readonly BankTreasuryApi _api;
    private string? _previewedCsv;
    private (DateOnly From, DateOnly To)? _period;

    public BankTreasuryViewModel(BankTreasuryApi api)
    {
        _api = api;
        _ = LoadBanksCommand.ExecuteAsync(null);
    }

    public ObservableCollection<PurchaseBankAccount> Banks { get; } = [];
    public IReadOnlyList<string> MovementStatuses { get; } = [Pending, Reconciled, Discarded];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanImport))]
    public partial PurchaseBankAccount? SelectedBank { get; set; }
    [ObservableProperty] public partial string BankName { get; set; } = string.Empty;
    [ObservableProperty] public partial string LastFour { get; set; } = string.Empty;
    [ObservableProperty] public partial string LedgerCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string? SuccessMessage { get; set; }
    [ObservableProperty] public partial string? FileName { get; set; }
    [ObservableProperty] public partial DateTime? PeriodFrom { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    [ObservableProperty] public partial DateTime? PeriodTo { get; set; } = DateTime.Today;
    [ObservableProperty] public partial BankReconciliationSummary? Summary { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<TreasuryAccountBalance>? AccountBalances { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanImport))]
    public partial StatementPreview? Preview { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSuggest), nameof(CanDiscard), nameof(CanSearchCollections))]
    public partial BankMovement? SelectedMovement { get; set; }
    [ObservableProperty] public partial PendingBankPayment? SelectedPayment { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSuggest), nameof(CanDiscard), nameof(ShowingPending), nameof(CanSearchCollections))]
    public partial string MovementStatus { get; set; } = Pending;
    [ObservableProperty] public partial string DiscardReason { get; set; } = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PaymentListTitle))]
    public partial bool ShowingSuggestions { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGoBackMovements), nameof(CanGoForwardMovements), nameof(MovementPages))]
    public partial PagedResult<BankMovement>? Movements { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGoBackPayments), nameof(CanGoForwardPayments), nameof(PaymentPages))]
    public partial PagedResult<PendingBankPayment>? Payments { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(JournalPages), nameof(CanGoBackJournal), nameof(CanGoForwardJournal))]
    public partial PagedResult<BankJournalCandidate>? JournalCandidates { get; private set; }
    [ObservableProperty] public partial BankJournalCandidate? SelectedJournalLine { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CollectionPages), nameof(CanGoBackCollections), nameof(CanGoForwardCollections))]
    public partial PagedResult<BankCollectionCandidate>? CollectionCandidates { get; private set; }
    [ObservableProperty] public partial BankCollectionCandidate? SelectedCollection { get; set; }

    public bool CanImport => SelectedBank?.IsActive == true
        && Preview is { AcceptedRows.Count: > 0 } && Preview.Issues.All(issue => issue.Code != "bank_statement_row_invalid");
    public int MovementPages => Math.Max(1, Movements?.TotalPages ?? 1);
    public int PaymentPages => Math.Max(1, Payments?.TotalPages ?? 1);
    public bool CanGoBackMovements => Movements?.Page > 1;
    public bool CanGoForwardMovements => Movements?.Page < MovementPages;
    public bool CanGoBackPayments => Payments?.Page > 1;
    public bool CanGoForwardPayments => Payments?.Page < PaymentPages;
    public bool ShowingPending => MovementStatus == Pending;
    public bool CanSuggest => ShowingPending && SelectedMovement is { Amount: < 0 };
    public bool CanDiscard => ShowingPending && SelectedMovement is { ReconciledAtUtc: null, DiscardedAtUtc: null };
    public int JournalPages => Math.Max(1, JournalCandidates?.TotalPages ?? 1);
    public bool CanGoBackJournal => JournalCandidates?.Page > 1;
    public bool CanGoForwardJournal => JournalCandidates?.Page < JournalPages;
    public bool CanSearchCollections => CanDiscard && SelectedMovement is { Amount: > 0 };
    public int CollectionPages => Math.Max(1, CollectionCandidates?.TotalPages ?? 1);
    public bool CanGoBackCollections => CollectionCandidates?.Page > 1;
    public bool CanGoForwardCollections => CollectionCandidates?.Page < CollectionPages;
    public string PaymentListTitle => ShowingSuggestions ? "Transferencias sugeridas" : "Transferencias pendientes";

    partial void OnSelectedMovementChanged(BankMovement? value)
    {
        SelectedPayment = null;
        SelectedJournalLine = null;
        JournalCandidates = null;
        SelectedCollection = null;
        CollectionCandidates = null;
        DiscardReason = string.Empty;
        if (!ShowingSuggestions) return;
        ShowingSuggestions = false;
        Payments = null;
    }

    partial void OnSelectedBankChanged(PurchaseBankAccount? value)
    {
        ResetPreview();
        Movements = null;
        Payments = null;
        Summary = null;
        SelectedMovement = null;
        SelectedPayment = null;
        if (value is not null && !IsBusy) _ = RefreshCommand.ExecuteAsync(null);
    }

    partial void OnMovementStatusChanged(string value)
    {
        SelectedMovement = null;
        Movements = null;
        if (SelectedBank is not null && !IsBusy) _ = RefreshCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private Task LoadBanksAsync() => IsBusy ? Task.CompletedTask : RunAsync(async () =>
    {
        var selectedId = SelectedBank?.Id;
        var banks = await _api.ListBanksAsync();
        Banks.Clear();
        foreach (var bank in banks) Banks.Add(bank);
        SelectedBank = banks.FirstOrDefault(bank => bank.Id == selectedId) ?? (banks.Count > 0 ? banks[0] : null);
        if (SelectedBank is { } selected) await RefreshListsAsync(selected.Id, 1, 1);
    });

    [RelayCommand]
    private Task CreateBankAsync()
    {
        if (IsBusy) return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(BankName) || LastFour.Trim().Length != 4 || string.IsNullOrWhiteSpace(LedgerCode))
        {
            ErrorMessage = "Indique el nombre, los últimos cuatro dígitos y el código contable.";
            return Task.CompletedTask;
        }
        SuccessMessage = null;
        return RunAsync(async () =>
        {
            var bank = await _api.CreateBankAsync(new CreatePurchaseBankAccount(BankName, LastFour, LedgerCode));
            Banks.Add(bank);
            SelectedBank = bank;
            BankName = LastFour = LedgerCode = string.Empty;
            SuccessMessage = "Cuenta bancaria registrada.";
            await RefreshListsAsync(bank.Id, 1, 1);
        });
    }

    public Task PreviewFileAsync(string fileName, string csv)
    {
        if (IsBusy || SelectedBank is not { IsActive: true } bank) return Task.CompletedTask;
        ResetPreview();
        SuccessMessage = null;
        if (csv.Length > MaxCsvLength)
        {
            ErrorMessage = "El extracto supera el límite de 256 000 caracteres.";
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            var preview = await _api.PreviewAsync(bank.Id, csv);
            _previewedCsv = csv;
            FileName = fileName;
            Preview = preview;
        });
    }

    [RelayCommand]
    private Task ImportAsync()
    {
        if (IsBusy || !CanImport || SelectedBank is not { } bank || _previewedCsv is not { } csv) return Task.CompletedTask;
        SuccessMessage = null;
        return RunAsync(async () =>
        {
            var result = await _api.ImportAsync(bank.Id, csv);
            ResetPreview();
            SuccessMessage = $"Movimientos importados: {result.ImportedCount}. Duplicados omitidos: {result.DuplicateCount}.";
            MovementStatus = Pending;
            await RefreshListsAsync(bank.Id, 1, 1);
        });
    }

    [RelayCommand]
    private Task MatchAsync()
    {
        if (IsBusy || !ShowingPending || SelectedBank is not { } bank
            || SelectedMovement is not { } movement || SelectedPayment is not { } payment) return Task.CompletedTask;
        SuccessMessage = null;
        return RunAsync(async () =>
        {
            await _api.MatchAsync(bank.Id, movement.Id, payment.Id);
            SuccessMessage = $"Movimiento {movement.Reference} conciliado con el pago de {payment.PurchaseNumber}.";
            await RefreshListsAsync(bank.Id, 1, 1);
        });
    }

    [RelayCommand]
    private Task DiscardAsync()
    {
        if (IsBusy || !CanDiscard || SelectedBank is not { } bank || SelectedMovement is not { } movement)
            return Task.CompletedTask;
        var reason = DiscardReason.Trim();
        if (reason.Length is 0 or > 250)
        {
            ErrorMessage = "Indique un motivo de hasta 250 caracteres.";
            return Task.CompletedTask;
        }

        SuccessMessage = null;
        return RunAsync(async () =>
        {
            await _api.DiscardAsync(bank.Id, movement.Id, reason);
            SuccessMessage = $"Movimiento {movement.Reference} descartado.";
            await RefreshListsAsync(bank.Id, 1, 1);
        });
    }

    [RelayCommand] private Task RefreshAsync() => RefreshAsync(1, 1);
    [RelayCommand] private Task PreviousMovementAsync() => RefreshAsync((Movements?.Page ?? 1) - 1, Payments?.Page ?? 1);
    [RelayCommand] private Task NextMovementAsync() => RefreshAsync((Movements?.Page ?? 1) + 1, Payments?.Page ?? 1);
    [RelayCommand] private Task PreviousPaymentAsync() => LoadPaymentsAsync((Payments?.Page ?? 1) - 1, ShowingSuggestions);
    [RelayCommand] private Task NextPaymentAsync() => LoadPaymentsAsync((Payments?.Page ?? 1) + 1, ShowingSuggestions);
    [RelayCommand] private Task ShowAllPaymentsAsync() => LoadPaymentsAsync(1, false);
    [RelayCommand] private Task SuggestPaymentsAsync() => LoadPaymentsAsync(1, true);
    [RelayCommand] private Task SearchJournalAsync() => LoadJournalAsync(1);
    [RelayCommand] private Task PreviousJournalAsync() => LoadJournalAsync((JournalCandidates?.Page ?? 1) - 1);
    [RelayCommand] private Task NextJournalAsync() => LoadJournalAsync((JournalCandidates?.Page ?? 1) + 1);
    [RelayCommand] private Task SearchCollectionsAsync() => LoadCollectionsAsync(1);
    [RelayCommand] private Task PreviousCollectionAsync() => LoadCollectionsAsync((CollectionCandidates?.Page ?? 1) - 1);
    [RelayCommand] private Task NextCollectionAsync() => LoadCollectionsAsync((CollectionCandidates?.Page ?? 1) + 1);

    private Task LoadCollectionsAsync(int page)
    {
        if (IsBusy || page < 1 || !CanSearchCollections || SelectedBank is not { } bank || SelectedMovement is not { } movement)
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var candidates = await _api.ListCollectionCandidatesAsync(bank.Id, movement.Id, page);
            if (SelectedBank?.Id != bank.Id || SelectedMovement?.Id != movement.Id || !CanSearchCollections) return;
            SelectedCollection = null;
            CollectionCandidates = candidates;
        });
    }

    [RelayCommand]
    private Task MatchCollectionAsync()
    {
        if (IsBusy || !CanSearchCollections || SelectedBank is not { } bank || SelectedMovement is not { } movement
            || SelectedCollection is not { } collection) return Task.CompletedTask;
        SuccessMessage = null;
        return RunAsync(async () =>
        {
            await _api.MatchCollectionAsync(bank.Id, movement.Id, collection.Id);
            SuccessMessage = $"Movimiento {movement.Reference} conciliado con el cobro {collection.Reference}.";
            await RefreshListsAsync(bank.Id, 1, 1);
        });
    }

    private Task LoadJournalAsync(int page)
    {
        if (IsBusy || page < 1 || !CanDiscard || SelectedBank is not { } bank || SelectedMovement is not { } movement)
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var candidates = await _api.ListJournalCandidatesAsync(bank.Id, movement.Id, page);
            if (SelectedBank?.Id != bank.Id || SelectedMovement?.Id != movement.Id || !CanDiscard) return;
            SelectedJournalLine = null;
            JournalCandidates = candidates;
        });
    }

    [RelayCommand]
    private Task MatchJournalAsync()
    {
        if (IsBusy || !CanDiscard || SelectedBank is not { } bank || SelectedMovement is not { } movement
            || SelectedJournalLine is not { } line) return Task.CompletedTask;
        SuccessMessage = null;
        return RunAsync(async () =>
        {
            await _api.MatchJournalLineAsync(bank.Id, movement.Id, line.JournalEntryId, line.LineNumber);
            SuccessMessage = $"Movimiento {movement.Reference} conciliado con la línea {line.LineNumber} del asiento.";
            await RefreshListsAsync(bank.Id, 1, 1);
        });
    }

    [RelayCommand]
    private Task ApplyPeriodAsync()
    {
        if (IsBusy) return Task.CompletedTask;
        if (PeriodFrom is not { } from || PeriodTo is not { } to || from.Date > to.Date)
        {
            ErrorMessage = "Indique una fecha inicial y una fecha final en orden.";
            return Task.CompletedTask;
        }

        return RunAsync(async () =>
        {
            _period = (DateOnly.FromDateTime(from), DateOnly.FromDateTime(to));
            Summary = null;
            AccountBalances = null;
            SelectedMovement = null;
            Movements = null;
            if (SelectedBank is { } bank)
                await RefreshListsAsync(bank.Id, 1, 1);
            else
                AccountBalances = await _api.ListBalancesAsync(_period.Value.To);
        });
    }

    private Task LoadPaymentsAsync(int page, bool suggest)
    {
        if (IsBusy || SelectedBank is not { } bank || page < 1 || (suggest && !CanSuggest)) return Task.CompletedTask;
        var movementId = suggest ? SelectedMovement?.Id : null;
        return RunAsync(async () =>
        {
            var payments = await _api.ListPaymentsAsync(bank.Id, page, movementId);
            if (SelectedBank?.Id != bank.Id || (suggest && (!CanSuggest || SelectedMovement?.Id != movementId))) return;
            SelectedPayment = null;
            ShowingSuggestions = suggest;
            Payments = payments;
        });
    }

    private Task RefreshAsync(int movementPage, int paymentPage) =>
        IsBusy || SelectedBank is not { } bank || movementPage < 1 || paymentPage < 1
            ? Task.CompletedTask
            : RunAsync(() => RefreshListsAsync(bank.Id, movementPage, paymentPage));

    private async Task RefreshListsAsync(Guid bankId, int movementPage, int paymentPage)
    {
        var movements = _api.ListMovementsAsync(bankId, movementPage, MovementStatus == Reconciled, _period,
            discarded: MovementStatus == Discarded);
        var payments = _api.ListPaymentsAsync(bankId, paymentPage);
        await Task.WhenAll(movements, payments);
        SelectedMovement = null;
        SelectedPayment = null;
        Movements = await movements;
        Payments = await payments;
        if (_period is { } period)
        {
            AccountBalances = await _api.ListBalancesAsync(period.To);
            Summary = await _api.GetSummaryAsync(bankId, period.From, period.To);
        }
    }

    private void ResetPreview()
    {
        _previewedCsv = null;
        FileName = null;
        Preview = null;
    }
}
