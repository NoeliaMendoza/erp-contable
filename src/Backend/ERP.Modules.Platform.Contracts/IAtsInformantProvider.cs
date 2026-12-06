namespace ERP.Modules.Platform.Contracts;

public sealed record AtsInformant(string Ruc, string LegalName, DateOnly ValidFrom, IReadOnlyList<string> ActiveEstablishments);

public interface IAtsInformantProvider
{
    Task<IReadOnlyList<AtsInformant>> ListAsync(CancellationToken ct);
}

public interface IAtsExportAudit
{
    Task RecordAsync(DateOnly month, string ruc, string normativeVersion, string sha256, CancellationToken ct);
}
