using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Purchases.ViewModels;

public sealed partial class PayablesViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private readonly PurchasesApi _api;
    private readonly bool _canRead;

    public PayablesViewModel(PurchasesApi api, SessionState session)
    {
        _api = api;
        _canRead = session.Can("purchases.documents.read");
        CanPay = session.Can("treasury.payments.register");
        _ = LoadCommand.ExecuteAsync(null);
    }

    public bool CanPay { get; }
    public ObservableCollection<SupplierBalance> Suppliers { get; } = [];
    public ObservableCollection<PayableDocument> Documents { get; } = [];
    public ObservableCollection<PurchaseBankAccount> Banks { get; } = [];

    [ObservableProperty] public partial SupplierBalance? SupplierFilter { get; set; }
    [ObservableProperty] public partial PayableDocument? Paying { get; set; }
    [ObservableProperty] public partial string AmountText { get; set; } = string.Empty;
    [ObservableProperty] public partial DateTime? PaymentDate { get; set; }
    [ObservableProperty] public partial bool IsBankTransfer { get; set; }
    [ObservableProperty] public partial PurchaseBankAccount? SelectedBank { get; set; }
    [ObservableProperty] public partial string? PaymentReference { get; set; }
    [ObservableProperty] public partial string? SuccessMessage { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEditPayment)), NotifyPropertyChangedFor(nameof(PaymentActionLabel))]
    public partial RegisterPurchasePayment? PendingRequest { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreviousSupplierPage)), NotifyPropertyChangedFor(nameof(HasNextSupplierPage))]
    public partial int SupplierPage { get; set; } = 1;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNextSupplierPage))]
    public partial int SupplierPages { get; set; } = 1;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreviousDocumentPage)), NotifyPropertyChangedFor(nameof(HasNextDocumentPage))]
    public partial int DocumentPage { get; set; } = 1;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNextDocumentPage))]
    public partial int DocumentPages { get; set; } = 1;

    public bool HasPreviousSupplierPage => SupplierPage > 1;
    public bool HasNextSupplierPage => SupplierPage < SupplierPages;
    public bool HasPreviousDocumentPage => DocumentPage > 1;
    public bool HasNextDocumentPage => DocumentPage < DocumentPages;
    public bool CanEditPayment => PendingRequest is null;
    public string PaymentActionLabel => CanEditPayment ? "Registrar pago" : "Reintentar pago";

    [RelayCommand] private Task PreviousSuppliersAsync() => PageSuppliersAsync(-1);
    [RelayCommand] private Task NextSuppliersAsync() => PageSuppliersAsync(1);
    [RelayCommand] private Task PreviousDocumentsAsync() => PageDocumentsAsync(-1);
    [RelayCommand] private Task NextDocumentsAsync() => PageDocumentsAsync(1);

    [RelayCommand]
    private Task LoadAsync() => IsBusy || !_canRead ? Task.CompletedTask : RunAsync(LoadListsAsync);

    private async Task LoadListsAsync()
    {
        var supplierTask = _api.ListSupplierBalancesAsync(SupplierPage, PageSize, includeSettled: true);
        var documentTask = _api.ListPayableDocumentsAsync(DocumentPage, PageSize, SupplierFilter?.SupplierId);
        await Task.WhenAll(supplierTask, documentTask);
        var suppliers = await supplierTask;
        var documents = await documentTask;

        SupplierPages = Math.Max(1, suppliers.TotalPages);
        if (SupplierPage > SupplierPages)
        {
            SupplierPage = SupplierPages;
            suppliers = await _api.ListSupplierBalancesAsync(SupplierPage, PageSize, includeSettled: true);
        }
        DocumentPages = Math.Max(1, documents.TotalPages);
        if (DocumentPage > DocumentPages)
        {
            DocumentPage = DocumentPages;
            documents = await _api.ListPayableDocumentsAsync(DocumentPage, PageSize, SupplierFilter?.SupplierId);
        }

        Suppliers.Clear();
        foreach (var supplier in suppliers.Items) Suppliers.Add(supplier);
        Documents.Clear();
        foreach (var document in documents.Items) Documents.Add(document);
    }

    [RelayCommand]
    private Task FilterBySupplierAsync(SupplierBalance? supplier)
    {
        if (IsBusy) return Task.CompletedTask;
        SupplierFilter = supplier;
        DocumentPage = 1;
        return LoadAsync();
    }

    private Task PageSuppliersAsync(int offset)
    {
        if (IsBusy || SupplierPage + offset < 1 || SupplierPage + offset > SupplierPages) return Task.CompletedTask;
        SupplierPage += offset;
        return LoadAsync();
    }

    private Task PageDocumentsAsync(int offset)
    {
        if (IsBusy || DocumentPage + offset < 1 || DocumentPage + offset > DocumentPages) return Task.CompletedTask;
        DocumentPage += offset;
        return LoadAsync();
    }

    [RelayCommand]
    private void BeginPayment(PayableDocument? document)
    {
        if (IsBusy || !CanPay || !CanEditPayment || document is null || !Documents.Contains(document)) return;
        Paying = document;
        AmountText = document.Balance.ToString("0.00", CultureInfo.CurrentCulture);
        PaymentDate = null;
        IsBankTransfer = false;
        SelectedBank = null;
        PaymentReference = null;
        ErrorMessage = SuccessMessage = null;
    }

    partial void OnIsBankTransferChanged(bool value)
    {
        if (value && CanPay) _ = LoadBanksCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private Task LoadBanksAsync()
    {
        if (IsBusy || !CanPay) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var selectedId = SelectedBank?.Id;
            var banks = await _api.ListPaymentBanksAsync();
            Banks.Clear();
            foreach (var bank in banks) Banks.Add(bank);
            SelectedBank = banks.SingleOrDefault(bank => bank.Id == selectedId)
                ?? (banks.Count == 1 ? banks[0] : null);
        });
    }

    [RelayCommand]
    private void CancelPayment()
    {
        if (IsBusy || !CanEditPayment) return;
        Paying = null;
        ErrorMessage = null;
    }

    [RelayCommand]
    private Task SubmitPaymentAsync()
    {
        if (IsBusy || !CanPay || Paying is not { } document) return Task.CompletedTask;
        var payment = PendingRequest ?? ReadPayment(document);
        return payment is null ? Task.CompletedTask : RunAsync(() => PostPaymentAsync(document, payment));
    }

    private RegisterPurchasePayment? ReadPayment(PayableDocument document)
    {
        const NumberStyles styles = NumberStyles.Number & ~NumberStyles.AllowThousands;
        if (!decimal.TryParse(AmountText, styles, CultureInfo.CurrentCulture, out var amount)
            || amount <= 0m || decimal.Round(amount, 2) != amount || amount > document.Balance)
        {
            ErrorMessage = "Ingrese un monto positivo, con hasta dos decimales y dentro del saldo pendiente.";
            return null;
        }

        DateOnly? date = PaymentDate is { } selected ? DateOnly.FromDateTime(selected) : null;
        if (date < document.PurchaseDate)
        {
            ErrorMessage = "La fecha del pago no puede ser anterior a la compra.";
            return null;
        }

        if (!IsBankTransfer)
            return new RegisterPurchasePayment(Guid.NewGuid(), amount, date, Reference: PaymentReference?.Trim());

        if (SelectedBank is not { } bank || string.IsNullOrWhiteSpace(PaymentReference))
        {
            ErrorMessage = "Seleccione la cuenta de origen e indique la referencia de la transferencia.";
            return null;
        }

        return new RegisterPurchasePayment(Guid.NewGuid(), amount, date, "BankTransfer", bank.Id, PaymentReference.Trim());
    }

    private async Task PostPaymentAsync(PayableDocument document, RegisterPurchasePayment payment)
    {
        PendingRequest = payment;
        PurchasePayment registered;
        try
        {
            registered = await _api.RegisterPaymentAsync(document.Id, payment);
        }
        catch (ApiException ex) when ((int)ex.Status < 500 && ex.Status != HttpStatusCode.RequestTimeout)
        {
            PendingRequest = null;
            throw;
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "La respuesta del pago quedó pendiente. Pulse Reintentar pago para consultar el resultado con la misma clave.";
            return;
        }

        PendingRequest = null;
        Paying = null;
        SuccessMessage = $"Pago registrado por USD {registered.Amount:0.00}. Saldo del documento: USD {registered.BalanceAfter:0.00}.";
        await LoadListsAsync();
    }
}
