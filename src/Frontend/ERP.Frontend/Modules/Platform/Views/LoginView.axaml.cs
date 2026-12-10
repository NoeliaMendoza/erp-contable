using Avalonia.Controls;

namespace ERP.Frontend.Modules.Platform.Views;

public partial class LoginView : UserControl
{
    public LoginView()
    {
        InitializeComponent();
        Loaded += (_, _) => EmailField.Focus();
    }
}
