using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Purchases.Data;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Purchases.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ERP.Modules.Purchases.Services;

/// <summary>Registro, consulta y confirmación de compras de la empresa activa.</summary>
public sealed class PurchaseService(
    PurchasesDbContext db,
    IProductCatalog products,
    IStockQueryService stock,
    ITenantContext tenant,
    TimeProvider clock,
    IInventoryMovementService inventory,
    IInventoryReturnService inventoryReturns,
    IAccountingPostingService accounting,
    SharedTenantTransactionContext sharedTransaction,
    IConfiguration configuration,
    IPostingAccountMap postingAccounts)
{
    private static readonly TimeZoneInfo EcuadorTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    public Task<PurchaseResponse> RegisterAsync(RegisterPurchaseRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            if (request.SupplierId == Guid.Empty)
                throw new DomainException("purchase_supplier_required", "Debe seleccionar un proveedor.");

            var supplier = await db.Suppliers.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == request.SupplierId && x.IsActive, token)
                ?? throw new DomainException("purchase_supplier_unavailable", "El proveedor no existe, está inactivo o pertenece a otra empresa.");

            if (request.Lines is null || request.Lines.Count == 0 || request.Lines.Any(line => line is null))
                throw new DomainException("purchase_lines_invalid", "La compra debe incluir al menos un artículo.");

            var productIds = request.Lines.Select(line => line.ProductId).Distinct().ToArray();
            if (productIds.Any(id => id == Guid.Empty) || productIds.Length != request.Lines.Count)
                throw new DomainException("purchase_product_ids_invalid", "Los artículos deben ser válidos y no repetirse.");

            var catalog = await products.GetByIdsAsync(productIds, token);
            var productById = catalog.ToDictionary(product => product.ProductId);
            if (productById.Count != productIds.Length)
                throw new DomainException("purchase_product_unavailable", "Uno o más artículos no existen en esta empresa.");

            foreach (var product in productById.Values)
            {
                if (!product.IsActive || !product.TracksInventory)
                    throw new DomainException("purchase_product_unavailable", $"El artículo '{product.Name}' no está activo o no controla inventario.");
            }

            var warehouse = request.WarehouseId is { } wid
                ? await stock.GetWarehouseAsync(wid, token)
                    ?? throw new DomainException("purchase_warehouse_unavailable", "La bodega no existe o pertenece a otra empresa.")
                : await stock.GetDefaultWarehouseAsync(token);
            if (warehouse.WarehouseId == Guid.Empty || !warehouse.IsActive)
                throw new DomainException("purchase_warehouse_unavailable", "La bodega no existe o está inactiva.");

            var now = clock.GetUtcNow();
            var purchaseDate = request.PurchaseDate ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, EcuadorTimeZone).DateTime);
            var fiscalDocument = request.FiscalDocument is { } fiscal
                ? PurchaseFiscalDocumentRegistration.Create(fiscal, supplier, purchaseDate)
                : null;
            var id = Guid.CreateVersion7();
            var tenantId = tenant.RequireTenantId();
            // Número interno correlativo por empresa (C-000001); el bloqueo dura hasta el commit.
            var lockKey = $"{tenantId:D}|purchases:number";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", token);
            var last = await db.Purchases
                .Where(x => x.Number.Length == DocumentNumbers.Length && x.Number.StartsWith(DocumentNumbers.PurchasePrefix))
                .MaxAsync(x => (string?)x.Number, token);
            var purchase = Purchase.Create(id, tenantId, DocumentNumbers.Next(DocumentNumbers.PurchasePrefix, last), supplier.Id, supplier.Name,
                purchaseDate, warehouse.WarehouseId,
                request.Lines.Select(line => new PurchaseLineData(
                    productById[line.ProductId],
                    line.Quantity,
                    line.UnitCost,
                    line.Lots?.Select(lot => lot is null
                        ? throw new DomainException("inventory_lot_code_invalid", "Indique un lote válido.")
                        : new InventoryLotAllocation(lot.LotCode, lot.Quantity, lot.ExpirationDate)).ToArray(),
                    line.SerialNumbers)).ToArray(),
                now, tenant.UserId, request.DueDate, fiscalDocument);

            db.Purchases.Add(purchase);
            await db.SaveChangesAsync(token);
            return ToResponse(purchase);
        }, ct);

    public Task<PagedResult<PurchaseResponse>> ListAsync(PageRequest page, string? status, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var query = db.Purchases.AsNoTracking()
                .Include(x => x.Lines).ThenInclude(l => l.Lots)
                .Include(x => x.Lines).ThenInclude(l => l.Serials)
                .AsSplitQuery()
                .AsQueryable();
            if (!string.IsNullOrWhiteSpace(status)
                && Enum.TryParse<PurchaseStatus>(status, true, out var parsedStatus))
                query = query.Where(x => x.Status == parsedStatus);
            else if (!string.IsNullOrWhiteSpace(status))
                throw new DomainException("purchase_status_invalid", "El estado de compra no es válido.");

            if (page.Term is { } term)
            {
                var pattern = Contains(term);
                query = query.Where(x => EF.Functions.ILike(x.Number, pattern, "\\")
                    || EF.Functions.ILike(x.SupplierName, pattern, "\\"));
            }

            var total = await query.CountAsync(token);
            var items = await query.OrderByDescending(x => x.PurchaseDate).ThenByDescending(x => x.Id)
                .Skip(page.Skip).Take(page.SafePageSize).ToListAsync(token);
            return new PagedResult<PurchaseResponse>(items.Select(ToResponse).ToList(), total,
                page.SafePage, page.SafePageSize);
        }, ct);

    public Task<PurchaseResponse> GetAsync(Guid id, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var purchase = await db.Purchases.AsNoTracking()
                .Include(x => x.Lines).ThenInclude(l => l.Lots)
                .Include(x => x.Lines).ThenInclude(l => l.Serials)
                .AsSplitQuery()
                .SingleOrDefaultAsync(x => x.Id == id, token)
                ?? throw new NotFoundException("Compra", id);
            return ToResponse(purchase);
        }, ct);

    public Task<PurchaseResponse> ConfirmAsync(Guid id, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(sharedTransaction, async token =>
        {
            var tenantId = tenant.RequireTenantId();
            // El bloqueo se toma antes de leer el estado y dura hasta el commit compartido.
            var lockKey = $"{tenantId:D}|purchases:receipt:{id:D}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", token);
            var purchase = await db.Purchases
                .Include(x => x.Lines).ThenInclude(l => l.Lots)
                .Include(x => x.Lines).ThenInclude(l => l.Serials)
                .AsSplitQuery()
                .SingleOrDefaultAsync(x => x.Id == id, token)
                ?? throw new NotFoundException("Compra", id);
            if (purchase.Status == PurchaseStatus.Confirmed)
                return ToResponse(purchase);

            var isCredit = purchase.DueDate.HasValue;
            var (inventoryAccount, creditAccount) = await ResolveAccountsAsync(tenantId, isCredit, token);

            var movement = await inventory.RegisterAsync(new InventoryMovementRequest(
                purchase.ReceiptIdempotencyKey, PurchasesModule.Module, "receipt", purchase.Id,
                purchase.WarehouseId, InventoryMovementKind.Entrada, purchase.PurchaseDate,
                purchase.Lines.Select(line => new InventoryMovementLine(
                    line.ProductId,
                    line.Quantity,
                    line.UnitCost,
                    line.Lots.Count > 0
                        ? line.Lots.Select(lot => new InventoryLotAllocation(lot.LotCode, lot.Quantity, lot.ExpirationDate)).ToArray()
                        : null,
                    line.Serials.Count > 0
                        ? line.Serials.Select(s => s.SerialNumber).ToArray()
                        : null)).ToArray()), token);
            if (movement.TotalCost <= 0m)
                throw new DomainException("purchase_total_cost_invalid", "El costo total de la recepción debe ser mayor que cero para contabilizarla.");

            var posting = await accounting.PostAsync(new PostingRequest(
                purchase.ReceiptIdempotencyKey, PurchasesModule.Module, "receipt", purchase.Id,
                purchase.PurchaseDate, $"Compra {(isCredit ? "a crédito" : "al contado")} {purchase.Number}",
                [
                    new PostingLine(inventoryAccount, movement.TotalCost, 0m, "Entrada de inventario"),
                    new PostingLine(creditAccount, 0m, movement.TotalCost, isCredit ? "Cuenta por pagar al proveedor" : "Compra al contado"),
                ]), token);
            purchase.Confirm(movement.MovementId, posting.JournalEntryId, isCredit ? creditAccount : null);
            await db.SaveChangesAsync(token);
            return ToResponse(purchase);
        }, ct);

    private async Task<(string Inventory, string Credit)> ResolveAccountsAsync(Guid tenantId, bool isCredit, CancellationToken ct)
    {
        if (isCredit)
        {
            var accounts = await postingAccounts.ResolveAsync([PostingAccountFunction.Inventory, PostingAccountFunction.AccountsPayable], ct);
            var inventory = accounts[PostingAccountFunction.Inventory];
            var payable = accounts[PostingAccountFunction.AccountsPayable];
            if (inventory == payable)
                throw new DomainException("purchase_posting_accounts_invalid", "Configure cuentas distintas de Inventario y Cuentas por pagar.");
            return (inventory, payable);
        }

        string? inventoryAccount;
        string? cashAccount;
        try
        {
            var accounts = await postingAccounts.ResolveAsync([PostingAccountFunction.Inventory, PostingAccountFunction.Cash], ct);
            inventoryAccount = accounts[PostingAccountFunction.Inventory];
            cashAccount = accounts[PostingAccountFunction.Cash];
        }
        catch (PostingAccountNotConfiguredException)
        {
            var cashAccounts = configuration.GetSection($"Purchases:PostingAccounts:{tenantId:D}");
            inventoryAccount = cashAccounts["Inventory"]?.Trim().ToUpperInvariant();
            cashAccount = cashAccounts["Cash"]?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(inventoryAccount) || string.IsNullOrEmpty(cashAccount))
                throw;

            // La configuración anterior solo aplica a empresas que aún no han asignado estas funciones.
            var assignments = await postingAccounts.GetAllAsync(ct);
            if (assignments.Any(a => a.AccountCode is not null &&
                a.Function is PostingAccountFunction.Inventory or PostingAccountFunction.Cash))
                throw;
        }
        if (string.IsNullOrEmpty(inventoryAccount) || string.IsNullOrEmpty(cashAccount) || inventoryAccount == cashAccount)
            throw new DomainException("purchase_posting_accounts_invalid", "Configure cuentas distintas de Inventario y Caja para la empresa.");
        return (inventoryAccount, cashAccount);
    }
    public Task<PurchaseCancellationResponse> CancelAsync(Guid id, CancelPurchaseRequest request, CancellationToken ct) =>
        CorrectAsync(id, request, null, ct);

    public Task<PurchaseCancellationResponse> ReturnAsync(Guid id, ReturnPurchaseRequest request, CancellationToken ct)
    {
        if (request.Lines is not { Count: > 0 }
            || request.Lines.Any(l => l is null || l.PurchaseLineId == Guid.Empty || l.Quantity <= 0m
                || decimal.Round(l.Quantity, 4) != l.Quantity)
            || request.Lines.Select(l => l.PurchaseLineId).Distinct().Count() != request.Lines.Count)
        {
            throw new DomainException("purchase_return_lines_invalid",
                "Indique líneas originales distintas y cantidades positivas de hasta cuatro decimales.");
        }

        return CorrectAsync(id, new CancelPurchaseRequest(request.CorrectionId, request.Date, request.Reason,
            request.SupplierCreditNoteReference, request.RefundConfirmed), request.Lines, ct);
    }

    private Task<PurchaseCancellationResponse> CorrectAsync(Guid id, CancelPurchaseRequest request,
        IReadOnlyList<PurchaseReturnLineRequest>? returnLines, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        var reference = request.SupplierCreditNoteReference?.Trim();
        if (request.CorrectionId == Guid.Empty || request.Date == default
            || string.IsNullOrWhiteSpace(reason) || reason.Length > 200
            || string.IsNullOrWhiteSpace(reference) || reference.Length > 60
            || reference.Any(c => char.IsControl(c) || c == '·'))
        {
            throw new DomainException("purchase_cancellation_invalid",
                "Indique el identificador, la fecha, el motivo y la referencia de la nota de crédito del proveedor.");
        }

        if (!request.RefundConfirmed)
        {
            throw new DomainException("purchase_refund_not_confirmed",
                "La corrección de esta compra al contado requiere confirmar el reintegro del proveedor.");
        }

        return db.InSharedTenantTransactionAsync(sharedTransaction, async token =>
        {
            var purchase = await db.Purchases.AsNoTracking()
                .Include(p => p.Lines).ThenInclude(l => l.Lots)
                .Include(p => p.Lines).ThenInclude(l => l.Serials)
                .AsSplitQuery()
                .SingleOrDefaultAsync(p => p.Id == id, token) ?? throw new NotFoundException("Compra", id);
            if (purchase.DueDate.HasValue)
            {
                throw new DomainException("purchase_credit_correction_not_supported",
                    "La anulación y devolución de compras a crédito no está disponible.");
            }

            if (purchase.Status != PurchaseStatus.Confirmed || purchase.StockMovementId is not { } movementId
                || purchase.JournalEntryId is not { } journalId)
            {
                throw new DomainException("purchase_cancellation_history_missing",
                    "Solo se corrigen compras confirmadas con su movimiento y asiento originales.");
            }

            if (request.Date < purchase.PurchaseDate || request.Date.Year != purchase.PurchaseDate.Year
                || request.Date.Month != purchase.PurchaseDate.Month)
            {
                throw new DomainException("purchase_cancellation_date_invalid",
                    "La fecha debe ser igual o posterior a la compra, dentro de su mismo período mensual.");
            }

            var lines = ResolveCorrectionLines(purchase, returnLines);
            var movement = await inventoryReturns.RegisterReturnAsync(new InventoryReturnRequest(
                request.CorrectionId, movementId, PurchasesModule.Module, request.Date, lines), token);
            if (returnLines is null && movement.TotalCost != purchase.TotalCost)
            {
                throw new DomainException("purchase_cancellation_cost_mismatch",
                    "El costo histórico de la recepción no coincide con el total de la compra.");
            }

            var description = $"Nota de crédito {reference} · {reason}";
            var reversal = returnLines is null
                ? await accounting.ReverseAsync(journalId, request.Date, description, $"purchases:cancel:{request.CorrectionId:D}", token)
                : await accounting.PostPurchaseReturnAsync(journalId, request.Date, description, request.CorrectionId, movement.TotalCost, token);
            return new PurchaseCancellationResponse(id, request.CorrectionId, movement.MovementId, reversal.JournalEntryId,
                movement.TotalCost, movement.AlreadyProcessed && reversal.AlreadyProcessed);
        }, ct);
    }

    private static List<InventoryReturnLine> ResolveCorrectionLines(Purchase purchase,
        IReadOnlyList<PurchaseReturnLineRequest>? requested)
    {
        if (requested is null)
        {
            return purchase.Lines.Select(l => new InventoryReturnLine(
                l.ProductId,
                l.Quantity,
                l.Lots.Count > 0
                    ? l.Lots.Select(lot => new InventoryLotAllocation(lot.LotCode, lot.Quantity, lot.ExpirationDate)).ToList()
                    : null,
                l.Serials.Count > 0
                    ? l.Serials.Select(s => s.SerialNumber).ToList()
                    : null)).ToList();
        }

        var original = purchase.Lines.ToDictionary(l => l.Id);
        var lines = requested.Select(l =>
        {
            if (!original.TryGetValue(l.PurchaseLineId, out var line) || l.Quantity > line.Quantity)
            {
                throw new DomainException("purchase_return_line_unavailable",
                    "La línea no pertenece a la compra o la cantidad supera la recepción original.");
            }

            return new InventoryReturnLine(
                line.ProductId,
                l.Quantity,
                l.Lots?.Select(lot => lot is null
                    ? throw new DomainException("inventory_lot_code_invalid", "Indique un lote válido.")
                    : new InventoryLotAllocation(lot.LotCode, lot.Quantity)).ToList(),
                l.SerialNumbers);
        }).ToList();
        if (lines.Count == purchase.Lines.Count && lines.Sum(l => l.Quantity) == purchase.Lines.Sum(l => l.Quantity))
        {
            throw new DomainException("purchase_return_requires_cancellation", "Para corregir la compra completa use la anulación.");
        }

        return lines;
    }

    private static PurchaseResponse ToResponse(Purchase purchase) => new(
        purchase.Id, purchase.Number, purchase.SupplierId, purchase.SupplierName, purchase.PurchaseDate,
        purchase.WarehouseId, purchase.Status.ToString(), purchase.TotalCost, purchase.StockMovementId,
        purchase.JournalEntryId,
        purchase.Lines.Select(line => new PurchaseLineResponse(
            line.Id,
            line.ProductId,
            line.Code,
            line.Name,
            line.UnitCode,
            line.Quantity,
            line.UnitCost,
            line.LineCost,
            line.Lots.OrderBy(l => l.ExpirationDate).ThenBy(l => l.LotCode)
                .Select(l => new PurchaseLotResponse(l.LotCode, l.ExpirationDate, l.Quantity)).ToArray(),
            line.Serials.OrderBy(s => s.SerialNumber).Select(s => s.SerialNumber).ToArray())).ToArray(),
        purchase.DueDate,
        purchase.FiscalDocument);

    private static string Contains(string term) =>
        "%" + term.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal) + "%";
}
