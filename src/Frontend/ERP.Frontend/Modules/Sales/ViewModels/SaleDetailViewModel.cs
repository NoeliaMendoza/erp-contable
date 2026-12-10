using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Sales.ViewModels;

public sealed partial class SaleDetailViewModel : ViewModelBase
{
    private readonly SalesApi _api;
    private readonly Guid _saleId;
    private readonly Action _back;

    public SaleDetailViewModel(SalesApi api, Guid saleId, Action back, string backLabel = "Volver a Inicio")
    {
        BackLabel = backLabel;
        _api = api;
        _saleId = saleId;
        _back = back;
        _ = LoadCommand.ExecuteAsync(null);
    }

    public string BackLabel { get; }

    [ObservableProperty] public partial SaleResponse? Sale { get; set; }

    [RelayCommand] private void Back() => _back();

    [RelayCommand]
    private Task LoadAsync(CancellationToken ct) => RunAsync(async () => Sale = await _api.GetAsync(_saleId, ct));
}
