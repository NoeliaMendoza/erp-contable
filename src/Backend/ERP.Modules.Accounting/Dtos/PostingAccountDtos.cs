using System.Diagnostics.CodeAnalysis;

namespace ERP.Modules.Accounting.Dtos;

/// <summary>
/// Estado de una función contable en la empresa activa. La empresa y el actor salen de la sesión,
/// nunca del cuerpo HTTP.
/// </summary>
/// <param name="Function">Valor del enum <c>PostingAccountFunction</c> (p. ej. <c>Cash</c>).</param>
/// <param name="AccountId">Cuenta asignada, o null si la función no está configurada.</param>
/// <param name="AccountCode">Código vigente de la cuenta asignada, o null.</param>
/// <param name="AccountName">Nombre vigente de la cuenta asignada, o null.</param>
/// <param name="IsActive">Estado de la cuenta asignada; null si no hay asignación.</param>
/// <param name="AllowsPosting">Si la cuenta asignada admite movimientos; null si no hay asignación.</param>
/// <param name="IsUsable">true solo si hay cuenta asignada, activa y que admite movimientos.</param>
/// <param name="UpdatedAtUtc">Última asignación o cambio; null si no está configurada.</param>
public sealed record PostingAccountResponse(
    string Function,
    Guid? AccountId,
    string? AccountCode,
    string? AccountName,
    bool? IsActive,
    bool? AllowsPosting,
    bool IsUsable,
    DateTimeOffset? UpdatedAtUtc);

/// <summary>
/// Cuerpo para asignar o cambiar la cuenta de una función. La cuenta se identifica por su
/// <b>código</b> del plan de la empresa activa; Contabilidad nunca crea la cuenta por su cuenta.
/// <c>required</c> (S6964) para que un cuerpo incompleto se rechace en lugar de completarse con "".
/// </summary>
public sealed record AssignPostingAccountRequest
{
    [SetsRequiredMembers]
    public AssignPostingAccountRequest(string accountCode) => AccountCode = accountCode;

    public required string AccountCode { get; init; }
}
