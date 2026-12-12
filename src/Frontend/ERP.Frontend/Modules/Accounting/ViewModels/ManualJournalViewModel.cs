using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

/// <summary>Línea editable del borrador de asiento manual.</summary>
public sealed partial class ManualJournalLineDraft : ObservableObject
{
    private readonly Action _onChanged;

    public ManualJournalLineDraft(Action onChanged) => _onChanged = onChanged;

    [ObservableProperty]
    public partial AccountItem? SelectedAccount { get; set; }

    [ObservableProperty]
    public partial string AccountCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DebitText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CreditText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Memo { get; set; }

    [ObservableProperty]
    public partial CostCenterChoice? SelectedCenter { get; set; }

    public bool CanAssignCenter => SelectedAccount is null || SelectedAccount.Kind is "Income" or "Expense";

    partial void OnSelectedCenterChanged(CostCenterChoice? value) => _onChanged();

    partial void OnSelectedAccountChanged(AccountItem? value)
    {
        if (value is not null)
        {
            AccountCode = value.Code;
        }

        if (!CanAssignCenter) { SelectedCenter = null; }
        OnPropertyChanged(nameof(CanAssignCenter));

        _onChanged();
    }

    partial void OnAccountCodeChanged(string value) => _onChanged();

    partial void OnDebitTextChanged(string value) => _onChanged();

    partial void OnCreditTextChanged(string value) => _onChanged();

    public bool TryGetAmounts(out decimal debit, out decimal credit, out string? error)
    {
        credit = 0m;
        if (!TryParseAmount(DebitText, out debit))
        {
            error = "Indique un importe válido en Debe sin separadores de miles (use punto o coma decimal, máximo 2 decimales).";
            return false;
        }

        if (!TryParseAmount(CreditText, out credit))
        {
            error = "Indique un importe válido en Haber sin separadores de miles (use punto o coma decimal, máximo 2 decimales).";
            return false;
        }

        if ((debit > 0m) == (credit > 0m))
        {
            error = "Cada línea debe tener un importe positivo en Debe o en Haber, no en ambos ni en cero.";
            return false;
        }

        error = null;
        return true;
    }

    public static bool TryParseAmount(string? text, out decimal amount)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            amount = 0m;
            return true;
        }

        var trimmed = text.Trim();
        if (!IsValidUnambiguousAmount(trimmed))
        {
            amount = 0m;
            return false;
        }

        var normalized = trimmed.Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount)
            && amount >= 0m
            && decimal.Round(amount, 2) == amount;
    }

    private static bool IsValidUnambiguousAmount(string value)
    {
        // Formato inequívoco: dígitos enteros y opcionalmente un único separador '.' o ',' con 1 o 2
        // decimales, sin separadores de miles, espacios ni signos.
        var separatorIndex = -1;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch is '.' or ',')
            {
                if (separatorIndex >= 0 || i == 0 || i == value.Length - 1)
                {
                    return false;
                }

                separatorIndex = i;
            }
            else if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return separatorIndex < 0 || value.Length - separatorIndex - 1 <= 2;
    }
}

/// <summary>
/// Pantalla de contabilización de asientos manuales (#36). Mantiene un <see cref="OperationId"/>
/// estable mientras el usuario reintenta el mismo borrador y solo genera uno nuevo al iniciar
/// explícitamente otro asiento. Los asientos contabilizados no se editan ni borran.
/// </summary>
public sealed partial class ManualJournalViewModel : ViewModelBase
{
    private const int SelectorPageSize = 100;

    private readonly ManualJournalApi _api;
    private readonly AccountingApi _accounts;
    private readonly TimeProvider _time;
    private readonly BudgetApi? _costCentersApi;

    public ManualJournalViewModel(
        ManualJournalApi api,
        AccountingApi accounts,
        SessionState session,
        TimeProvider? time = null,
        BudgetApi? costCentersApi = null)
    {
        _api = api;
        _accounts = accounts;
        _time = time ?? TimeProvider.System;
        _costCentersApi = costCentersApi;
        CanReadCenters = costCentersApi is not null && session.Can("accounting.cost-centers.read");
        CanPost = session.Can("accounting.entries.post");
        CanReadAccounts = session.Can("accounting.accounts.read");
        ResetDraft();
        if (CanReadAccounts)
        {
            _ = LoadAccountsCommand.ExecuteAsync(null);
        }
        else if (CanReadCenters)
        {
            _ = LoadCentersCommand.ExecuteAsync(null);
        }
    }

