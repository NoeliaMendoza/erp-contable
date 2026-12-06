namespace ERP.Tributario.Sri;

public sealed record AtsIssue(string Code, string Severity, string Message);

public sealed record AtsSourceDocument(string Kind, Guid DocumentId, string? Number, DateOnly Date,
    decimal Total, decimal? Tax, IReadOnlyList<AtsIssue> Issues, string? CounterpartyAtsCode = null,
    decimal? IncomeTaxWithheld = null, decimal? VatWithheld = null, Guid? OriginDocumentId = null);

/// <summary>Consulta de solo lectura de los documentos de la empresa activa.</summary>
public interface IAtsDocumentSource
{
    Task<IReadOnlyList<AtsSourceDocument>> ListAsync(DateOnly from, DateOnly through, CancellationToken ct);
}
