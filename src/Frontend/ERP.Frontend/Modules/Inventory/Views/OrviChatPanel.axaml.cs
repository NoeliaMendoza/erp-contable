using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ERP.Frontend.Modules.Inventory.ViewModels;

namespace ERP.Frontend.Modules.Inventory.Views;

/// <summary>
/// Chat de Orvi. En la ventana principal flota en la esquina inferior derecha, encima de la página y fuera de su
/// desplazamiento: se adapta al alto de la ventana y el usuario puede arrastrarlo desde el encabezado.
/// Doble clic en el encabezado lo devuelve a la esquina.
/// </summary>
public partial class OrviChatPanel : UserControl
{
    private const double PanelWidth = 390;
    private const double MaxPanelHeight = 680;
    private const double InlineHeight = 600;
    private const double Gap = 16;

    private Canvas? _layer;
    private bool _movedByUser;
    private Point? _dragStart;
    private Point _dragOrigin;
    private LossPreventionViewModel? _model;

    public OrviChatPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Watch(DataContext as LossPreventionViewModel);
        DragHandle.PointerPressed += OnDragPressed;
        DragHandle.PointerMoved += OnDragMoved;
        DragHandle.PointerReleased += OnDragReleased;
        DragHandle.DoubleTapped += (_, _) =>
        {
            _movedByUser = false;
            Place();
        };
    }

    /// <summary>Muestra el chat dentro de un contenedor de la propia página (cuando no hay ventana principal).</summary>
    public void ShowIn(Panel host)
    {
        Release();
        Width = PanelWidth;
        Height = InlineHeight;
        host.Children.Add(this);
    }

    /// <summary>Hace flotar el chat sobre la capa de la ventana principal, anclado a la esquina inferior derecha.</summary>
    public void FloatOver(Canvas layer)
    {
        Release();
        _layer = layer;
        layer.Children.Add(this);
        layer.SizeChanged += OnLayerResized;
        Place();
    }

    /// <summary>Quita el chat de donde esté mostrado.</summary>
    public void Release()
    {
        if (_layer is not null)
        {
            _layer.SizeChanged -= OnLayerResized;
            _layer = null;
        }

        if (Parent is Panel parent)
            parent.Children.Remove(this);
    }

    private void OnLayerResized(object? sender, SizeChangedEventArgs e) => Place();

    private void Place()
    {
        if (_layer is null || _layer.Bounds.Width <= 0 || _layer.Bounds.Height <= 0)
            return;

        var area = _layer.Bounds.Size;
        Width = Math.Max(0, Math.Min(PanelWidth, area.Width - (2 * Gap)));
        Height = Math.Max(0, Math.Min(MaxPanelHeight, area.Height - (2 * Gap)));
        if (_movedByUser)
            MoveTo(Canvas.GetLeft(this), Canvas.GetTop(this));
        else
            MoveTo(area.Width - Width - Gap, area.Height - Height - Gap);
    }

    private void MoveTo(double left, double top)
    {
        if (_layer is null)
            return;

        var area = _layer.Bounds.Size;
        Canvas.SetLeft(this, Math.Clamp(left, 0, Math.Max(0, area.Width - Width)));
        Canvas.SetTop(this, Math.Clamp(top, 0, Math.Max(0, area.Height - Height)));
    }

    private void OnDragPressed(object? sender, PointerPressedEventArgs e)
    {
        // Los botones del encabezado (reiniciar, ocultar) siguen funcionando con normalidad.
        if (_layer is null || !e.GetCurrentPoint(DragHandle).Properties.IsLeftButtonPressed
            || (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null)
            return;

        _dragStart = e.GetPosition(_layer);
        _dragOrigin = new Point(Canvas.GetLeft(this), Canvas.GetTop(this));
        e.Pointer.Capture(DragHandle);
        e.Handled = true;
    }

    private void OnDragMoved(object? sender, PointerEventArgs e)
    {
        if (_layer is null || _dragStart is not { } start)
            return;

        var delta = e.GetPosition(_layer) - start;
        _movedByUser = true;
        MoveTo(_dragOrigin.X + delta.X, _dragOrigin.Y + delta.Y);
    }

    private void OnDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragStart = null;
        e.Pointer.Capture(null);
    }

    private void Watch(LossPreventionViewModel? model)
    {
        if (ReferenceEquals(model, _model))
            return;

        if (_model is not null)
            _model.Chat.Messages.CollectionChanged -= OnMessagesChanged;
        _model = model;
        if (_model is not null)
            _model.Chat.Messages.CollectionChanged += OnMessagesChanged;
    }

    // Cada mensaje nuevo de la conversación lleva el chat al final.
    private void OnMessagesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() => ChatScroll.ScrollToEnd(), DispatcherPriority.Background);
}
