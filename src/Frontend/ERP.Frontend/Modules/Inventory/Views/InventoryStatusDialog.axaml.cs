using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ERP.Frontend.Modules.Inventory.Views;

public partial class InventoryStatusDialog : Window
{
    public InventoryStatusDialog() => InitializeComponent();

    internal static async Task<bool> AskAsync(Control source, string title, string name, string action)
    {
        if (TopLevel.GetTopLevel(source) is not Window owner)
            return false;

        var dialog = new InventoryStatusDialog();
        dialog.DialogHeading.Text = title;
        dialog.DialogMessage.Text = name;
        dialog.ConfirmButton.Content = action;
        dialog.Opened += (_, _) => dialog.CancelButton.Focus();
        return await dialog.ShowDialog<bool>(owner);
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);

    private void Confirm(object? sender, RoutedEventArgs e) => Close(true);
}
