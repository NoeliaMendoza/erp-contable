using ERP.BuildingBlocks.Domain;

namespace ERP.Modules.Accounting.Contracts;

/// <summary>
/// Funciones contables que un módulo origen necesita para armar un asiento (ACC-04, #36).
/// Es un enum <b>cerrado</b>: agregar una función es un cambio de contrato acordado con el grupo,
/// no una cadena libre que cada módulo invente. Contabilidad configura las ocho por empresa y cada
/// operación solicita únicamente las que su asiento usa.
/// </summary>
public enum PostingAccountFunction
{
    /// <summary>Caja o bancos: cobros y pagos de contado.</summary>
    Cash,

    /// <summary>Ingreso por ventas.</summary>
    Revenue,

    /// <summary>Inventario (existencias valoradas).</summary>
    Inventory,

    /// <summary>Costo de ventas.</summary>
    CostOfGoodsSold,

    /// <summary>IVA en compras (crédito tributario, cuando el origen determina ese tratamiento).</summary>
    VatPurchases,

    /// <summary>IVA en ventas por pagar.</summary>
    VatPayable,

    /// <summary>Cuentas por cobrar a clientes (ventas a crédito).</summary>
    AccountsReceivable,

    /// <summary>Cuentas por pagar a proveedores (compras a crédito).</summary>
    AccountsPayable,
}

/// <summary>
/// Códigos vigentes del plan para las funciones solicitadas. Solo contiene funciones utilizables:
/// si faltaba alguna o no era utilizable, <see cref="IPostingAccountMap.ResolveAsync"/> ya falló y
/// este objeto nunca se construye a medias.
/// </summary>
public sealed class PostingAccountSet
{
    private readonly IReadOnlyDictionary<PostingAccountFunction, string> _codes;

    public PostingAccountSet(IReadOnlyDictionary<PostingAccountFunction, string> codes) => _codes = codes;

    /// <summary>Código del plan de la empresa activa para la función pedida.</summary>
    /// <exception cref="KeyNotFoundException">La función no se incluyó en la solicitud.</exception>
    public string this[PostingAccountFunction function] => _codes.TryGetValue(function, out var code)
        ? code
        : throw new KeyNotFoundException(
            $"La función contable '{function}' no se solicitó en ResolveAsync; pídala en la misma llamada.");

    public bool Contains(PostingAccountFunction function) => _codes.ContainsKey(function);
}

/// <summary>
/// Estado de una función en la configuración de la empresa activa, para pantallas y diagnóstico.
/// </summary>
/// <param name="Function">Función contable.</param>
/// <param name="AccountCode">Código asignado, o null si la función no está configurada.</param>
/// <param name="AccountName">Nombre de la cuenta asignada, o null si no está configurada.</param>
/// <param name="IsUsable">
/// true solo si hay cuenta asignada, activa y que admite movimientos. Una cuenta asignada que luego
/// se desactivó o dejó de admitir movimientos aparece con su código y <c>IsUsable = false</c>.
/// </param>
public sealed record PostingAccountAssignment(
    PostingAccountFunction Function, string? AccountCode, string? AccountName, bool IsUsable);

/// <summary>
/// Error contractual cuando la empresa activa no tiene configuradas (o utilizables) las funciones
/// que la operación necesita. La API responde <b>422</b> con el código <c>posting_account_not_configured</c>.
/// El consumidor debe resolverlo <b>antes</b> de modificar su propio estado, no después.
/// </summary>
public sealed class PostingAccountNotConfiguredException(string message)
    : DomainException(ErrorCode, message)
{
    public const string ErrorCode = "posting_account_not_configured";
}

/// <summary>
/// Configuración de cuentas por operación de la empresa activa (ACC-04, primera parte de #36).
/// Sustituye los mapeos provisionales en configuración de Ventas (<c>Sales:PostingAccounts:*</c>,
/// Michael) y Compras (<c>Purchases:PostingAccounts:*</c>, Torres): ambos módulos pedirán sus
/// funciones a <see cref="ResolveAsync"/> y usarán los códigos devueltos en
/// <see cref="PostingLine.AccountCode"/>, sin leer configuración ni nombres de cuenta.
/// </summary>
/// <remarks>
/// La empresa y el actor se toman del <c>ITenantContext</c> confiable del servidor; no hay parámetro
/// de empresa y ningún módulo puede pedir la configuración de otra. Es una llamada servidor a servidor:
/// no exige permisos de Contabilidad al usuario final, porque la operación de negocio ya se autorizó
/// con los permisos de su propio módulo.
/// La configuración es una tabla de decisión, no una fuente de verdad histórica: cambiarla afecta
/// solo a los asientos nuevos y nunca a los ya contabilizados, y un reintento idempotente devuelve
/// el asiento original sin volver a consultarla.
/// </remarks>
public interface IPostingAccountMap
{
    /// <summary>
    /// Devuelve los códigos vigentes de <paramref name="functions"/> para la empresa activa.
    /// Valida que cada cuenta exista en el plan, esté activa y admita movimientos.
    /// </summary>
    /// <param name="functions">
    /// Conjunto completo que la operación necesita. Se pide una sola vez: el error enumera todas las
    /// funciones que faltan, en lugar de obligar a descubrirlas de una en una.
    /// </param>
    /// <exception cref="PostingAccountNotConfiguredException">
    /// Alguna función no está configurada, o su cuenta está inactiva o no admite movimientos.
    /// </exception>
    Task<PostingAccountSet> ResolveAsync(
        IReadOnlyCollection<PostingAccountFunction> functions, CancellationToken cancellationToken);

    /// <summary>
    /// Estado de las ocho funciones en la empresa activa, configuradas o no. No falla por configuración
    /// incompleta: es la consulta de diagnóstico que usa la pantalla «Cuentas por operación».
    /// </summary>
    Task<IReadOnlyList<PostingAccountAssignment>> GetAllAsync(CancellationToken cancellationToken);
}