    public bool CanPost { get; }

    public bool CanReadAccounts { get; }
    public bool CanReadCenters { get; }
    public ObservableCollection<CostCenterChoice> CostCenters { get; } = [];

    public ObservableCollection<AccountItem> SelectableAccounts { get; } = [];

    public ObservableCollection<ManualJournalLineDraft> Lines { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OperationLabel))]
    public partial Guid OperationId { get; set; }

    [ObservableProperty]
    public partial DateTime? AccountingDate { get; set; }

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? DateError { get; set; }

    [ObservableProperty]
    public partial string? DescriptionError { get; set; }

    [ObservableProperty]
    public partial string? LinesError { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastPosted))]
    public partial ManualJournalEntryResult? LastPosted { get; set; }

    public bool HasLastPosted => LastPosted is not null;

    public string OperationLabel => $"Identificador de operación (reintento idempotente): {OperationId:D}";

    public decimal TotalDebit => Lines.Sum(l => ManualJournalLineDraft.TryParseAmount(l.DebitText, out var d) ? d : 0m);

    public decimal TotalCredit => Lines.Sum(l => ManualJournalLineDraft.TryParseAmount(l.CreditText, out var c) ? c : 0m);

    public bool HasInvalidAmounts => Lines.Any(l =>
        !ManualJournalLineDraft.TryParseAmount(l.DebitText, out _)
        || !ManualJournalLineDraft.TryParseAmount(l.CreditText, out _));

    public bool IsBalanced => !HasInvalidAmounts && TotalDebit > 0m && TotalDebit == TotalCredit;

    public string TotalDebitLabel => TotalDebit.ToString("N2", CultureInfo.CurrentCulture);

    public string TotalCreditLabel => TotalCredit.ToString("N2", CultureInfo.CurrentCulture);

    public string BalanceSummaryLabel
    {
        get
        {
            if (HasInvalidAmounts)
            {
                return "Revise el formato numérico: use punto o coma decimal con hasta 2 decimales y sin separadores de miles.";
            }

            var diff = TotalDebit - TotalCredit;
            if (TotalDebit == 0m && TotalCredit == 0m)
            {
                return "Ingrese al menos dos líneas cuadradas (Debe = Haber).";
            }

            return diff == 0m
                ? $"Partida doble cuadrada: {TotalDebitLabel}"
                : $"Descuadre actual: Debe {TotalDebitLabel} vs Haber {TotalCreditLabel} (diferencia {Math.Abs(diff).ToString("N2", CultureInfo.CurrentCulture)})";
        }
    }

    [RelayCommand]
    private async Task LoadAccountsAsync()
    {
        if (!CanReadAccounts || IsBusy)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var all = new List<AccountItem>();
            var page = 1;
            PagedResult<AccountItem> current;
            do
            {
                current = await _accounts.ListAsync(page++, SelectorPageSize, null, true);
                all.AddRange(current.Items);
            }
            while (page <= current.TotalPages);

            SelectableAccounts.Clear();
            foreach (var account in all.Where(a => a.IsActive && a.AllowsPosting).OrderBy(a => a.Code, AccountCodeComparer.Instance))
            {
                SelectableAccounts.Add(account);
            }

            if (CanReadCenters) { await FetchCentersAsync(); }
        });
    }

    [RelayCommand]
    private async Task LoadCentersAsync()
    {
        if (!CanReadCenters || IsBusy) { return; }
        await RunAsync(FetchCentersAsync);
    }

    private async Task FetchCentersAsync()
    {
        var all = new List<CostCenterChoice> { new(null, "Sin centro") };
        var page = 1;
        PagedResult<CostCenterItem> result;
        do
        {
            result = await _costCentersApi!.CentersAsync(page++, SelectorPageSize, null, true);
            all.AddRange(result.Items.Select(c => new CostCenterChoice(c.Id, c.Display)));
        } while (page <= result.TotalPages);
        CostCenters.Clear();
        foreach (var choice in all) { CostCenters.Add(choice); }
    }

    [RelayCommand]
    private void AddLine()
    {
        LinesError = null;
        Lines.Add(new ManualJournalLineDraft(NotifyTotalsChanged));
        NotifyTotalsChanged();
    }

    [RelayCommand]
    private void RemoveLine(ManualJournalLineDraft? line)
    {
        if (line is null)
        {
            return;
        }

        if (Lines.Count <= 2)
        {
            LinesError = "El asiento manual requiere al menos dos líneas.";
            return;
        }

        LinesError = null;
        Lines.Remove(line);
        NotifyTotalsChanged();
    }

    [RelayCommand]
    private void NewEntry()
    {
        ResetDraft();
        SuccessMessage = null;
        ErrorMessage = null;
    }

    [RelayCommand]
    private async Task PostAsync()
    {
        if (!CanPost || IsBusy)
        {
            return;
        }

        DateError = null;
        DescriptionError = null;
        LinesError = null;
        SuccessMessage = null;

        if (AccountingDate is not { } dateValue)
        {
            DateError = "Indique la fecha contable del asiento.";
            return;
        }

        var trimmedDescription = Description?.Trim() ?? string.Empty;
        if (trimmedDescription.Length is 0 or > 300)
        {
            DescriptionError = "Indique una descripción entre 1 y 300 caracteres.";
            return;
        }

        if (Lines.Count < 2)
        {
            LinesError = "El asiento manual requiere al menos dos líneas.";
            return;
        }

        var payloadLines = new List<CreateManualJournalLinePayload>(Lines.Count);
        decimal totalDebit = 0m;
        decimal totalCredit = 0m;
        for (var i = 0; i < Lines.Count; i++)
        {
            var line = Lines[i];
            var code = (line.SelectedAccount?.Code ?? line.AccountCode)?.Trim() ?? string.Empty;
            if (code.Length == 0)
            {
                LinesError = $"Seleccione la cuenta contable de la línea {i + 1}.";
                return;
            }

            if (!line.TryGetAmounts(out var debit, out var credit, out var lineError))
            {
                LinesError = $"Línea {i + 1}: {lineError}";
                return;
            }

            totalDebit += debit;
            totalCredit += credit;
            payloadLines.Add(new CreateManualJournalLinePayload(
                code,
                debit,
                credit,
                string.IsNullOrWhiteSpace(line.Memo) ? null : line.Memo.Trim(), line.SelectedCenter?.Id));
        }

        if (totalDebit != totalCredit || totalDebit <= 0m)
        {
            LinesError = $"Partida doble incumplida: Debe {totalDebit:N2} debe ser igual a Haber {totalCredit:N2} y mayor a cero.";
            return;
        }

        var payload = new CreateManualJournalEntryPayload(
            OperationId,
            DateOnly.FromDateTime(dateValue),
            trimmedDescription,
            payloadLines);

        await RunAsync(async () =>
        {
            var result = await _api.CreateAsync(payload);
            LastPosted = result;
            SuccessMessage = result.AlreadyProcessed
                ? $"El asiento manual ya existía para esta operación y se confirmó sin duplicar ({result.Entry.TotalLabel})."
                : $"Asiento manual contabilizado por {result.Entry.TotalLabel} ({result.Entry.SourceLabel}).";
        });
    }

    private void ResetDraft()
    {
        OperationId = Guid.CreateVersion7();
        var today = AccountingClock.EcuadorToday(_time);
        AccountingDate = new DateTime(today.Year, today.Month, today.Day);
        Description = string.Empty;
        DateError = null;
        DescriptionError = null;
        LinesError = null;
        LastPosted = null;
        Lines.Clear();
        Lines.Add(new ManualJournalLineDraft(NotifyTotalsChanged));
        Lines.Add(new ManualJournalLineDraft(NotifyTotalsChanged));
        NotifyTotalsChanged();
    }

    private void NotifyTotalsChanged()
    {
        OnPropertyChanged(nameof(HasInvalidAmounts));
        OnPropertyChanged(nameof(TotalDebit));
        OnPropertyChanged(nameof(TotalCredit));
        OnPropertyChanged(nameof(IsBalanced));
        OnPropertyChanged(nameof(TotalDebitLabel));
        OnPropertyChanged(nameof(TotalCreditLabel));
        OnPropertyChanged(nameof(BalanceSummaryLabel));
    }
}
