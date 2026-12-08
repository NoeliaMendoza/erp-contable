using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ERP.Frontend.Modules.Purchases.ViewModels;

public sealed partial class PayablesViewModel
{
    [ObservableProperty] public partial SupplierBalance? StatementSupplier { get; set; }
    [ObservableProperty] public partial DateTime? StatementDate { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviousStatementPage), nameof(HasNextStatementPage), nameof(StatementPages))]
    public partial SupplierStatement? Statement { get; set; }

    public int StatementPages => Math.Max(1, Statement?.Documents.TotalPages ?? 1);
    public bool HasPreviousStatementPage => Statement?.Documents.Page > 1;
    public bool HasNextStatementPage => Statement?.Documents.Page < StatementPages;

    [RelayCommand]
    private Task OpenStatementAsync(SupplierBalance? supplier)
    {
        if (IsBusy || !_canRead || supplier is null) return Task.CompletedTask;
        StatementSupplier = supplier;
        StatementDate = null;
        Statement = null;
        return LoadStatementAsync(1);
    }

    [RelayCommand] private Task RefreshStatementAsync() => LoadStatementAsync(1);
    [RelayCommand]
    private Task PreviousStatementAsync() => HasPreviousStatementPage
        ? LoadStatementAsync(Statement!.Documents.Page - 1)
        : Task.CompletedTask;
    [RelayCommand]
    private Task NextStatementAsync() => HasNextStatementPage
        ? LoadStatementAsync(Statement!.Documents.Page + 1)
        : Task.CompletedTask;

    [RelayCommand]
    private void CloseStatement()
    {
        if (IsBusy) return;
        StatementSupplier = null;
        Statement = null;
    }

    private Task LoadStatementAsync(int page)
    {
        if (IsBusy || StatementSupplier is not { } supplier) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            DateOnly? cutoff = StatementDate is { } selected ? DateOnly.FromDateTime(selected) : null;
            Statement = await _api.GetSupplierStatementAsync(supplier.SupplierId, cutoff, page, PageSize);
        });
    }
}
