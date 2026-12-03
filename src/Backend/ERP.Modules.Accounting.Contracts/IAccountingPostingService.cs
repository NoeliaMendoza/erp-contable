namespace ERP.Modules.Accounting.Contracts;

/// <summary>
/// Línea solicitada por un módulo origen. Exactamente uno de Debit/Credit debe ser &gt; 0.
/// Importes decimal en USD. La propuesta inicial conserva la escala provisional de dos decimales:
/// el servicio rechaza una escala mayor y no redondea para cuadrar un asiento.
/// </summary>
/// <param name="AccountCode">Código del plan de la empresa activa; no es un ID ni una cuenta universal entre empresas.</param>
/// <param name="Debit">Debe no negativo. Exactamente uno de Debit/Credit es positivo.</param>
/// <param name="Credit">Haber no negativo. Exactamente uno de Debit/Credit es positivo.</param>
/// <param name="Memo">Descripción opcional de la línea.</param>
/// <param name="CostCenterId">Centro opcional de la misma empresa para ingresos/costos/gastos; forma parte del contenido idempotente.</param>
public sealed record PostingLine(string AccountCode, decimal Debit, decimal Credit, string? Memo = null, Guid? CostCenterId = null);

/// <summary>
/// Solicitud de contabilización de un documento de negocio (factura, compra, pago, movimiento...).
/// La empresa y el actor se obtienen del ITenantContext confiable del servidor, nunca de un campo editable del DTO.
/// </summary>
/// <param name="IdempotencyKey">Clave estable por empresa y operación (p. ej. <c>sales:invoice:{id}</c>). El emisor la conserva en cada reintento.</param>
/// <param name="SourceModule">Módulo solicitante (sales, purchases, inventory...).</param>
/// <param name="SourceDocumentType">Tipo de documento origen, para trazabilidad documento → asiento.</param>
/// <param name="SourceDocumentId">Identificador del documento origen.</param>
/// <param name="AccountingDate">Fecha contable (fecha local Ecuador, no instante UTC).</param>
/// <param name="Description">Descripción requerida de la operación.</param>
/// <param name="Lines">Al menos dos líneas; suma del debe igual a suma del haber y mayor que cero.</param>
/// <remarks>
/// Compras/Ventas resuelven y conservan el desglose fiscal del documento: el asiento recibe importes finales,
/// incluidas las líneas de IVA cuando corresponda. Contabilidad no asume una tarifa ni recalcula el impuesto.
/// El IVA de compra solo se lleva a su cuenta recuperable cuando el origen ha determinado ese tratamiento.
/// </remarks>
public sealed record PostingRequest(
    string IdempotencyKey,
    string SourceModule,
    string SourceDocumentType,
    Guid SourceDocumentId,
    DateOnly AccountingDate,
    string Description,
    IReadOnlyList<PostingLine> Lines);

/// <summary>Resultado de la solicitud contable; no sustituye el commit global del caso de uso llamador.</summary>
/// <param name="JournalEntryId">ID del asiento en la empresa activa; se conserva al repetir la misma solicitud.</param>
/// <param name="AlreadyProcessed">true si la clave ya existía con el mismo contenido y se devolvió el asiento original.</param>
public sealed record PostingResult(Guid JournalEntryId, bool AlreadyProcessed);

/// <summary>Importes históricos que corresponden a una devolución parcial de venta.</summary>
public sealed record SaleReturnPostingAmounts(decimal Subtotal, decimal Tax, decimal StockCost);

/// <summary>
/// Único camino para que otro módulo genere asientos. Ningún módulo inserta en tablas de Contabilidad.
/// La implementación (Integrante 2) valida partida doble, período abierto (<c>period_not_found</c> /
/// <c>period_closed</c>, 422), cuentas válidas del tenant e idempotencia, y participa en la
/// transacción compartida del caso de uso que la invoca, también para los reversos de INV-04.
/// </summary>
/// <remarks>
/// ACUERDO-02 se documenta en docs/contratos-modulos.md y docs/modulos/acuerdo02-propuesta.md.
/// Sin IVA, la propuesta define compra de dos líneas y venta de cuatro líneas (ingreso y costo juntos).
/// Cuando aplica IVA se agregan sus líneas en el mismo asiento y con la misma clave del documento.
/// Misma empresa/clave/contenido devuelve el asiento existente incluso si después se cerró el período
/// o se desactivó una cuenta; misma clave con datos distintos es conflicto 409.
/// Para asientos nuevos, exige un período abierto para <see cref="PostingRequest.AccountingDate"/> bajo
/// bloqueo compartido dentro de la misma conexión y transacción compartida: ante cualquier excepción,
/// el coordinador revierte documento, inventario y asiento juntos.
/// El consumidor debe enviar <b>códigos del plan de cuentas de la empresa activa</b>, no nombres de cuenta
/// (ver <see cref="IPostingAccountMap"/>).
/// </remarks>
public interface IAccountingPostingService
{
    Task<PostingResult> PostAsync(PostingRequest request, CancellationToken cancellationToken);

    /// <summary>Contabiliza un ajuste de inventario en un período abierto, dentro de la transacción del movimiento.</summary>
    Task<PostingResult> PostInventoryAdjustmentAsync(Guid adjustmentId, DateOnly date, string reason,
        string offsetAccountCode, decimal amount, bool isIncrease, CancellationToken cancellationToken);

    /// <summary>Reverso auditable de un asiento contabilizado (nunca se elimina).</summary>
    Task<PostingResult> ReverseAsync(Guid journalEntryId, DateOnly reversalDate, string reason, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>Compensa parte de una recepción al contado usando las cuentas históricas de su asiento.</summary>
    Task<PostingResult> PostPurchaseReturnAsync(Guid journalEntryId, DateOnly date, string reason,
        Guid correctionId, decimal amount, CancellationToken cancellationToken);

    /// <summary>Compensa base, IVA y costo de venta en las cuentas históricas del asiento original.</summary>
    Task<PostingResult> PostSaleReturnAsync(Guid journalEntryId, DateOnly date, string reason,
        Guid correctionId, SaleReturnPostingAmounts amounts, CancellationToken cancellationToken);

    /// <summary>Valida una corrección de importe cero y conserva el bloqueo de período en la transacción compartida.</summary>
    Task ValidateZeroSaleReturnAsync(Guid journalEntryId, DateOnly date, CancellationToken cancellationToken);
}
