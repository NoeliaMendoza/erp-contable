using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Accounting.Services;

/// <summary>
/// Configuración «función contable → cuenta» de la empresa activa (ACC-04, primera parte de #36).
/// Implementa el contrato <see cref="IPostingAccountMap"/> que consumirán Ventas y Compras, y además
/// las operaciones de la pantalla «Cuentas por operación» (consultar, asignar, cambiar y quitar).
/// </summary>
/// <remarks>
/// La empresa sale del <see cref="ITenantContext"/> confiable y todas las consultas van dentro de la
/// transacción con contexto RLS, de modo que una empresa nunca ve ni asigna cuentas de otra.
/// Cambiar la configuración afecta solo a las operaciones nuevas: los asientos ya contabilizados
/// conservan su propio <c>account_id</c>/<c>account_code</c> y un reintento idempotente devuelve el
/// asiento original sin volver a consultar este mapeo.
/// </remarks>
public sealed class PostingAccountMapService(
    AccountingDbContext db, ITenantContext tenant, TimeProvider clock, SharedTenantTransactionContext sharedTransaction)
    : IPostingAccountMap
{
    /// <summary>Las ocho funciones del contrato, en el orden del enum.</summary>
    public static readonly IReadOnlyList<PostingAccountFunction> AllFunctions = Enum.GetValues<PostingAccountFunction>();

    /// <summary>Fila de configuración con los datos vigentes de la cuenta asignada.</summary>
    private sealed record ConfiguredAccount(
        PostingAccountFunction Function, Guid AccountId, string Code, string Name,
        bool IsActive, bool AllowsPosting, DateTimeOffset UpdatedAtUtc)
    {
        public bool IsUsable => IsActive && AllowsPosting;
    }

    public Task<PostingAccountSet> ResolveAsync(
        IReadOnlyCollection<PostingAccountFunction> functions, CancellationToken cancellationToken)
    {
        PostingAccountFunction[] requested = functions is null ? [] : [.. functions.Distinct()];
        if (requested.Length == 0)
        {
            // Una operación que no necesita cuentas no tiene nada que resolver ni nada que fallar.
            return Task.FromResult(new PostingAccountSet(new Dictionary<PostingAccountFunction, string>()));
        }

        return db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var configured = await ReadAsync(requested, ct);
            var missing = requested.Where(f => !configured.ContainsKey(f)).ToArray();
            var unusable = requested.Where(f => configured.TryGetValue(f, out var row) && !row.IsUsable).ToArray();
            if (missing.Length > 0 || unusable.Length > 0)
            {
                throw NotConfigured(missing, unusable, configured);
            }

            return new PostingAccountSet(requested.ToDictionary(f => f, f => configured[f].Code));
        }, cancellationToken);
    }

    public Task<IReadOnlyList<PostingAccountAssignment>> GetAllAsync(CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var configured = await ReadAsync(AllFunctions, ct);
            return (IReadOnlyList<PostingAccountAssignment>)AllFunctions
                .Select(function => configured.TryGetValue(function, out var row)
                    ? new PostingAccountAssignment(function, row.Code, row.Name, row.IsUsable)
                    : new PostingAccountAssignment(function, null, null, false))
                .ToList();
        }, cancellationToken);

    /// <summary>Estado de las ocho funciones para la pantalla y la API. No falla por configuración incompleta.</summary>
    public Task<IReadOnlyList<PostingAccountResponse>> ListAsync(CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var configured = await ReadAsync(AllFunctions, ct);
            return (IReadOnlyList<PostingAccountResponse>)AllFunctions
                .Select(function => configured.TryGetValue(function, out var row)
                    ? new PostingAccountResponse(function.ToString(), row.AccountId, row.Code, row.Name,
                        row.IsActive, row.AllowsPosting, row.IsUsable, row.UpdatedAtUtc)
                    : new PostingAccountResponse(function.ToString(), null, null, null, null, null, false, null))
                .ToList();
        }, cancellationToken);

    /// <summary>
    /// Asigna o cambia la cuenta de una función. La cuenta debe existir en el plan de la empresa
    /// activa, estar activa y admitir movimientos; Contabilidad nunca la crea.
    /// </summary>
    public Task<PostingAccountResponse> AssignAsync(
        PostingAccountFunction function, string accountCode, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var code = NormalizeCode(accountCode);
            var account = await db.Accounts.AsNoTracking()
                .Where(a => a.Code == code)
                .Select(a => new { a.Id, a.Code, a.Name, a.IsActive, a.AllowsPosting })
                .SingleOrDefaultAsync(ct)
                ?? throw new DomainException("posting_account_not_available",
                    $"La cuenta '{code}' no existe en el plan de la empresa activa.");

            if (!account.IsActive || !account.AllowsPosting)
            {
                throw new DomainException("posting_account_not_postable",
                    $"La cuenta '{account.Code}' está inactiva o no admite movimientos, así que no puede configurarse para una operación.");
            }

            var now = clock.GetUtcNow();
            var entry = await db.PostingAccountMap.SingleOrDefaultAsync(m => m.Function == function, ct);
            if (entry is null)
            {
                db.PostingAccountMap.Add(
                    PostingAccountMapEntry.Create(tenant.RequireTenantId(), function, account.Id, now, tenant.UserId));
            }
            else
            {
                entry.Assign(account.Id, now, tenant.UserId);
            }

            await db.SaveChangesAsync(ct);
            return new PostingAccountResponse(function.ToString(), account.Id, account.Code, account.Name,
                account.IsActive, account.AllowsPosting, IsUsable: true, now);
        }, cancellationToken);

    /// <summary>
    /// Quita la asignación de una función. No toca cuentas ni asientos: a partir de aquí las
    /// operaciones nuevas que necesiten esa función se rechazan con <c>posting_account_not_configured</c>.
    /// </summary>
    public Task<PostingAccountResponse> RemoveAsync(PostingAccountFunction function, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var entry = await db.PostingAccountMap.SingleOrDefaultAsync(m => m.Function == function, ct)
                ?? throw new NotFoundException("Configuración de cuenta por operación", function);

            db.PostingAccountMap.Remove(entry);
            await db.SaveChangesAsync(ct);
            return new PostingAccountResponse(function.ToString(), null, null, null, null, null, false, null);
        }, cancellationToken);

    /// <summary>
    /// Lee la configuración de las funciones pedidas junto con los datos vigentes de la cuenta.
    /// El join es explícito porque la configuración guarda el id y la pantalla y el contrato
    /// necesitan el código y el nombre actuales.
    /// </summary>
    private async Task<Dictionary<PostingAccountFunction, ConfiguredAccount>> ReadAsync(
        IReadOnlyCollection<PostingAccountFunction> functions, CancellationToken ct)
    {
        var wanted = functions.ToArray();
        var rows = await db.PostingAccountMap.AsNoTracking()
            .Where(m => wanted.Contains(m.Function))
            .Join(db.Accounts.AsNoTracking(), m => m.AccountId, a => a.Id,
                (m, a) => new ConfiguredAccount(m.Function, a.Id, a.Code, a.Name, a.IsActive, a.AllowsPosting, m.UpdatedAtUtc))
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Function);
    }

    /// <summary>
    /// Un único error enumera todo lo que falta: el consumidor no descubre las funciones de una en una.
    /// No revela el plan de otra empresa porque solo nombra funciones y códigos de la empresa activa.
    /// </summary>
    private static PostingAccountNotConfiguredException NotConfigured(
        PostingAccountFunction[] missing,
        PostingAccountFunction[] unusable,
        IReadOnlyDictionary<PostingAccountFunction, ConfiguredAccount> configured)
    {
        var reasons = new List<string>(2);
        if (missing.Length > 0)
        {
            reasons.Add($"sin configurar: {string.Join(", ", missing)}");
        }

        if (unusable.Length > 0)
        {
            reasons.Add("con cuenta inactiva o que no admite movimientos: "
                + string.Join(", ", unusable.Select(f => $"{f} ({configured[f].Code})")));
        }

        return new PostingAccountNotConfiguredException(
            "La empresa activa no tiene configuradas las cuentas por operación que esta operación necesita ("
            + string.Join("; ", reasons)
            + "). Configúrelas en «Cuentas por operación» antes de continuar.");
    }

    /// <summary>
    /// Normaliza el código igual que ACC-01. Un código con formato imposible en el plan se trata como
    /// cuenta no disponible, sin revelar el plan de la empresa.
    /// </summary>
    private static string NormalizeCode(string accountCode)
    {
        try
        {
            return Account.NormalizeCode(accountCode);
        }
        catch (DomainException)
        {
            throw new DomainException("posting_account_not_available",
                $"'{accountCode}' no es un código de cuenta del plan de la empresa activa.");
        }
    }
}
