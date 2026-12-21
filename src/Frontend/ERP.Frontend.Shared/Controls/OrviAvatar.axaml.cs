using Avalonia;
using Avalonia.Controls;

namespace ERP.Frontend.Shared.Controls;

/// <summary>Imagen de Orvi, el asistente anti-pérdidas, dibujada en vectores.</summary>
public partial class OrviAvatar : UserControl
{
    public static readonly StyledProperty<bool> ShowBackgroundProperty =
        AvaloniaProperty.Register<OrviAvatar, bool>(nameof(ShowBackground), true);

    public OrviAvatar() => InitializeComponent();

    /// <summary>Muestra el círculo de fondo (desactívelo sobre fondos de color).</summary>
    public bool ShowBackground
    {
        get => GetValue(ShowBackgroundProperty);
        set => SetValue(ShowBackgroundProperty, value);
    }
}
