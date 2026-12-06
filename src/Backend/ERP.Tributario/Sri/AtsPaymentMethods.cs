namespace ERP.Tributario.Sri;

/// <summary>Vigencias de las formas de pago y cobro de la tabla 13 del catálogo ATS.</summary>
public static class AtsPaymentMethods
{
    private static readonly DateOnly OriginalStart = new(2013, 1, 1);
    private static readonly DateOnly LegacyEnd = new(2016, 8, 31);
    private static readonly DateOnly May2016 = new(2016, 5, 1);
    private static readonly DateOnly June2016 = new(2016, 6, 1);
    private static readonly DateOnly LowerThresholdStart = new(2023, 12, 20);

    public static bool IsValid(string code, DateOnly date) => code switch
    {
        "01" or "15" => date >= OriginalStart,
        "02" or "03" or "04" or "05" or "06" or "07" or "08" or "09" or "10" or "11" or "12" or "13" or "14"
            => date >= OriginalStart && date <= LegacyEnd,
        "16" or "17" or "18" => date >= May2016,
        "19" or "20" or "21" => date >= June2016,
        _ => false,
    };

    public static AtsIssue? ValidatePurchase(IReadOnlyList<string> codes, DateOnly date, decimal documentTotal)
    {
        if (codes.Count == 0 && RequiresPurchasePaymentMethods(date, documentTotal))
            return new AtsIssue("ats_purchase_payment_method_missing", "error", "Falta la forma de pago requerida por el total del comprobante.");
        if (codes.Any(code => !IsValid(code, date)))
            return new AtsIssue("ats_purchase_payment_method_invalid", "error", "Una forma de pago no está vigente en la fecha del comprobante.");
        if (codes.Distinct(StringComparer.Ordinal).Count() != codes.Count)
            return new AtsIssue("ats_purchase_payment_method_duplicate", "error", "No repita los códigos de forma de pago.");
        return null;
    }

    public static bool RequiresPurchasePaymentMethods(DateOnly date, decimal documentTotal) =>
        documentTotal > (date >= LowerThresholdStart ? 500m : 1000m);
}
