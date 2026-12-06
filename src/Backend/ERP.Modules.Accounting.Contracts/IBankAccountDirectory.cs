namespace ERP.Modules.Accounting.Contracts;

/// <summary>Resuelve la cuenta contable de un banco habilitado en la empresa activa.</summary>
public interface IBankAccountDirectory
{
    Task<string> RequireActiveLedgerCodeAsync(Guid bankId, CancellationToken ct);
}
