using CommunityToolkit.Mvvm.ComponentModel;

namespace ERP.Frontend.Modules.Purchases.ViewModels;

public sealed partial class PurchaseFiscalForm : ObservableObject
{
    public PurchaseWithholdingForm IncomeWithholding { get; } = new("renta (AIR)", "Base (USD)");
    public PurchaseWithholdingForm VatWithholding { get; } = new("IVA", "IVA sujeto a retención (USD)");
    [ObservableProperty] public partial DateTime? RegistrationDate { get; set; }
    [ObservableProperty] public partial DateTime? IssueDate { get; set; }
    [ObservableProperty] public partial string? DocumentType { get; set; }
    [ObservableProperty] public partial string? SupportCode { get; set; }
    [ObservableProperty] public partial string? Establishment { get; set; }
    [ObservableProperty] public partial string? EmissionPoint { get; set; }
    [ObservableProperty] public partial string? Sequential { get; set; }
    [ObservableProperty] public partial string? Authorization { get; set; }
    [ObservableProperty] public partial decimal? NotSubjectBase { get; set; }
    [ObservableProperty] public partial decimal? ZeroRateBase { get; set; }
    [ObservableProperty] public partial decimal? TaxedBase { get; set; }
    [ObservableProperty] public partial decimal? ExemptBase { get; set; }
    [ObservableProperty] public partial decimal? Ice { get; set; }
    [ObservableProperty] public partial decimal? Vat { get; set; }
    [ObservableProperty] public partial decimal? DocumentTotal { get; set; }
    [ObservableProperty] public partial string? PaymentMethodCodes { get; set; }
    public IReadOnlyList<string> YesNoOptions { get; } = ["Sí", "No"];
    [ObservableProperty] public partial bool IncludeAtsClassification { get; set; }
    [ObservableProperty] public partial string? RelatedParty { get; set; }
    [ObservableProperty] public partial string? ResidentPayment { get; set; }
    [ObservableProperty] public partial bool WithholdingsComplete { get; set; }

    public void SetDefaultDate(DateOnly date)
    {
        IssueDate = date.ToDateTime(TimeOnly.MinValue);
        RegistrationDate = date.ToDateTime(TimeOnly.MinValue);
    }

    internal PurchaseFiscalRequest? Read(PurchaseWithholdingInput? incomeWithholding, PurchaseWithholdingInput? vatWithholding)
    {
        if (IssueDate is not { } date || string.IsNullOrWhiteSpace(DocumentType) || string.IsNullOrWhiteSpace(SupportCode)
            || string.IsNullOrWhiteSpace(Establishment) || string.IsNullOrWhiteSpace(EmissionPoint)
            || string.IsNullOrWhiteSpace(Sequential) || string.IsNullOrWhiteSpace(Authorization)
            || NotSubjectBase is not { } notSubject || ZeroRateBase is not { } zeroRate || TaxedBase is not { } taxed
            || ExemptBase is not { } exempt || Ice is not { } ice || Vat is not { } vat || DocumentTotal is not { } total)
            return null;

        if (IncludeAtsClassification && (RelatedParty is null || ResidentPayment is null))
            return null;

        var classification = IncludeAtsClassification
            ? new PurchaseAtsClassificationInput(RelatedParty == YesNoOptions[0], ResidentPayment == YesNoOptions[0], WithholdingsComplete)
            : null;
        return new PurchaseFiscalRequest(DocumentType.Trim(), SupportCode.Trim(), DateOnly.FromDateTime(date),
            Establishment.Trim(), EmissionPoint.Trim(), Sequential.Trim(), Authorization.Trim(),
            notSubject, zeroRate, taxed, exempt, ice, vat, total,
            string.IsNullOrWhiteSpace(PaymentMethodCodes) ? [] : PaymentMethodCodes.Split(',', StringSplitOptions.TrimEntries),
            incomeWithholding, vatWithholding, classification);
    }
}
