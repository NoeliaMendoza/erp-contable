using ERP.Tributario.Identification;

namespace ERP.Tributario.Sri;

/// <summary>Tabla 2 del catálogo ATS del SRI para las identificaciones disponibles en el ERP.</summary>
public static class AtsIdentificationCatalog
{
    private static readonly DateOnly ValidFrom = new(2000, 1, 1);

    public static string? FindCode(EcuadorIdentificationSubject subject, string? sourceCode, DateOnly documentDate)
    {
        if (documentDate < ValidFrom) return null;
        return (subject, sourceCode) switch
        {
            (EcuadorIdentificationSubject.Supplier, EcuadorIdentificationCatalog.RucCode) => "01",
            (EcuadorIdentificationSubject.Supplier, EcuadorIdentificationCatalog.CedulaCode) => "02",
            (EcuadorIdentificationSubject.Supplier, EcuadorIdentificationCatalog.PassportCode or EcuadorIdentificationCatalog.ForeignIdentificationCode) => "03",
            (EcuadorIdentificationSubject.Customer, EcuadorIdentificationCatalog.RucCode) => "04",
            (EcuadorIdentificationSubject.Customer, EcuadorIdentificationCatalog.CedulaCode) => "05",
            (EcuadorIdentificationSubject.Customer, EcuadorIdentificationCatalog.PassportCode or EcuadorIdentificationCatalog.ForeignIdentificationCode) => "06",
            (EcuadorIdentificationSubject.Customer, EcuadorIdentificationCatalog.FinalConsumerCode) => "07",
            _ => null,
        };
    }
}
