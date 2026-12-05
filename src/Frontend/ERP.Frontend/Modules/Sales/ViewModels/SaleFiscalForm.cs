using CommunityToolkit.Mvvm.ComponentModel;

namespace ERP.Frontend.Modules.Sales.ViewModels;

public sealed partial class SaleFiscalForm : ObservableObject
{
    public IReadOnlyList<string> EmissionOptions { get; } = ["Física (F)", "Electrónica (E)"];
    public IReadOnlyList<string> RelatedPartyOptions { get; } = ["Sí", "No"];

    [ObservableProperty] public partial DateTime? Date { get; set; }
    [ObservableProperty] public partial string? Emission { get; set; }
    [ObservableProperty] public partial string? RelatedParty { get; set; }
    [ObservableProperty] public partial string? Establishment { get; set; }
    [ObservableProperty] public partial string? EmissionPoint { get; set; }
    [ObservableProperty] public partial string? Sequential { get; set; }
    [ObservableProperty] public partial string? Authorization { get; set; }
    [ObservableProperty] public partial decimal? NotSubjectBase { get; set; }
    [ObservableProperty] public partial decimal? ZeroRateBase { get; set; }
    [ObservableProperty] public partial decimal? TaxedBase { get; set; }
    [ObservableProperty] public partial decimal? Vat { get; set; }
    [ObservableProperty] public partial string? PaymentMethodCodes { get; set; }

    internal SaleFiscalInput? Read()
    {
        if (Emission is null || !EmissionOptions.Contains(Emission) || RelatedParty is null || !RelatedPartyOptions.Contains(RelatedParty)
            || string.IsNullOrWhiteSpace(Establishment) || string.IsNullOrWhiteSpace(EmissionPoint)
            || string.IsNullOrWhiteSpace(Sequential) || string.IsNullOrWhiteSpace(Authorization)
            || NotSubjectBase is not { } notSubject || ZeroRateBase is not { } zeroRate || TaxedBase is not { } taxed
            || Vat is not { } vat || string.IsNullOrWhiteSpace(PaymentMethodCodes))
            return null;

        return new SaleFiscalInput("01", Emission == EmissionOptions[0] ? "F" : "E", Establishment.Trim(), EmissionPoint.Trim(),
            Sequential.Trim(), Authorization.Trim(), RelatedParty == RelatedPartyOptions[0], notSubject, zeroRate, taxed, vat,
            PaymentMethodCodes.Split(',', StringSplitOptions.TrimEntries));
    }
}
