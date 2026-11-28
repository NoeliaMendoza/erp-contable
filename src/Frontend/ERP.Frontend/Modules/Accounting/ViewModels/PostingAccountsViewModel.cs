using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

/// <summary>
/// «Cuentas por operación» (ACC-04): qué cuenta del plan usa cada función contable de la empresa
/// activa. No crea cuentas: el selector solo ofrece cuentas existentes que admiten movimientos.
/// El servidor vuelve a validar permisos, empresa y estado de la cuenta.
/// </summary>
public sealed partial class PostingAccountsViewModel : ViewModelBase
{
    /// <summary>Páginas completas del plan para el selector, respetando el máximo del contrato.</summary>
    private const int SelectorPageSize = 100;

    private readonly PostingAccountsApi _api;
    private readonly AccountingApi _accounts;

    public PostingAccountsViewModel(PostingAccountsApi api, AccountingApi accounts, SessionState session)
    {
        _api = api;
        _accounts = accounts;
        CanWrite = session.Can("accounting.posting-map.write");
        _ = LoadCommand.ExecuteAsync(null);
    }

    public bool CanWrite { get; }

    /// <summary>Las ocho funciones, configuradas o no.</summary>
    public ObservableCollection<PostingAccountItem> Functions { get; } = [];

    /// <summary>Cuentas del plan que admiten movimientos y están activas (todas las páginas).</summary>
    public ObservableCollection<AccountItem> Selectable { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle))]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    public partial PostingAccountItem? Editing { get; set; }

    [ObservableProperty]
    public partial AccountItem? FormAccount { get; set; }

    [ObservableProperty]
    public partial string? AccountError { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    [ObservableProperty]
    public partial PostingAccountItem? PendingRemoval { get; set; }

    public bool IsEditing => Editing is not null;

    public string FormTitle => Editing is { } editing
        ? $"Cuenta para «{editing.FunctionLabel}»"
        : "Seleccione una función para configurarla";

    /// <summary>Resumen honesto: una función sin cuenta utilizable bloquea las operaciones que la usan.</summary>
    public string ReadinessLabel
    {
        get
        {
            var usable = Functions.Count(f => f.IsUsable);
            return Functions.Count == 0
                ? string.Empty
                : $"{usable} de {Functions.Count} funciones listas para contabilizar.";
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var items = await _api.ListAsync();
            Functions.Clear();
            foreach (var item in items)
            {
                Functions.Add(item);
            }

            if (CanWrite)
            {
                // El selector cubre TODAS las cuentas disponibles: se recorren las páginas del
                // listado existente, sin endpoint nuevo ni pageSize fuera del contrato.
                var all = new List<AccountItem>();
                var page = 1;
                PagedResult<AccountItem> current;
                do
                {
                    current = await _accounts.ListAsync(page++, SelectorPageSize, null, true);
                    all.AddRange(current.Items);
                }
                while (page <= current.TotalPages);

                var code = FormAccount?.Code;
                Selectable.Clear();
                foreach (var account in all.Where(a => a.AllowsPosting && a.IsActive))
                {
                    Selectable.Add(account);
                }

                FormAccount = Selectable.FirstOrDefault(a => a.Code == code);
            }
        });

        OnPropertyChanged(nameof(ReadinessLabel));
    }

    [RelayCommand]
    private void Edit(PostingAccountItem item)
    {
        if (!CanWrite || IsBusy)
        {
            return;
        }

        Editing = item;
        // Una cuenta asignada que dejó de admitir movimientos no está en el selector: queda sin
        // preselección para que el cambio sea explícito.
        FormAccount = Selectable.FirstOrDefault(a => a.Code == item.AccountCode);
        ClearMessages();
    }

    [RelayCommand]
    private void CancelEdit()
    {
        if (!IsBusy)
        {
            Editing = null;
            FormAccount = null;
            ClearMessages();
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanWrite || IsBusy || Editing is not { } editing)
        {
            return;
        }

        ClearMessages();
        if (FormAccount is not { } account)
        {
            AccountError = "Seleccione la cuenta del plan.";
            return;
        }

        await RunAsync(async () =>
        {
            var saved = await _api.AssignAsync(editing.Function, account.Code);
            SuccessMessage = $"«{saved.FunctionLabel}» usará la cuenta {saved.AccountCode}.";
            Editing = null;
            FormAccount = null;
        });

        if (ErrorMessage is null)
        {
            await LoadAsync();
        }
    }

    [RelayCommand]
    private void AskRemoval(PostingAccountItem item)
    {
        if (CanWrite && !IsBusy && item.IsConfigured)
        {
            PendingRemoval = item;
        }
    }

    [RelayCommand]
    private void CancelRemoval()
    {
        if (!IsBusy)
        {
            PendingRemoval = null;
        }
    }

    [RelayCommand]
    private async Task ConfirmRemovalAsync()
    {
        if (!CanWrite || IsBusy || PendingRemoval is not { } item)
        {
            return;
        }

        ClearMessages();
        await RunAsync(async () =>
        {
            var removed = await _api.RemoveAsync(item.Function);
            PendingRemoval = null;
            Editing = null;
            FormAccount = null;
            SuccessMessage = $"«{removed.FunctionLabel}» quedó sin cuenta configurada. "
                + "Los asientos ya contabilizados no cambian.";
        });

        if (ErrorMessage is null)
        {
            await LoadAsync();
        }
    }

    private void ClearMessages()
    {
        ErrorMessage = null;
        SuccessMessage = null;
        AccountError = null;
    }
}
