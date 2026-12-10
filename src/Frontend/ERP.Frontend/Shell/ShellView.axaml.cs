using Avalonia.Controls;

namespace ERP.Frontend.Shell;

public partial class ShellView : UserControl
{
    public ShellView()
    {
        InitializeComponent();
        PageContent.PropertyChanged += (_, change) =>
        {
            if (change.Property == ContentControl.ContentProperty)
                PageScroll.Offset = default;
        };
    }
}
