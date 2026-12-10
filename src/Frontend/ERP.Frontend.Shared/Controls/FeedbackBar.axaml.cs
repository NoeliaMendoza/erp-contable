using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace ERP.Frontend.Shared.Controls;

/// <summary>Presenta carga, error recuperable y confirmación de una operación.</summary>
public partial class FeedbackBar : UserControl
{
    public static readonly StyledProperty<bool> IsBusyProperty =
        AvaloniaProperty.Register<FeedbackBar, bool>(nameof(IsBusy));

    public static readonly StyledProperty<string?> ErrorMessageProperty =
        AvaloniaProperty.Register<FeedbackBar, string?>(nameof(ErrorMessage));

    public static readonly StyledProperty<string?> SuccessMessageProperty =
        AvaloniaProperty.Register<FeedbackBar, string?>(nameof(SuccessMessage));

    public static readonly StyledProperty<ICommand?> RetryCommandProperty =
        AvaloniaProperty.Register<FeedbackBar, ICommand?>(nameof(RetryCommand));

    static FeedbackBar()
    {
        // Sin carga, error ni confirmación la barra se oculta sola: así no deja un hueco
        // (el espaciado del contenedor) aunque la vista no enlace IsVisible.
        IsVisibleProperty.OverrideMetadata<FeedbackBar>(new StyledPropertyMetadata<bool>(
            defaultValue: true,
            coerce: (sender, visible) => visible && ((FeedbackBar)sender).HasContent));
    }

    public FeedbackBar()
    {
        InitializeComponent();
        CoerceValue(IsVisibleProperty);
    }

    private bool HasContent => IsBusy || ErrorMessage is not null || SuccessMessage is not null;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsBusyProperty || change.Property == ErrorMessageProperty
            || change.Property == SuccessMessageProperty)
            CoerceValue(IsVisibleProperty);
    }

    public bool IsBusy
    {
        get => GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    public string? ErrorMessage
    {
        get => GetValue(ErrorMessageProperty);
        set => SetValue(ErrorMessageProperty, value);
    }

    public string? SuccessMessage
    {
        get => GetValue(SuccessMessageProperty);
        set => SetValue(SuccessMessageProperty, value);
    }

    public ICommand? RetryCommand
    {
        get => GetValue(RetryCommandProperty);
        set => SetValue(RetryCommandProperty, value);
    }
}
