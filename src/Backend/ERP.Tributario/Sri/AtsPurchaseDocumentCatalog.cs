namespace ERP.Tributario.Sri;

/// <summary>Reglas de las tablas 4 y 5 para los comprobantes de compra ordinarios implementados.</summary>
public static class AtsPurchaseDocumentCatalog
{
    private static readonly DateOnly InitialDate = new(2000, 1, 1);
    private static readonly Dictionary<string, (DateOnly From, DateOnly? Through, string[] DocumentTypes)> SupportRules = new(StringComparer.Ordinal)
    {
        ["00"] = (InitialDate, new DateOnly(2015, 2, 28), ["01", "02", "04", "05"]),
        ["01"] = (InitialDate, null, ["01", "03", "04", "05"]),
        ["02"] = (InitialDate, null, ["01", "02", "03", "04", "05"]),
        ["03"] = (InitialDate, null, ["01", "03", "04", "05"]),
        ["04"] = (InitialDate, null, ["01", "02", "03", "04", "05"]),
        ["05"] = (InitialDate, null, ["01", "02", "03", "04", "05"]),
        ["06"] = (InitialDate, null, ["01", "03", "04", "05"]),
        ["07"] = (InitialDate, null, ["01", "02", "03", "04", "05"]),
        ["08"] = (InitialDate, null, ["01", "02", "03", "04", "05"]),
        ["09"] = (InitialDate, null, ["01", "04", "05"]),
        ["14"] = (new DateOnly(2018, 1, 1), null, ["01", "02", "03", "04", "05"]),
        ["15"] = (new DateOnly(2020, 6, 1), null, ["01", "02", "03", "04", "05"]),
    };

    public static IReadOnlyList<AtsIssue> Validate(string? documentType, string? supportCode, DateOnly documentDate)
    {
        var issues = new List<AtsIssue>();
        var supportedType = documentType is "01" or "02" or "03" or "04" or "05";
        if (string.IsNullOrWhiteSpace(documentType))
            issues.Add(new("ats_purchase_document_type_missing", "error", "Falta el tipo de comprobante fiscal de la compra."));
        else if (!supportedType)
            issues.Add(new("ats_purchase_document_type_unsupported", "error", "El tipo de comprobante todavía no está habilitado para el ATS."));

        if (string.IsNullOrWhiteSpace(supportCode))
            issues.Add(new("ats_purchase_support_missing", "error", "Falta el código de sustento tributario del comprobante."));
        else if (!SupportRules.TryGetValue(supportCode, out var rule))
            issues.Add(new("ats_purchase_support_unsupported", "error", "El código de sustento no está habilitado para estos comprobantes."));
        else if (documentDate < rule.From || documentDate > rule.Through)
            issues.Add(new("ats_purchase_support_outside_validity", "error", "El código de sustento no está vigente en la fecha del comprobante."));
        else if (supportedType && !rule.DocumentTypes.Contains(documentType, StringComparer.Ordinal))
            issues.Add(new("ats_purchase_support_incompatible", "error", "El sustento tributario no admite ese tipo de comprobante."));

        return issues;
    }
}
