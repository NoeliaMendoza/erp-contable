using System.Collections;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace ERP.Frontend.Modules.Accounting.Views;

/// <summary>Tabla de un estado financiero (balance general o estado de resultados) armada con sus filas.</summary>
public partial class StatementTable : UserControl
{
    public static readonly StyledProperty<IEnumerable?> RowsProperty =
        AvaloniaProperty.Register<StatementTable, IEnumerable?>(nameof(Rows));

    public static readonly StyledProperty<bool> ShowSubtotalsProperty =
        AvaloniaProperty.Register<StatementTable, bool>(nameof(ShowSubtotals));

    public static readonly StyledProperty<ICommand?> LedgerCommandProperty =
        AvaloniaProperty.Register<StatementTable, ICommand?>(nameof(LedgerCommand));

    public StatementTable() => InitializeComponent();

    public IEnumerable? Rows
    {
        get => GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    /// <summary>Muestra la columna Subtotal cuando el plan de cuentas separa la sección en grupos.</summary>
    public bool ShowSubtotals
    {
        get => GetValue(ShowSubtotalsProperty);
        set => SetValue(ShowSubtotalsProperty, value);
    }

    /// <summary>Abre el libro mayor de la cuenta de la fila; sin comando no se muestra el botón.</summary>
    public ICommand? LedgerCommand
    {
        get => GetValue(LedgerCommandProperty);
        set => SetValue(LedgerCommandProperty, value);
    }
}
