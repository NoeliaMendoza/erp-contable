using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

/// <summary>Administración de listas de precios comerciales y cálculo de precio sugerido (INV-07).</summary>
public sealed class PriceListService(
    InventoryDbContext db,
    ITenantContext tenant,
    TimeProvider clock,
    SharedTenantTransactionContext sharedTransaction) : IPriceListCatalog
{
    private static readonly TimeZoneInfo EcuadorTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    public Task<PagedResult<PriceListResponse>> ListAsync(
        PageRequest page, bool? isActive, DateOnly? activeOn, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var query = db.PriceLists.AsNoTracking();
            if (isActive is not null)
            {
                query = query.Where(p => p.IsActive == isActive);
            }

            if (activeOn is { } date)
            {
                query = query.Where(p => p.IsActive
                    && (p.ValidFrom == null || p.ValidFrom <= date)
                    && (p.ValidTo == null || p.ValidTo >= date));
            }

            if (page.Term is { } term)
            {
                var pattern = SearchPattern.Contains(term);
                query = query.Where(p => EF.Functions.ILike(p.Code, pattern, "\\")
                    || EF.Functions.ILike(p.Name, pattern, "\\"));
            }

            var total = await query.CountAsync(ct);
            var lists = await query
                .Include(p => p.Items)
                .OrderBy(p => p.Code)
                .ThenBy(p => p.Id)
                .Skip(page.Skip)
                .Take(page.SafePageSize)
                .ToListAsync(ct);

            var productsById = await LoadProductHeadersAsync(lists.SelectMany(l => l.Items.Select(i => i.ProductId)), ct);
            var items = lists.Select(l => ToResponse(l, productsById)).ToList();
            return new PagedResult<PriceListResponse>(items, total, page.SafePage, page.SafePageSize);
        }, cancellationToken);

    public Task<PriceListResponse> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var list = await db.PriceLists.AsNoTracking()
                .Include(p => p.Items)
                .SingleOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new NotFoundException("Lista de precios", id);
            var productsById = await LoadProductHeadersAsync(list.Items.Select(i => i.ProductId), ct);
            return ToResponse(list, productsById);
        }, cancellationToken);

    public Task<PriceListResponse> CreateAsync(SavePriceListRequest request, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var data = ToData(request);
            var normalizedCode = PriceList.NormalizeCode(data.Code);
            if (await db.PriceLists.AnyAsync(p => p.Code == normalizedCode, ct))
            {
                throw DuplicateCode(normalizedCode);
            }

            var productsById = await ValidateTierProductsAsync(data.Items, existingProductIds: [], ct);
            var list = PriceList.Create(Guid.CreateVersion7(), tenant.RequireTenantId(), data, clock.GetUtcNow(), tenant.UserId);
            db.PriceLists.Add(list);
            await SaveAsync(list, ct);
            return ToResponse(list, productsById);
        }, cancellationToken);

    public Task<PriceListResponse> UpdateAsync(Guid id, SavePriceListRequest request, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var tenantId = tenant.RequireTenantId();
            await db.Database.ExecuteSqlAsync(
                $"SELECT id FROM inventory.price_lists WHERE tenant_id = {tenantId} AND id = {id} FOR UPDATE", ct);
            var list = await db.PriceLists.SingleOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new NotFoundException("Lista de precios", id);

            var data = ToData(request);
            var normalizedCode = PriceList.NormalizeCode(data.Code);
            if (await db.PriceLists.AnyAsync(p => p.Code == normalizedCode && p.Id != id, ct))
            {
                throw DuplicateCode(normalizedCode);
            }

            var existingProductIds = (await db.PriceListItems.AsNoTracking()
                .Where(i => i.PriceListId == id)
                .Select(i => i.ProductId)
                .ToListAsync(ct))
                .ToHashSet();
            var productsById = await ValidateTierProductsAsync(data.Items, existingProductIds, ct);

            list.Update(data, clock.GetUtcNow(), tenant.UserId);
            await db.PriceListItems.Where(i => i.PriceListId == id).ExecuteDeleteAsync(ct);
            foreach (var item in list.Items)
            {
                db.Entry(item).State = EntityState.Added;
            }

            await SaveAsync(list, ct);
            return ToResponse(list, productsById);
        }, cancellationToken);

    public Task<PriceListResponse> SetStatusAsync(Guid id, bool isActive, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var list = await db.PriceLists.Include(p => p.Items).SingleOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new NotFoundException("Lista de precios", id);
            list.SetActive(isActive, clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(ct);
            var productsById = await LoadProductHeadersAsync(list.Items.Select(i => i.ProductId), ct);
            return ToResponse(list, productsById);
        }, cancellationToken);

    public Task<SuggestedPriceResponse> GetSuggestedPriceDtoAsync(
        Guid productId, decimal quantity, Guid? priceListId, DateOnly? date, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var effectiveDate = date ?? TodayInEcuador();
            var resolved = await ResolveCoreAsync([new SuggestedPriceQuery(productId, quantity, effectiveDate, priceListId)], ct);
            var single = resolved[0];
            return new SuggestedPriceResponse(
                single.ProductId,
                single.Quantity,
                single.Date,
                single.UnitPrice,
                single.BaseProductPrice,
                single.AppliedPriceListId,
                single.AppliedPriceListCode,
                single.AppliedPriceListName,
                single.AppliedMinQuantity);
        }, cancellationToken);

    public Task<PriceListSummary?> GetByIdAsync(Guid priceListId, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<PriceListSummary?>(sharedTransaction, async ct =>
        {
            var list = await db.PriceLists.AsNoTracking().SingleOrDefaultAsync(p => p.Id == priceListId, ct);
            return list is null ? null : ToSummary(list);
        }, cancellationToken);

    public Task<IReadOnlyList<PriceListSummary>> GetByIdsAsync(
        IReadOnlyCollection<Guid> priceListIds, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<IReadOnlyList<PriceListSummary>>(sharedTransaction, async ct =>
        {
            if (priceListIds.Count == 0)
            {
                return [];
            }

            var ids = priceListIds.Distinct().ToArray();
            var rows = await db.PriceLists.AsNoTracking()
                .Where(p => ids.Contains(p.Id))
                .ToListAsync(ct);
            return rows.Select(ToSummary).ToList();
        }, cancellationToken);

    public async Task<SuggestedPriceResult> ResolveSuggestedPriceAsync(
        SuggestedPriceQuery query, CancellationToken cancellationToken)
    {
        var results = await ResolveSuggestedPricesAsync([query], cancellationToken);
        return results[0];
    }

    public Task<IReadOnlyList<SuggestedPriceResult>> ResolveSuggestedPricesAsync(
        IReadOnlyCollection<SuggestedPriceQuery> queries, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, ct => ResolveCoreAsync(queries, ct), cancellationToken);

    private async Task<IReadOnlyList<SuggestedPriceResult>> ResolveCoreAsync(
        IReadOnlyCollection<SuggestedPriceQuery> queries, CancellationToken ct)
    {
        if (queries.Count == 0)
        {
            return [];
        }

        foreach (var q in queries)
        {
            if (q.Quantity <= 0m || decimal.Round(q.Quantity, Product.QuantityScale) != q.Quantity)
            {
                throw new DomainException("price_list_quantity_invalid",
                    $"La cantidad debe ser mayor que cero y tener hasta {Product.QuantityScale} decimales.");
            }
        }

        var productIds = queries.Select(q => q.ProductId).Distinct().ToArray();
        var products = await db.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Price })
            .ToDictionaryAsync(p => p.Id, ct);

        foreach (var pid in productIds)
        {
            if (!products.ContainsKey(pid))
            {
                throw new NotFoundException("Artículo", pid);
            }
        }

        var listIds = queries
            .Where(q => q.PriceListId.HasValue && q.PriceListId.Value != Guid.Empty)
            .Select(q => q.PriceListId!.Value)
            .Distinct()
            .ToArray();

        Dictionary<Guid, PriceList> listsById = [];
        if (listIds.Length > 0)
        {
            listsById = await db.PriceLists.AsNoTracking()
                .Include(p => p.Items.Where(i => productIds.Contains(i.ProductId)))
                .Where(p => listIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, ct);
        }

        var results = new List<SuggestedPriceResult>(queries.Count);
        foreach (var q in queries)
        {
            var basePrice = products[q.ProductId].Price;
            if (q.PriceListId is { } lid
                && listsById.TryGetValue(lid, out var priceList)
                && priceList.IsEffectiveOn(q.Date)
                && priceList.MatchTier(q.ProductId, q.Quantity) is { } tier)
            {
                results.Add(new SuggestedPriceResult(
                    q.ProductId,
                    q.Quantity,
                    q.Date,
                    tier.UnitPrice,
                    basePrice,
                    priceList.Id,
                    priceList.Code,
                    priceList.Name,
                    tier.MinQuantity));
            }
            else
            {
                results.Add(new SuggestedPriceResult(
                    q.ProductId,
                    q.Quantity,
                    q.Date,
                    basePrice,
                    basePrice,
                    null,
                    null,
                    null,
                    null));
            }
        }

        await ApplyPromotionsAsync(results, productIds, ct);
        return results;
    }

    /// <summary>Código con que la venta registra que el precio vino de una oferta anti-pérdidas.</summary>
    public const string PromotionPriceCode = "OFERTA";

    /// <summary>
    /// Una oferta anti-pérdidas vigente reemplaza el precio sugerido solo si es menor: nunca encarece una venta
    /// ni pisa un precio de lista más conveniente para el cliente.
    /// </summary>
    private async Task ApplyPromotionsAsync(List<SuggestedPriceResult> results, Guid[] productIds, CancellationToken ct)
    {
        var minDate = results.Min(r => r.Date);
        var maxDate = results.Max(r => r.Date);
        var promotions = await db.ProductPromotions.AsNoTracking()
            .Where(p => productIds.Contains(p.ProductId) && p.IsActive && p.ValidFrom <= maxDate && p.ValidTo >= minDate)
            .ToListAsync(ct);
        if (promotions.Count == 0)
        {
            return;
        }

        for (var i = 0; i < results.Count; i++)
        {
            var r = results[i];
            var best = promotions
                .Where(p => p.ProductId == r.ProductId && p.IsEffectiveOn(r.Date))
                .OrderBy(p => p.UnitPrice)
                .FirstOrDefault();
            if (best is not null && best.UnitPrice < r.UnitPrice)
            {
                results[i] = r with
                {
                    UnitPrice = best.UnitPrice,
                    AppliedPriceListId = null,
                    AppliedPriceListCode = PromotionPriceCode,
                    AppliedPriceListName = best.Name,
                    AppliedMinQuantity = null,
                };
            }
        }
    }

    private async Task<Dictionary<Guid, (string Sku, string Name, string UnitCode)>> ValidateTierProductsAsync(
        IReadOnlyList<PriceListTierData> items,
        HashSet<Guid> existingProductIds,
        CancellationToken ct)
    {
        var ids = items.Select(i => i.ProductId).Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var rows = await (
                from p in db.Products.AsNoTracking()
                join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
                where ids.Contains(p.Id)
                select new { p.Id, p.Sku, p.Name, p.IsActive, UnitCode = u.Code })
            .ToDictionaryAsync(x => x.Id, ct);

        foreach (var id in ids)
        {
            if (!rows.TryGetValue(id, out var row))
            {
                throw new DomainException("price_list_product_not_available",
                    "Uno o más artículos de la lista de precios no existen en esta empresa.");
            }

            if (!row.IsActive && !existingProductIds.Contains(id))
            {
                throw new DomainException("price_list_product_inactive",
                    $"El artículo '{row.Sku}' está inactivo. Elija artículos activos para nuevas escalas.");
            }
        }

        return rows.ToDictionary(kv => kv.Key, kv => (kv.Value.Sku, kv.Value.Name, kv.Value.UnitCode));
    }

    private async Task<Dictionary<Guid, (string Sku, string Name, string UnitCode)>> LoadProductHeadersAsync(
        IEnumerable<Guid> productIds, CancellationToken ct)
    {
        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        return await (
                from p in db.Products.AsNoTracking()
                join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
                where ids.Contains(p.Id)
                select new { p.Id, p.Sku, p.Name, UnitCode = u.Code })
            .ToDictionaryAsync(x => x.Id, x => (x.Sku, x.Name, x.UnitCode), ct);
    }

    private async Task SaveAsync(PriceList list, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolation.Is(ex))
        {
            throw DuplicateCode(list.Code);
        }
    }

    private static PriceListData ToData(SavePriceListRequest request) =>
        new(
            request.Code,
            request.Name,
            request.Description,
            request.ValidFrom,
            request.ValidTo,
            (request.Items ?? [])
                .Select(i => i is null
                    ? throw new DomainException("price_list_product_required", "Cada escala debe indicar un artículo válido.")
                    : new PriceListTierData(i.ProductId, i.MinQuantity, i.UnitPrice))
                .ToList());

    private static PriceListSummary ToSummary(PriceList list) =>
        new(list.Id, list.Code, list.Name, list.ValidFrom, list.ValidTo, list.IsActive);

    private static PriceListResponse ToResponse(
        PriceList list,
        Dictionary<Guid, (string Sku, string Name, string UnitCode)> productsById) =>
        new(
            list.Id,
            list.Code,
            list.Name,
            list.Description,
            list.ValidFrom,
            list.ValidTo,
            list.IsActive,
            list.Items
                .OrderBy(i => productsById.GetValueOrDefault(i.ProductId).Sku, StringComparer.Ordinal)
                .ThenBy(i => i.MinQuantity)
                .Select(i =>
                {
                    var header = productsById.GetValueOrDefault(i.ProductId, (Sku: string.Empty, Name: string.Empty, UnitCode: string.Empty));
                    return new PriceListTierResponse(i.Id, i.ProductId, header.Sku, header.Name, header.UnitCode, i.MinQuantity, i.UnitPrice);
                })
                .ToList());

    private static ConflictException DuplicateCode(string code) =>
        new("price_list_code_duplicated", $"Ya existe una lista de precios con el código '{code}' en esta empresa.");

    private DateOnly TodayInEcuador() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), EcuadorTimeZone).DateTime);
}
