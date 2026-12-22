using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Platform.Contracts;
using ERP.Modules.Sales.Data;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Models;
using ERP.Tributario.Sri;
using ERP.Tributario.Tax;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Sales.Services;

public sealed partial class SaleService(
    SalesDbContext db,
    IProductCatalog products,
    IPriceListCatalog priceLists,
    IInventoryMovementService inventory,
    IInventoryReturnService inventoryReturns,
    IAccountingPostingService accounting,
    ITaxRateCatalogProvider taxRates,
    ITenantContext tenant,
    TimeProvider clock,
    SharedTenantTransactionContext sharedTransaction,
    IPostingAccountMap postingAccountMap,
    IElectronicInvoiceIssuerProvider invoiceIssuerProvider,
    IAccessKeyGenerator accessKeyGenerator,
    IElectronicDocumentXmlBuilder invoiceXmlBuilder,
    IBankAccountDirectory bankAccounts,
    IGeneralLedgerService generalLedger)
{
    private const string InvoiceDocumentTypeCode = "01";

    public Task<SuggestedSalePriceResponse> GetSuggestedPriceAsync(
        Guid customerId, Guid productId, decimal quantity, DateOnly? date, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            if (quantity <= 0m || decimal.Round(quantity, 4) != quantity)
            {
                throw new DomainException("sale_quantity_invalid", "La cantidad debe ser mayor que cero y tener máximo 4 decimales.");
            }

            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(c => c.Id == customerId, token)
                ?? throw new NotFoundException("Cliente", customerId);

            var effectiveDate = date ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var suggested = await priceLists.ResolveSuggestedPriceAsync(
                new SuggestedPriceQuery(productId, quantity, effectiveDate, customer.PriceListId), token);

            return new SuggestedSalePriceResponse(
                customer.Id,
                productId,
                quantity,
                effectiveDate,
                suggested.UnitPrice,
                suggested.BaseProductPrice,
                suggested.AppliedPriceListId,
                suggested.AppliedPriceListCode,
                suggested.AppliedPriceListName,
                suggested.AppliedMinQuantity,
                tenant.HasPermission(SalesPermissions.PricesOverride));
        }, ct);

    public Task<SaleResponse> ConfirmAsync(ConfirmSaleRequest request, CancellationToken ct) =>
        ConfirmCoreAsync(request, null, ct);

    internal Task<SaleResponse> ConfirmFromOrderAsync(ConfirmSaleRequest request,
        IReadOnlyList<OrderPriceSnapshot> priceSnapshots, CancellationToken ct) =>
        ConfirmCoreAsync(request, priceSnapshots, ct);

    /// <summary>
    /// Número interno correlativo por empresa (V-000001). El bloqueo dura hasta el commit compartido,
    /// así dos ventas simultáneas nunca reciben el mismo número.
    /// </summary>
    private async Task<string> NextSaleNumberAsync(Guid tenantId, CancellationToken ct)
    {
        var lockKey = $"{tenantId:D}|sales:number";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        var last = await db.Sales
            .Where(s => s.Number.Length == DocumentNumbers.Length && s.Number.StartsWith(DocumentNumbers.SalePrefix))
            .MaxAsync(s => (string?)s.Number, ct);
        return DocumentNumbers.Next(DocumentNumbers.SalePrefix, last);
    }

    private async Task<SaleResponse> ConfirmCoreAsync(ConfirmSaleRequest request,
        IReadOnlyList<OrderPriceSnapshot>? priceSnapshots, CancellationToken ct)
    {
        var tenantId = tenant.RequireTenantId();
        if (request.Lines is not { Count: > 0 } || request.Lines.Any(line => line is null))
            throw new DomainException("sale_no_lines", "La venta debe tener al menos una línea.");
        if (priceSnapshots is not null && priceSnapshots.Count != request.Lines.Count)
            throw new DomainException("sales_order_price_snapshot_invalid", "Los precios aprobados no corresponden a las líneas entregadas.");
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new DomainException("sale_idempotency_required", "La operación requiere una clave de idempotencia.");

        return await db.InSharedTenantTransactionAsync(sharedTransaction, async transactionCt =>
        {
            var existing = await db.Sales
                .Include(s => s.Lines).ThenInclude(l => l.Components)
                .AsSplitQuery()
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

            foreach (var lineReq in request.Lines)
            {
                if (lineReq.Quantity <= 0m || decimal.Round(lineReq.Quantity, 4) != lineReq.Quantity)
                    throw new DomainException("sale_quantity_invalid", "La cantidad debe ser mayor que cero y tener máximo 4 decimales.");
                var p = catalogById[lineReq.ProductId];
                if (!p.IsActive)
                    throw new DomainException("sale_article_inactive", $"El artículo '{p.Name}' está inactivo.");
            }

            var saleDate = request.SaleDate ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var suggestedPrices = priceSnapshots is null
                ? await priceLists.ResolveSuggestedPricesAsync(
                    request.Lines.Select(l => new SuggestedPriceQuery(l.ProductId, l.Quantity, saleDate, customer.PriceListId)).ToArray(),
                    transactionCt)
                : null;

            var number = await NextSaleNumberAsync(tenantId, transactionCt);
            var sale = Sale.Create(Guid.CreateVersion7(), tenantId, number,
                customer.Name, customer.Id, saleDate, request.IdempotencyKey, clock.GetUtcNow(), tenant.UserId,
                request.IsCredit, request.DueDate);
            db.Sales.Add(sale);

            var taxCatalog = await taxRates.GetCatalogAsync(transactionCt);
            var stockDemands = new List<StockDemandItem>();
            decimal subtotal = 0m;
            decimal taxTotal = 0m;
            for (var index = 0; index < request.Lines.Count; index++)
            {
                var lineRequest = request.Lines[index];
                var product = catalogById[lineRequest.ProductId];
                var suggested = suggestedPrices?[index];
                var suggestedUnitPrice = priceSnapshots?[index].UnitPrice ?? suggested?.UnitPrice ?? product.Price;

                decimal price;
                var priceOverridden = false;
                if (priceSnapshots is not null)
                {
                    price = priceSnapshots[index].UnitPrice;
                }
                else if (lineRequest.UnitPrice is { } requestedPrice)
                {
                    if (requestedPrice < 0m || decimal.Round(requestedPrice, 4) != requestedPrice)
                        throw new DomainException("sale_price_invalid", "El precio no puede ser negativo y admite máximo 4 decimales.");

                    if (requestedPrice != suggestedUnitPrice)
                    {
                        if (!tenant.HasPermission(SalesPermissions.PricesOverride))
                        {
                            throw new ForbiddenException("sale_price_override_forbidden",
                                "No tiene permiso para modificar el precio sugerido en la venta.");
                        }

                        price = requestedPrice;
                        priceOverridden = true;
                    }
                    else
                    {
                        price = suggestedUnitPrice;
                    }
                }
                else
                {
                    price = suggestedUnitPrice;
                }

                var taxCode = product.VatTreatment switch
                {
                    VatTreatment.Standard => "IVA-GENERAL",
                    _ => "IVA-0",
                };
                var taxRate = priceSnapshots is null
                    ? taxCatalog.Resolve(TaxKind.Iva, taxCode, saleDate).Percentage
                    : priceSnapshots[index].TaxRate;
                var salesProduct = priceSnapshots is null
                    ? product
                    : product with { Code = priceSnapshots[index].Sku, Name = priceSnapshots[index].Name };
                var line = SaleLine.Create(
                    tenantId,
                    sale.Id,
                    salesProduct,
                    lineRequest.Quantity,
                    price,
                    lineRequest.Discount,
                    taxRate,
                    suggested?.AppliedPriceListId,
                    suggested?.AppliedPriceListCode,
                    suggestedUnitPrice,
                    priceOverridden);

                if (product.IsKit)
                {
                    if (lineRequest.Lots is { Count: > 0 } || lineRequest.SerialNumbers is { Count: > 0 })
                    {
                        throw new DomainException("sale_kit_direct_tracking_not_allowed",
                            "Un kit no tiene lotes ni números de serie propios; se descuentan sus componentes.");
                    }

                    if (product.KitComponents is not { Count: > 0 })
                    {
                        throw new DomainException("sale_kit_empty", $"El kit '{product.Name}' no tiene componentes configurados.");
                    }

                    foreach (var comp in product.KitComponents)
                    {
                        if (!comp.IsActive)
                        {
                            throw new DomainException("sale_kit_component_inactive",
                                $"El componente '{comp.Name}' del kit '{product.Name}' está inactivo.");
                        }

                        var totalCompQty = lineRequest.Quantity * comp.Quantity;
                        if (totalCompQty <= 0m || decimal.Round(totalCompQty, 4) != totalCompQty)
                        {
                            throw new DomainException("sale_kit_component_quantity_scale",
                                $"La cantidad resultante del componente '{comp.Name}' supera los 4 decimales permitidos.");
                        }

                        line.AddComponent(SaleLineComponent.Create(
                            tenantId, sale.Id, line.Id, comp.ComponentProductId, comp.Code, comp.Name, comp.Quantity, totalCompQty));
                        if (!comp.TracksInventory || comp.TrackingMode == InventoryTrackingMode.Serial)
                        {
                            throw new DomainException("sale_kit_component_tracking_invalid",
                                $"El componente '{comp.Name}' no admite el despacho como parte del kit.");
                        }

                        stockDemands.Add(new StockDemandItem(
                            line.Id, comp.ComponentProductId, totalCompQty, comp.TrackingMode, null, null, FromKit: true));
                    }
                }
                else if (product.TracksInventory)
                {
                    stockDemands.Add(new StockDemandItem(
                        line.Id,
                        product.ProductId,
                        lineRequest.Quantity,
                        product.TrackingMode,
                        ToInventoryLots(lineRequest.Lots),
                        lineRequest.SerialNumbers,
                        FromKit: false));
                }

                sale.AddLine(line);
                subtotal += decimal.Round(line.Quantity * line.UnitPrice - line.Discount, 2);
                taxTotal += line.TaxAmount;
            }

            sale.SetTotals(subtotal, taxTotal);
            if (request.FiscalDocument is { } fiscalDocument)
            {
                if (request.SimulateElectronicInvoice)
                    throw new DomainException("sale_fiscal_simulation_conflict", "El comprobante fiscal capturado no puede combinarse con una emisión simulada.");
                sale.RecordFiscalDocument(SaleFiscalDocumentRegistration.Create(fiscalDocument, sale, customer));
            }

            var requiredAccountFunctions = new List<PostingAccountFunction>
            {
                PostingAccountFunction.Revenue,
            };
            requiredAccountFunctions.Add(request.IsCredit
                ? PostingAccountFunction.AccountsReceivable
                : PostingAccountFunction.Cash);
            if (taxTotal > 0m)
                requiredAccountFunctions.Add(PostingAccountFunction.VatPayable);

            var inventoryLines = stockDemands
                .GroupBy(d => d.ProductId)
                .Select(g =>
                {
                    var mode = g.First().TrackingMode;
                    if (mode != InventoryTrackingMode.None)
                    {
                        if (g.Count(d => !d.FromKit) > 1)
                        {
                            throw new DomainException("sale_tracking_duplicate_product",
                                "Agrupe las unidades de cada artículo con trazabilidad en una sola línea de venta.");
                        }

                        if (g.Any(d => d.FromKit) && g.Any(d => d.Lots is { Length: > 0 } || d.SerialNumbers is { Count: > 0 }))
                        {
                            throw new DomainException("sale_kit_component_explicit_tracking_conflict",
                                "Cuando un artículo con lotes se vende también dentro de un kit, deje la selección de lotes en modo automático FEFO.");
                        }
                    }

                    var lots = g.SelectMany(d => d.Lots ?? []).ToArray();
                    var serials = g.SelectMany(d => d.SerialNumbers ?? []).ToArray();
                    return new InventoryMovementLine(
                        g.Key,
                        g.Sum(d => d.Quantity),
                        null,
                        lots.Length > 0 ? lots : null,
                        serials.Length > 0 ? serials : null);
                })
                .ToArray();
            if (inventoryLines.Length > 0)
            {
                requiredAccountFunctions.Add(PostingAccountFunction.CostOfGoodsSold);
                requiredAccountFunctions.Add(PostingAccountFunction.Inventory);
            }

            // Resolver las funciones en una sola llamada de ACC-04, antes de tocar inventario.
            var postingAccounts = await postingAccountMap.ResolveAsync(requiredAccountFunctions, transactionCt);

            if (request.SimulateElectronicInvoice)
                await GenerateSimulatedInvoiceAsync(sale, customer, request, saleDate, transactionCt);

            await db.SaveChangesAsync(transactionCt);

            InventoryMovementResult stockResult = new(Guid.Empty, true, 0m);
            if (inventoryLines.Length > 0)
            {
                stockResult = await inventory.RegisterAsync(new InventoryMovementRequest(
                    $"sales:invoice:{sale.Id:D}", "sales", "invoice", sale.Id, request.WarehouseId,
                    InventoryMovementKind.Salida, saleDate,
                    inventoryLines), transactionCt);
                CaptureSaleLots(sale, stockDemands, stockResult);
            }

            var postingLines = new List<PostingLine>
            {
                request.IsCredit
                    ? new PostingLine(postingAccounts[PostingAccountFunction.AccountsReceivable], sale.Total, 0m,
                        $"Cuenta por cobrar {sale.CustomerName}")
                    : new PostingLine(postingAccounts[PostingAccountFunction.Cash], sale.Total, 0m,
                        "Caja por venta al contado"),
                new(postingAccounts[PostingAccountFunction.Revenue], 0m, subtotal, "Ingresos de venta"),
            };
            if (taxTotal > 0)
                postingLines.Add(new PostingLine(postingAccounts[PostingAccountFunction.VatPayable], 0m, taxTotal, "IVA calculado"));

            var costOfGoodsSold = stockResult.TotalCost;
            if (costOfGoodsSold > 0)
            {
                postingLines.Add(new PostingLine(postingAccounts[PostingAccountFunction.CostOfGoodsSold], costOfGoodsSold, 0m, "Costo de mercancía vendida"));
                postingLines.Add(new PostingLine(postingAccounts[PostingAccountFunction.Inventory], 0m, costOfGoodsSold, "Salida de inventario"));
            }

            var posting = await accounting.PostAsync(new PostingRequest(
                $"sales:invoice:{sale.Id}", "sales", "sale", sale.Id, saleDate,
                $"Venta {(request.IsCredit ? "a crédito" : "al contado")} {sale.Number}",
                postingLines), transactionCt);

            sale.Confirm(stockResult.MovementId, posting.JournalEntryId);
            await db.SaveChangesAsync(transactionCt);
            return ToResponse(sale);
        }, ct);
    }

    internal sealed record OrderPriceSnapshot(decimal UnitPrice, decimal TaxRate, string Sku, string Name);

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
            await RequireNoCollectionsForCorrectionAsync(id, token);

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

    public Task<SaleResponse> GetAsync(Guid id, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var sale = await db.Sales
                .Include(s => s.Lines).ThenInclude(l => l.Components)
                .AsSplitQuery()
                .AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == id, token) ?? throw new NotFoundException("Venta", id);
            return ToResponse(sale);
        }, ct);

    public Task<PagedResult<SimulatedInvoiceSummary>> ListSimulatedInvoicesAsync(PageRequest page, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var query = db.Sales.AsNoTracking()
                .Where(sale => sale.InvoiceXml != null
                    && sale.AccessKey != null
                    && sale.InvoiceSequential != null
                    && sale.EstablishmentCode != null
                    && sale.EmissionPointCode != null
                    && sale.InvoiceSchemaVersion != null
                    && sale.ElectronicStatus.StartsWith("Simulated"));
            var total = await query.CountAsync(token);
            var items = await query
                .OrderByDescending(sale => sale.SaleDate)
                .ThenByDescending(sale => sale.CreatedAtUtc)
                .ThenBy(sale => sale.Id)
                .Skip(page.Skip)
                .Take(page.SafePageSize)
                .Select(sale => new SimulatedInvoiceSummary(
                    sale.Id,
                    sale.Number,
                    sale.CustomerName,
                    sale.SaleDate,
                    sale.Total,
                    sale.ElectronicStatus,
                    sale.InvoiceSequential!.Value,
                    sale.AccessKey!,
                    sale.EstablishmentCode!,
                    sale.EmissionPointCode!,
                    sale.InvoiceSchemaVersion!))
                .ToListAsync(token);
            return new PagedResult<SimulatedInvoiceSummary>(items, total, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<SimulatedInvoiceDetail> GetSimulatedInvoiceAsync(Guid id, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var sale = await db.Sales.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == id, token);
            if (sale is null
                || sale.InvoiceXml is null
                || !sale.ElectronicStatus.StartsWith("Simulated", StringComparison.Ordinal)
                || sale.InvoiceSequential is null
                || sale.AccessKey is null
                || sale.EstablishmentCode is null
                || sale.EmissionPointCode is null
                || sale.InvoiceSchemaVersion is null)
            {
                throw new NotFoundException("Factura simulada", id);
            }

            return new SimulatedInvoiceDetail(
                sale.Id,
                sale.Number,
                sale.CustomerName,
                sale.SaleDate,
                sale.Total,
                sale.ElectronicStatus,
                sale.InvoiceSequential.Value,
                sale.AccessKey,
                sale.EstablishmentCode,
                sale.EmissionPointCode,
                sale.InvoiceSchemaVersion,
                sale.InvoiceXml);
        }, ct);

    public Task<PagedResult<SaleResponse>> ListAsync(PageRequest page, CancellationToken ct,
        Guid? customerId = null, string? status = null, DateOnly? from = null, DateOnly? to = null,
        bool overdueOnly = false) =>
        db.InTenantTransactionAsync(async token =>
        {
            var query = db.Sales.AsNoTracking()
                .Include(s => s.Lines).ThenInclude(l => l.Components)
                .AsSplitQuery();
            if (customerId is not null)
                query = query.Where(s => s.CustomerId == customerId);
            if (from > to)
                throw new DomainException("sales_report_range_invalid", "La fecha inicial no puede ser posterior a la fecha final.");
            if (from is { } start)
                query = query.Where(s => s.SaleDate >= start);
            if (to is { } end)
                query = query.Where(s => s.SaleDate <= end);
            if (overdueOnly)
            {
                var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(),
                    TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil")).DateTime);
                query = query.Where(s => s.Status == SaleStatus.Confirmed && s.IsCredit && s.DueDate < today
                    && s.Total
                        - db.SaleReturnLines.Where(line => line.SaleId == s.Id).Sum(line => line.Subtotal + line.Tax)
                        - db.SaleCollections.Where(collection => collection.SaleId == s.Id).Sum(collection => collection.Amount) > 0m);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<SaleStatus>(status, true, out var saleStatus))
                    throw new DomainException("sales_status_invalid", "El filtro de estado de venta no es válido.");
                query = query.Where(s => s.Status == saleStatus);
            }
            if (page.Term is { } term)
            {
                var pattern = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                query = query.Where(s => EF.Functions.ILike(s.Number, pattern, "\\")
                    || EF.Functions.ILike(s.CustomerName, pattern, "\\"));
            }

            var total = await query.CountAsync(token);
            var ordered = overdueOnly ? query.OrderBy(s => s.DueDate) : query.OrderByDescending(s => s.SaleDate);
            var sales = await ordered.ThenByDescending(s => s.CreatedAtUtc).ThenBy(s => s.Id)
                .Skip(page.Skip).Take(page.SafePageSize).ToListAsync(token);
            return new PagedResult<SaleResponse>(sales.Select(ToResponse).ToList(), total,
                page.SafePage, page.SafePageSize);
        }, ct);

    public Task<CustomerStatement> GetCustomerStatementAsync(Guid customerId, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == customerId, token)
                ?? throw new NotFoundException("Cliente", customerId);
            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var sales = await db.Sales.AsNoTracking()
                .Where(sale => sale.CustomerId == customerId && sale.Status == SaleStatus.Confirmed && sale.IsCredit)
                .OrderBy(sale => sale.DueDate).ThenBy(sale => sale.SaleDate)
                .ToListAsync(token);
            var saleIds = sales.Select(sale => sale.Id).ToArray();
            var returnedAmounts = await db.SaleReturnLines.AsNoTracking().Where(line => saleIds.Contains(line.SaleId))
                .GroupBy(line => line.SaleId)
                .Select(group => new { SaleId = group.Key, Amount = group.Sum(line => line.Subtotal + line.Tax) })
                .ToDictionaryAsync(item => item.SaleId, item => item.Amount, token);
            var collectedAmounts = await db.SaleCollections.AsNoTracking().Where(collection => saleIds.Contains(collection.SaleId))
                .GroupBy(collection => collection.SaleId).Select(group => new { SaleId = group.Key, Amount = group.Sum(row => row.Amount) })
                .ToDictionaryAsync(row => row.SaleId, row => row.Amount, ct);
            var items = sales.Select(sale =>
            {
                var dueDate = sale.DueDate
                    ?? throw new DomainException("sale_due_date_missing", "Una venta a crédito debe tener vencimiento.");
                var amount = sale.Total - returnedAmounts.GetValueOrDefault(sale.Id) - collectedAmounts.GetValueOrDefault(sale.Id);
                var overdue = Math.Max(0, today.DayNumber - dueDate.DayNumber);
                return new ReceivableItem(sale.Id, sale.Number, sale.SaleDate, dueDate,
                    amount, overdue, overdue == 0 ? "Pendiente" : "Vencida");
            }).Where(item => item.Amount > 0m).ToList();
            var aging = new ReceivablesAging(
                items.Where(item => item.DaysOverdue == 0).Sum(item => item.Amount),
                items.Where(item => item.DaysOverdue is >= 1 and <= 30).Sum(item => item.Amount),
                items.Where(item => item.DaysOverdue is >= 31 and <= 60).Sum(item => item.Amount),
                items.Where(item => item.DaysOverdue is >= 61 and <= 90).Sum(item => item.Amount),
                items.Where(item => item.DaysOverdue > 90).Sum(item => item.Amount));
            var total = items.Sum(item => item.Amount);
            return new CustomerStatement(customer.Id, customer.Name, total, total, aging, items);
        }, ct);

    private async Task GenerateSimulatedInvoiceAsync(Sale sale, Customer customer, ConfirmSaleRequest request,
        DateOnly saleDate, CancellationToken ct)
    {
        var issuer = await invoiceIssuerProvider.ResolveAsync(request.EstablishmentId, request.EmissionPointId, ct);
        var establishmentAddress = RequireIssuerAddress(issuer.EstablishmentAddress);

        const string documentTypeCode = InvoiceDocumentTypeCode;
        var tenantId = tenant.RequireTenantId();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales.invoice_sequences (tenant_id, establishment_id, emission_point_id, document_type_code, last_number)
            VALUES ({tenantId}, {issuer.EstablishmentId}, {issuer.EmissionPointId}, {documentTypeCode}, 0)
            ON CONFLICT (tenant_id, establishment_id, emission_point_id, document_type_code) DO NOTHING
            """, ct);
        var sequence = await db.InvoiceSequences.FromSqlInterpolated($"""
            SELECT * FROM sales.invoice_sequences
            WHERE tenant_id = {tenantId}
              AND establishment_id = {issuer.EstablishmentId}
              AND emission_point_id = {issuer.EmissionPointId}
              AND document_type_code = {documentTypeCode}
            FOR UPDATE
            """).SingleAsync(ct);
        var sequential = sequence.Advance();

        var emitter = new EmitterReference(tenantId, issuer.TaxpayerId, issuer.Ruc,
            issuer.EstablishmentCode, issuer.EmissionPointCode);
        var accessKey = accessKeyGenerator.Generate(emitter, ElectronicDocumentType.Factura,
            saleDate, sequential, SriEnvironment.Pruebas);
        var lines = sale.Lines.Select(line => new SriInvoiceLine(line.Sku, line.Name, line.Quantity,
            line.UnitPrice, line.Discount, ResolveSriVatPercentageCode(line.TaxRate), line.TaxRate, line.TaxAmount)).ToArray();
        var document = new SriInvoiceXmlData(accessKey, saleDate, issuer.Ruc, issuer.LegalName,
            issuer.TradeName, establishmentAddress, establishmentAddress, issuer.EstablishmentCode,
            issuer.EmissionPointCode, sequential, SriEnvironment.Pruebas, issuer.SpecialTaxpayerResolution,
            issuer.KeepsAccounting, customer.IdentificationType, customer.IdentificationNumber,
            customer.Name, customer.Address, "01", lines);
        var xml = await invoiceXmlBuilder.BuildAsync(document, ct);

        sale.RecordSimulatedInvoice(sequential, accessKey, xml, invoiceXmlBuilder.SchemaVersion,
            issuer.EstablishmentCode, issuer.EmissionPointCode);
        sale.MarkSimulatedInvoiceSigned();
        sale.MarkSimulatedInvoiceAuthorized();
        await db.SaveChangesAsync(ct);
    }

    internal static string ResolveSriVatPercentageCode(decimal percentage) => percentage switch
    {
        0m => "0",
        15m => "4",
        _ => throw new DomainException("sales_sri_tax_rate_unmapped",
            $"La tarifa de IVA {percentage:0.####}% aún no tiene un código SRI verificado para el XML simulado."),
    };

    internal static string RequireIssuerAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            throw new DomainException("sales_issuer_address_missing", "Complete la dirección del establecimiento antes de simular la factura.");
        return address;
    }

    private static SaleResponse ToResponse(Sale sale) => new(
        sale.Id, sale.Number, sale.CustomerName, sale.CustomerId, sale.SaleDate, sale.Status.ToString(),
        sale.Subtotal, sale.TaxTotal, sale.Total, sale.ElectronicStatus, sale.StockMovementId, sale.JournalEntryId,
        sale.InvoiceSequential, sale.AccessKey, sale.EstablishmentCode, sale.EmissionPointCode,
        sale.Lines.Select(l => new SaleLineResponse(
            l.Id,
            l.ProductId,
            l.Sku,
            l.Name,
            l.Quantity,
            l.UnitPrice,
            l.Discount,
            l.TaxRate,
            l.TaxAmount,
            l.LineTotal,
            l.PriceListId,
            l.PriceListCode,
            l.SuggestedUnitPrice,
            l.PriceOverridden,
            l.Components.Count > 0
                ? l.Components
                    .OrderBy(c => c.ComponentSku, StringComparer.Ordinal)
                    .Select(c => new SaleLineComponentResponse(c.ComponentProductId, c.ComponentSku, c.ComponentName, c.QuantityPerKit, c.TotalQuantity))
                    .ToList()
                : null)).ToList(),
        sale.IsCredit, sale.DueDate, sale.FiscalDocument);

    private sealed record StockDemandItem(
        Guid SaleLineId,
        Guid ProductId,
        decimal Quantity,
        InventoryTrackingMode TrackingMode,
        InventoryLotAllocation[]? Lots,
        IReadOnlyList<string>? SerialNumbers,
        bool FromKit);
}
