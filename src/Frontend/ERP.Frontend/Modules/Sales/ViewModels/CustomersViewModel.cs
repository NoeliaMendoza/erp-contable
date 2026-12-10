using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Sales.ViewModels;

public sealed record CustomerPriceListOption(Guid? Id, string Label);

public sealed partial class CustomersViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private static readonly CustomerPriceListOption NoPriceList = new(null, "Sin lista de precios");
    private readonly SalesApi _api;
    private readonly InventoryApi? _inventory;

    public CustomersViewModel(SalesApi api, SessionState session, InventoryApi? inventory = null)
    {
        _api = api;
        _inventory = inventory;
        CanWrite = session.Can("sales.customers.write");
        CanReadPriceLists = inventory is not null && session.Can("inventory.pricelists.read");
        FormType = IdentificationOption.All[0];
        FormPriceList = NoPriceList;
        PriceLists.Add(NoPriceList);
        _ = InitializeAsync();
    }

    public bool CanWrite { get; }

    public bool CanReadPriceLists { get; }

    public IReadOnlyList<IdentificationOption> IdentificationTypes => IdentificationOption.All;

    public ObservableCollection<CustomerItem> Customers { get; } = [];

    public ObservableCollection<CustomerPriceListOption> PriceLists { get; } = [];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial bool IncludeInactive { get; set; }
    [ObservableProperty] public partial int Page { get; set; } = 1;
    [ObservableProperty] public partial int TotalPages { get; set; } = 1;
    [ObservableProperty] public partial int TotalCount { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle))]
    public partial CustomerItem? Editing { get; set; }
    [ObservableProperty] public partial IdentificationOption FormType { get; set; }
    [ObservableProperty] public partial CustomerPriceListOption FormPriceList { get; set; }
    [ObservableProperty] public partial string IdentificationNumber { get; set; } = string.Empty;
    [ObservableProperty] public partial string Name { get; set; } = string.Empty;
    [ObservableProperty] public partial string? Email { get; set; }
    [ObservableProperty] public partial string? Phone { get; set; }
    [ObservableProperty] public partial string? Address { get; set; }
    [ObservableProperty] public partial string? IdentificationNumberError { get; set; }
    [ObservableProperty] public partial string? NameError { get; set; }
    [ObservableProperty] public partial string? EmailError { get; set; }
    [ObservableProperty] public partial string? PhoneError { get; set; }
    [ObservableProperty] public partial string? AddressError { get; set; }
    [ObservableProperty] public partial string? SuccessMessage { get; set; }
    [ObservableProperty] public partial CustomerItem? PendingToggle { get; set; }

    partial void OnIncludeInactiveChanged(bool value) => _ = SearchNowCommand.ExecuteAsync(null);

    public string FormTitle => Editing is null ? "Nuevo cliente" : $"Editar {Editing.Name}";
    public bool IsEmpty => TotalCount == 0 && !IsBusy && ErrorMessage is null;
    public string PageLabel => $"Página {Page} de {Math.Max(TotalPages, 1)}";
    public bool CanGoPrevious => !IsBusy && Page > 1;
    public bool CanGoNext => !IsBusy && Page < Math.Max(TotalPages, 1);

    private async Task InitializeAsync()
    {
        if (CanReadPriceLists && _inventory is not null)
        {
            await RunAsync(async () =>
            {
                var lists = await _inventory.ListPriceListsAsync(1, 100, null, isActive: true);
                foreach (var item in lists.Items)
                {
                    PriceLists.Add(new CustomerPriceListOption(item.Id, $"{item.Name} ({item.Code})"));
                }
            });
        }

        await LoadAsync();
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            var result = await _api.ListCustomersAsync(Page, PageSize, Search, IncludeInactive ? null : true);
            Customers.Clear();
            foreach (var customer in result.Items)
            {
                Customers.Add(customer);
            }

            TotalCount = result.TotalCount;
            TotalPages = result.TotalPages;
        });
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        ClearErrors();
        if (string.IsNullOrWhiteSpace(IdentificationNumber))
        {
            IdentificationNumberError = "Ingrese el número de identificación.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            NameError = "Ingrese el nombre.";
            return;
        }

        await RunAsync(async () =>
        {
            var request = new SaveCustomer(FormType.Value, IdentificationNumber, Name, Email, Phone, Address, FormPriceList?.Id);
            var saved = Editing is null
                ? await _api.CreateCustomerAsync(request)
                : await _api.UpdateCustomerAsync(Editing.Id, request);
            SuccessMessage = Editing is null
                ? $"Cliente {saved.Name} creado."
                : $"Cliente {saved.Name} actualizado.";
            NewCustomer();
            await LoadAsync();
        });
    }

    [RelayCommand]
    private void NewCustomer()
    {
        Editing = null;
        FormType = IdentificationOption.All[0];
        FormPriceList = NoPriceList;
        IdentificationNumber = string.Empty;
        Name = string.Empty;
        Email = null;
        Phone = null;
        Address = null;
        ClearErrors();
        SuccessMessage = null;
    }

    [RelayCommand]
    private void Edit(CustomerItem customer)
    {
        Editing = customer;
        FormType = IdentificationOption.All.SingleOrDefault(t => t.Value == customer.IdentificationType)
            ?? IdentificationOption.All[0];
        FormPriceList = customer.PriceListId is null
            ? NoPriceList
            : PriceLists.FirstOrDefault(p => p.Id == customer.PriceListId)
                ?? new CustomerPriceListOption(customer.PriceListId, customer.PriceListLabel);
        IdentificationNumber = customer.IdentificationNumber;
        Name = customer.Name;
        Email = customer.Email;
        Phone = customer.Phone;
        Address = customer.Address;
        ClearErrors();
    }

    [RelayCommand]
    private async Task ConfirmToggleAsync(CustomerItem? customer)
    {
        if (customer is null)
        {
            return;
        }

        PendingToggle = customer;
        await RunAsync(async () =>
        {
            await _api.SetCustomerStatusAsync(PendingToggle.Id, !PendingToggle.IsActive);
            PendingToggle = null;
            await LoadAsync();
        });
    }

    [RelayCommand]
    private void CancelToggle() => PendingToggle = null;

    [RelayCommand]
    private async Task PreviousAsync()
    {
        if (CanGoPrevious)
        {
            Page--;
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task NextAsync()
    {
        if (CanGoNext)
        {
            Page++;
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task SearchNowAsync()
    {
        Page = 1;
        await LoadAsync();
    }

    [RelayCommand]
    private async Task ClearSearchAsync()
    {
        Search = null;
        Page = 1;
        await LoadAsync();
    }

    private void ClearErrors()
    {
        IdentificationNumberError = null;
        NameError = null;
        EmailError = null;
        PhoneError = null;
        AddressError = null;
    }
}
