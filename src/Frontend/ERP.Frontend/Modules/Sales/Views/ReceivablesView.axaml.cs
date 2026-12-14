using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Sales.ViewModels;

namespace ERP.Frontend.Modules.Sales.Views;

public partial class ReceivablesView : UserControl
{
    private ReceivablesViewModel? _model;

    public ReceivablesView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<ReceivablesViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
        DataContextChanged += (_, _) =>
        {
            if (_model is not null)
            {
                _model.PropertyChanged -= OnModelChanged;
                _model.StatementRequested -= ShowStatement;
            }

            _model = DataContext as ReceivablesViewModel;
            if (_model is not null)
            {
                _model.PropertyChanged += OnModelChanged;
                _model.StatementRequested += ShowStatement;
            }
        };
    }

    // Lleva a la vista el formulario de cobro o el estado de cuenta pedido desde una factura vencida.
    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReceivablesViewModel.Collecting) && _model?.Collecting is not null)
        {
            Dispatcher.UIThread.Post(() => CollectionForm.BringIntoView(), DispatcherPriority.Background);
        }
    }

    private void ShowStatement() =>
        Dispatcher.UIThread.Post(() => StatementPanel.BringIntoView(), DispatcherPriority.Background);
}
