using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Shell;

namespace ERP.Frontend.Modules.Inventory.Views;

public partial class LossPreventionView : UserControl
{
    private readonly OrviChatPanel _orvi = new();

    public LossPreventionView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<LossPreventionViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
        DataContextChanged += (_, _) => _orvi.DataContext = DataContext;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _orvi.DataContext = DataContext;
        // En la ventana principal Orvi flota en la esquina, fuera del desplazamiento de la página.
        if (this.FindAncestorOfType<ShellView>() is { } shell)
            _orvi.FloatOver(shell.FloatingLayer);
        else
            _orvi.ShowIn(OrviInlineHost);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _orvi.Release();
    }
}
