using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ERP.Frontend.Modules.Purchases.ViewModels;

public sealed partial class PurchaseWithholdingForm(string taxLabel, string basisLabel) : ObservableObject
{
    public string RegisterLabel => $"Registrar retención de {taxLabel}";
    public string CodeLabel => $"Código de {taxLabel}";
    public string BasisLabel => basisLabel;
    public ObservableCollection<PurchaseWithholdingLineInput> Lines { get; } = [];

    [ObservableProperty] public partial bool Include { get; set; }
    [ObservableProperty] public partial DateTime? IssueDate { get; set; }
    [ObservableProperty] public partial string? Establishment { get; set; }
    [ObservableProperty] public partial string? EmissionPoint { get; set; }
    [ObservableProperty] public partial string? Sequential { get; set; }
    [ObservableProperty] public partial string? Authorization { get; set; }
    [ObservableProperty] public partial string? Code { get; set; }
    [ObservableProperty] public partial decimal? Basis { get; set; }
    [ObservableProperty] public partial decimal? Rate { get; set; }
    [ObservableProperty] public partial decimal? Amount { get; set; }
    [ObservableProperty] public partial string? LineError { get; set; }

    [RelayCommand]
    private void AddLine()
    {
        if (string.IsNullOrWhiteSpace(Code) || Basis is not > 0 || Rate is not > 0 || Amount is not > 0)
        {
            LineError = "Indique el código, la base, el porcentaje y el valor retenido.";
            return;
        }

        Lines.Add(new PurchaseWithholdingLineInput(Code.Trim(), Basis.Value, Rate.Value, Amount.Value));
        Code = null;
        Basis = Rate = Amount = null;
        LineError = null;
    }

    [RelayCommand]
    private void RemoveLine(PurchaseWithholdingLineInput? line)
    {
        if (line is not null) Lines.Remove(line);
    }

    internal PurchaseWithholdingInput? Read()
    {
        if (IssueDate is not { } date || string.IsNullOrWhiteSpace(Establishment) || string.IsNullOrWhiteSpace(EmissionPoint)
            || string.IsNullOrWhiteSpace(Sequential) || string.IsNullOrWhiteSpace(Authorization) || Lines.Count == 0
            || !string.IsNullOrWhiteSpace(Code) || Basis.HasValue || Rate.HasValue || Amount.HasValue)
            return null;

        return new PurchaseWithholdingInput(DateOnly.FromDateTime(date), Establishment.Trim(), EmissionPoint.Trim(),
            Sequential.Trim(), Authorization.Trim(), Lines.ToArray());
    }
}
