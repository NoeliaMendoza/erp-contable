using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Accounting;

// Espejo del contrato HTTP de «Cuentas por operación»; no referencia la implementación del backend.

/// <summary>Estado de una función contable en la empresa activa.</summary>
public sealed record PostingAccountItem(
    string Function, Guid? AccountId, string? AccountCode, string? AccountName,
    bool? IsActive, bool? AllowsPosting, bool IsUsable, DateTimeOffset? UpdatedAtUtc)
{
    public string FunctionLabel => PostingAccountFunctions.Label(Function);

    public bool IsConfigured => AccountCode is not null;

    public string FunctionHelp => PostingAccountFunctions.Help(Function);

    public string AccountLabel => IsConfigured ? $"{AccountCode} - {AccountName}" : "Sin cuenta asignada";

    /// <summary>Configurada pero inactiva o de grupo: las operaciones que la usan se rechazan.</summary>
    public bool NeedsAttention => IsConfigured && !IsUsable;

    /// <summary>Tres casos: utilizable, sin configurar y configurada pero no utilizable.</summary>
    public string StatusLabel => (IsConfigured, IsUsable) switch
    {
        (false, _) => "Sin configurar",
        (true, true) => "Lista",
        _ => "Cuenta inactiva o de grupo",
    };
}

public sealed record AssignPostingAccount(string AccountCode);

/// <summary>Etiquetas en español de las ocho funciones del contrato (el valor viaja en inglés).</summary>
public static class PostingAccountFunctions
{
    public static readonly IReadOnlyList<(string Value, string Label, string Help)> All =
    [
        ("Cash", "Caja y bancos", "Cobros y pagos de contado."),
        ("Revenue", "Ingreso por ventas", "Ventas del período."),
        ("Inventory", "Inventario", "Existencias valoradas."),
        ("CostOfGoodsSold", "Costo de ventas", "Costo de lo vendido."),
        ("VatPurchases", "IVA en compras", "Crédito tributario, cuando Compras lo determina."),
        ("VatPayable", "IVA en ventas por pagar", "IVA cobrado pendiente de declarar."),
        ("AccountsReceivable", "Cuentas por cobrar", "Ventas a crédito."),
        ("AccountsPayable", "Cuentas por pagar", "Compras a crédito."),
    ];

    public static string Label(string function) =>
        All.FirstOrDefault(f => string.Equals(f.Value, function, StringComparison.Ordinal)).Label ?? function;

    public static string Help(string function) =>
        All.FirstOrDefault(f => string.Equals(f.Value, function, StringComparison.Ordinal)).Help ?? string.Empty;
}

public sealed class PostingAccountsApi(ErpApiClient api)
{
    public Task<IReadOnlyList<PostingAccountItem>> ListAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<PostingAccountItem>>("api/v1/accounting/posting-accounts", ct);

    public Task<PostingAccountItem> AssignAsync(string function, string accountCode, CancellationToken ct = default) =>
        api.SendJsonAsync<PostingAccountItem>(
            HttpMethod.Put, $"api/v1/accounting/posting-accounts/{function}", new AssignPostingAccount(accountCode), ct);

    /// <summary>
    /// Quita la asignación. Se envía un cuerpo vacío porque <c>ErpApiClient.SendJsonAsync</c> siempre
    /// serializa uno; el servidor no lee cuerpo en DELETE. Así no se modifica el cliente compartido.
    /// </summary>
    public Task<PostingAccountItem> RemoveAsync(string function, CancellationToken ct = default) =>
        api.SendJsonAsync<PostingAccountItem>(
            HttpMethod.Delete, $"api/v1/accounting/posting-accounts/{function}", new { }, ct);
}
