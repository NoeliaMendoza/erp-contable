using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Sales.Data;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Models;
using ERP.Tributario.Tax;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ERP.Modules.Sales.Services;

public sealed partial class SaleService(
    SalesDbContext db,
    IProductCatalog products,
    IInventoryMovementService inventory,
    IInventoryReturnService inventoryReturns,
    IAccountingPostingService accounting,
    ITaxRateCatalogProvider taxRates,
    ITenantContext tenant,
    TimeProvider clock,
    IConfiguration configuration,
    SharedTenantTransactionContext sharedTransaction)
{
    private const string CashAccount = "Cash";
    private const string RevenueAccount = "Revenue";
    private const string InventoryAccount = "Inventory";
    private const string CostOfGoodsSoldAccount = "CostOfGoodsSold";
    private const string VatPayableAccount = "VatPayable";

    public async Task<SaleResponse> ConfirmAsync(ConfirmSaleRequest request, CancellationToken ct)
    {
        var tenantId = tenant.RequireTenantId();
        if (request.Lines.Count == 0)
            throw new DomainException("sale_no_lines", "La venta debe tener al menos una línea.");
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new DomainException("sale_idempotency_required", "La operación requiere una clave de idempotencia.");

        return await db.InSharedTenantTransactionAsync(sharedTransaction, async transactionCt =>
        {
            var existing = await db.Sales.Include(s => s.Lines)
                .SingleOrDefaultAsync(s => s.IdempotencyKey == request.IdempotencyKey.Trim(), transactionCt);
            if (existing is not null)
                return ToResponse(existing);

            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(c => c.Id == request.CustomerId, transactionCt)
                ?? throw new NotFoundException("Cliente", request.CustomerId);
            if (!customer.IsActive)
                throw new DomainException("sale_customer_inactive", $"El cliente '{customer.Name}' está inactivo.");

            var ids = request.Lines.Select(l => l.ProductId).Distinct().ToArray();
            var catalog = await products.GetByIdsAsync(ids, transactionCt);
            var catalogById = catalog.ToDictionary(p => p.ProductId);
            if (catalogById.Count != ids.Length)
                throw new DomainException("sale_article_unavailable", "Uno o más artículos no existen o no están activos en esta empresa.");

            var saleDate = request.SaleDate ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var sale = Sale.Create(Guid.CreateVersion7(), tenantId, $"V-{Guid.CreateVersion7():N}".Substring(0, 30),
                customer.Name, customer.Id, saleDate, request.IdempotencyKey, clock.GetUtcNow(), tenant.UserId);
            db.Sales.Add(sale);

            var taxCatalog = await taxRates.GetCatalogAsync(transactionCt);
            decimal subtotal = 0m;
            decimal taxTotal = 0m;
            foreach (var lineRequest in request.Lines)
            {
                var product = catalogById[lineRequest.ProductId];
                if (!product.IsActive)
                    throw new DomainException("sale_article_inactive", $"El artículo '{product.Name}' está inactivo.");

                var taxCode = product.VatTreatment switch
                {
                    VatTreatment.Standard => "IVA-GENERAL",
                    _ => "IVA-0",
                };
                var taxRate = taxCatalog.Resolve(TaxKind.Iva, taxCode, saleDate).Percentage;
                var price = product.Price;
                var line = SaleLine.Create(tenantId, sale.Id, product, lineRequest.Quantity, price,
                    lineRequest.Discount, taxRate);
                sale.AddLine(line);
                subtotal += decimal.Round(line.Quantity * line.UnitPrice - line.Discount, 2);
                taxTotal += line.TaxAmount;
            }

            sale.SetTotals(subtotal, taxTotal);

            // ACUERDO-01: solo artículos con control de inventario, una línea por artículo y sin costo
            // (Inventario aplica el costo promedio y lo devuelve en TotalCost).
            var inventoryLines = request.Lines
                .Where(l => catalogById[l.ProductId].TracksInventory)
                .GroupBy(l => l.ProductId)
                .Select(g => new InventoryMovementLine(g.Key, g.Sum(l => l.Quantity), null))
                .ToArray();

            var requiredAccountFunctions = new List<string> { CashAccount, RevenueAccount };
            if (taxTotal > 0m)
                requiredAccountFunctions.Add(VatPayableAccount);
            if (inventoryLines.Length > 0)
            {
                requiredAccountFunctions.Add(CostOfGoodsSoldAccount);
                requiredAccountFunctions.Add(InventoryAccount);
            }

            // La configuración se valida antes de mover stock. La consulta es provisional hasta que
            // ACC-04 publique IPostingAccountMap en Accounting.Contracts.
            var postingAccounts = ResolvePostingAccounts(tenantId, requiredAccountFunctions);
            await db.SaveChangesAsync(transactionCt);

            InventoryMovementResult stockResult = new(Guid.Empty, true, 0m);
            if (inventoryLines.Length > 0)
            {
                stockResult = await inventory.RegisterAsync(new InventoryMovementRequest(
                    $"sales:invoice:{sale.Id:D}", "sales", "invoice", sale.Id, request.WarehouseId,
                    InventoryMovementKind.Salida, saleDate,
                    inventoryLines), transactionCt);
            }

            var postingLines = new List<PostingLine>
            {
                new(postingAccounts[CashAccount], sale.Total, 0m, "Caja por venta al contado"),
                new(postingAccounts[RevenueAccount], 0m, subtotal, "Ingresos de venta"),
            };
            if (taxTotal > 0)
                postingLines.Add(new PostingLine(postingAccounts[VatPayableAccount], 0m, taxTotal, "IVA calculado"));

            var costOfGoodsSold = stockResult.TotalCost;
            if (costOfGoodsSold > 0)
            {
                postingLines.Add(new PostingLine(postingAccounts[CostOfGoodsSoldAccount], costOfGoodsSold, 0m, "Costo de mercancía vendida"));
                postingLines.Add(new PostingLine(postingAccounts[InventoryAccount], 0m, costOfGoodsSold, "Salida de inventario"));
            }

            var posting = await accounting.PostAsync(new PostingRequest(
                $"sales:invoice:{sale.Id}", "sales", "sale", sale.Id, saleDate,
                $"Venta al contado {sale.Number}",
                postingLines), transactionCt);

            sale.Confirm(stockResult.MovementId, posting.JournalEntryId);
            await db.SaveChangesAsync(transactionCt);
            return ToResponse(sale);
        }, ct);
    }

    public Task<SaleCancellationResponse> CancelAsync(Guid id, CancelSaleRequest request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        if (request.CorrectionId == Guid.Empty || request.Date == default || string.IsNullOrWhiteSpace(reason) || reason.Length > 200)
        {
            throw new DomainException("sale_cancellation_invalid", "Indique el identificador, la fecha y el motivo de la anulación.");
        }

        if (!request.RefundConfirmed)
        {
            throw new DomainException("sale_refund_not_confirmed", "Confirme el reintegro antes de anular la venta al contado.");
        }

        return db.InSharedTenantTransactionAsync(sharedTransaction, async token =>
        {
            await LockSaleCorrectionsAsync(id, token);
            var sale = await db.Sales.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, token)
                ?? throw new NotFoundException("Venta", id);
            if (sale.Status != SaleStatus.Confirmed || sale.JournalEntryId is not { } journalId || sale.StockMovementId is null)
            {
                throw new DomainException("sale_cancellation_history_missing",
                    "La venta debe estar confirmada y tener un asiento y un estado de inventario verificables.");
            }

            if (sale.ElectronicStatus != "NotRequested")
            {
                throw new DomainException("sale_cancellation_electronic_not_supported",
                    "Esta anulación interna solo admite ventas sin emisión electrónica solicitada.");
            }

            if (await db.SaleReturns.AnyAsync(r => r.SaleId == id, token))
            {
                throw new ConflictException("sale_has_partial_returns", "La venta ya tiene devoluciones. Corrija únicamente el saldo pendiente.");
            }

            if (request.Date < sale.SaleDate || request.Date.Year != sale.SaleDate.Year || request.Date.Month != sale.SaleDate.Month)
            {
                throw new DomainException("sale_cancellation_date_invalid",
                    "La fecha debe ser igual o posterior a la venta, dentro de su mismo período mensual.");
            }

            // Guid.Empty indica una venta confirmada sin artículos que controlaran inventario.
            var movement = sale.StockMovementId.Value == Guid.Empty
                ? null
                : await inventoryReturns.RegisterReturnAsync(new InventoryReturnRequest(
                    request.CorrectionId, sale.StockMovementId.Value, "sales", request.Date, [], ReturnAll: true), token);
            var reference = $"NC-SIM-{request.CorrectionId:N}";
            var reversal = await accounting.ReverseAsync(journalId, request.Date, $"{reference} · {reason}",
                $"sales:cancel:{request.CorrectionId:D}", token);
            var note = new SimulatedSaleCreditNote(reference, "Simulada", sale.Id, request.Date, sale.Subtotal, sale.TaxTotal, sale.Total);
            return new SaleCancellationResponse(sale.Id, request.CorrectionId, movement?.MovementId, reversal.JournalEntryId,
                movement?.TotalCost ?? 0m, note, reversal.AlreadyProcessed && (movement?.AlreadyProcessed ?? true));
        }, ct);
    }

    public async Task<SaleResponse> GetAsync(Guid id, CancellationToken ct)
    {
        var sale = await db.Sales.Include(s => s.Lines).AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Venta", id);
        return ToResponse(sale);
    }

    public Task<PagedResult<SaleResponse>> ListAsync(PageRequest page, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            IQueryable<Sale> query = db.Sales.AsNoTracking().Include(s => s.Lines);
            if (page.Term is { } term)
            {
                var pattern = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                query = query.Where(s => EF.Functions.ILike(s.Number, pattern, "\\")
                    || EF.Functions.ILike(s.CustomerName, pattern, "\\"));
            }

            var total = await query.CountAsync(token);
            var sales = await query.OrderByDescending(s => s.SaleDate).ThenByDescending(s => s.CreatedAtUtc)
                .Skip(page.Skip).Take(page.SafePageSize).ToListAsync(token);
            return new PagedResult<SaleResponse>(sales.Select(ToResponse).ToList(), total,
                page.SafePage, page.SafePageSize);
        }, ct);

    private Dictionary<string, string> ResolvePostingAccounts(Guid tenantId, IReadOnlyCollection<string> functions)
    {
        var accounts = configuration.GetSection($"Sales:PostingAccounts:{tenantId:D}");
        var missing = functions.Where(function => string.IsNullOrWhiteSpace(accounts[function])).ToArray();
        if (missing.Length > 0)
        {
            throw new DomainException("posting_account_not_configured",
                $"Configure las cuentas contables requeridas para la empresa: {string.Join(", ", missing)}.");
        }

        return functions.ToDictionary(function => function,
            function => accounts[function]!.Trim().ToUpperInvariant(), StringComparer.Ordinal);
    }

    private static SaleResponse ToResponse(Sale sale) => new(
        sale.Id, sale.Number, sale.CustomerName, sale.CustomerId, sale.SaleDate, sale.Status.ToString(),
        sale.Subtotal, sale.TaxTotal, sale.Total, sale.ElectronicStatus, sale.StockMovementId, sale.JournalEntryId,
        sale.Lines.Select(l => new SaleLineResponse(l.Id, l.ProductId, l.Sku, l.Name, l.Quantity,
            l.UnitPrice, l.Discount, l.TaxRate, l.TaxAmount, l.LineTotal)).ToList());
}
