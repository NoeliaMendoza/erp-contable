namespace ERP.Modules.Platform.Contracts;

/// <summary>Trusted tenant issuer and active establishment data for a simulated electronic invoice.</summary>
public sealed record ElectronicInvoiceIssuer(
    Guid TaxpayerId,
    string Ruc,
    string LegalName,
    string? TradeName,
    bool KeepsAccounting,
    string? SpecialTaxpayerResolution,
    Guid EstablishmentId,
    string EstablishmentCode,
    string? EstablishmentAddress,
    Guid EmissionPointId,
    string EmissionPointCode);

/// <summary>
/// Resolves an issuer from the active tenant. Tenant identity always comes from the server-side
/// ITenantContext; callers may supply only selected establishment and emission-point IDs.
/// </summary>
public interface IElectronicInvoiceIssuerProvider
{
    Task<ElectronicInvoiceIssuer> ResolveAsync(Guid? establishmentId, Guid? emissionPointId,
        CancellationToken cancellationToken);
}
