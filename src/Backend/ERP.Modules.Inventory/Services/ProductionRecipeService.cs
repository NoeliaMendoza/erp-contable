using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

public sealed class ProductionRecipeService(InventoryDbContext db, ITenantContext tenant, TimeProvider clock,
    SharedTenantTransactionContext shared, IProductionAccountingService accounting)
{
    public Task<ProductionOptionsResponse> OptionsAsync(CancellationToken ct) => db.InTenantTransactionAsync(shared, async token =>
    {
        var eligible = db.Products.Where(p => p.IsActive && p.TracksInventory && p.Kind == ProductKind.Product);
        var products = await ProductionQueries.Products(db, eligible).ToListAsync(token);
        var warehouses = await db.Warehouses.AsNoTracking().Where(w => w.IsActive).OrderBy(w => w.Code)
            .Select(w => new ProductionWarehouseOption(w.Id, w.Code, w.Name, w.IsDefault)).ToListAsync(token);
        return new ProductionOptionsResponse(products, warehouses, await accounting.GetAccountsAsync(token));
    }, ct);

    public Task<PagedResult<ProductionRecipeResponse>> ListAsync(PageRequest page, bool? active, Guid? familyId, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var query = db.ProductionRecipes.AsNoTracking();
            if (active.HasValue) { query = query.Where(r => r.IsActive == active); }
            if (familyId.HasValue) { query = query.Where(r => r.FamilyId == familyId); }
            if (page.Term is { } term)
            {
                var pattern = ProductionQueries.Pattern(term);
                query = query.Where(r => EF.Functions.ILike(r.Code, pattern, "\\") || EF.Functions.ILike(r.Name, pattern, "\\"));
            }
            var count = await query.CountAsync(token);
            var recipes = await query.Include(r => r.Components).OrderBy(r => r.Code).ThenByDescending(r => r.Version)
                .Skip(page.Skip).Take(page.SafePageSize).ToListAsync(token);
            var names = await NamesAsync(recipes.SelectMany(r => r.Components.Select(c => c.ProductId).Append(r.ProductId)), token);
            return new PagedResult<ProductionRecipeResponse>(recipes.Select(r => Response(r, names)).ToList(), count, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<ProductionRecipeResponse> GetAsync(Guid id, CancellationToken ct) => db.InTenantTransactionAsync(shared, async token =>
    {
        var recipe = await db.ProductionRecipes.AsNoTracking().Include(r => r.Components).SingleOrDefaultAsync(r => r.Id == id, token)
            ?? throw new NotFoundException("Versión de receta", id);
        return Response(recipe, await NamesAsync(recipe.Components.Select(c => c.ProductId).Append(recipe.ProductId), token));
    }, ct);

    public Task<ProductionRecipeResponse> SaveAsync(Guid? previousId, SaveProductionRecipeRequest request, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(shared, async token =>
        {
            if (request.Components is null || request.Components.Any(c => c is null))
            { throw new DomainException("production_recipe_invalid", "Indique los componentes de la receta."); }
            var code = ProductionRules.Code(request.Code);
            await LockCodeAsync(code, token);
            var previous = previousId.HasValue ? await db.ProductionRecipes.AsNoTracking().SingleOrDefaultAsync(r => r.Id == previousId, token)
                ?? throw new NotFoundException("Versión de receta", previousId.Value) : null;
            if (previous is not null && previous.Code != code) { throw new ConflictException("production_recipe_code_immutable", "Una versión conserva el código de su receta."); }
            var existing = await db.ProductionRecipes.AsNoTracking().Include(r => r.Components).SingleOrDefaultAsync(r => r.Id == request.Id, token);
            var version = existing?.Version ?? (previous is null ? 1 : await db.ProductionRecipes.Where(r => r.FamilyId == previous.FamilyId).MaxAsync(r => r.Version, token) + 1);
            var candidate = ProductionRecipe.Create(request.Id, tenant.RequireTenantId(), previous?.FamilyId ?? request.Id, previousId,
                version, code, request.Name, request.ProductId, request.Yield, request.WastePercent, request.IndirectCost, request.Accounts,
                request.Components.Select(c => (c.ProductId, c.Quantity)).ToList(), clock.GetUtcNow(), tenant.UserId);
            if (existing is not null)
            {
                if (!SameDefinition(existing, candidate)) { throw new ConflictException("production_recipe_id_conflict", "Este identificador ya corresponde a otra definición de receta."); }
                return (await GetAsync(existing.Id, token)) with { AlreadyProcessed = true };
            }
            if (previous is null && await db.ProductionRecipes.AnyAsync(r => r.Code == code, token))
            { throw new ConflictException("production_recipe_code_exists", "El código ya existe; cree una versión desde la receta existente."); }
            if (previous is not null && version != previous.Version + 1)
            { throw new ConflictException("production_recipe_not_latest", "Cree la nueva versión desde la última versión de la receta."); }
            await ProductionQueries.EnsureProductsAsync(db, candidate.Components.Select(c => c.ProductId).Append(candidate.ProductId), token);
            await accounting.ValidateAsync(candidate.Accounts, candidate.IndirectCost > 0m, token);
            var activeVersions = await db.ProductionRecipes.Where(r => r.Code == code && r.IsActive).ToListAsync(token);
            foreach (var old in activeVersions) { old.SetActive(false, clock.GetUtcNow(), tenant.UserId); }
            await db.SaveChangesAsync(token);
            db.ProductionRecipes.Add(candidate);
            await db.SaveChangesAsync(token);
            return await GetAsync(candidate.Id, token);
        }, ct);

    public Task<ProductionRecipeResponse> StatusAsync(Guid id, bool active, CancellationToken ct) => db.InTenantTransactionAsync(shared, async token =>
    {
        var code = await db.ProductionRecipes.Where(r => r.Id == id).Select(r => r.Code).SingleOrDefaultAsync(token)
            ?? throw new NotFoundException("Versión de receta", id);
        await LockCodeAsync(code, token);
        var recipe = await db.ProductionRecipes.SingleAsync(r => r.Id == id, token);
        if (active && await db.ProductionRecipes.AnyAsync(r => r.Code == code && r.Id != id && r.IsActive, token))
        { throw new ConflictException("production_recipe_active_version_exists", "Solo puede haber una versión activa de cada receta."); }
        recipe.SetActive(active, clock.GetUtcNow(), tenant.UserId);
        await db.SaveChangesAsync(token);
        return await GetAsync(id, token);
    }, ct);

    private Task<int> LockCodeAsync(string code, CancellationToken ct) => db.Database.ExecuteSqlAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({$"production-recipe:{tenant.RequireTenantId():D}:{code}"}, 0))", ct);
    private async Task<Dictionary<Guid, ProductionProductOption>> NamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    { var keys = ids.Distinct().ToArray(); return await ProductionQueries.Products(db, db.Products.Where(p => keys.Contains(p.Id))).ToDictionaryAsync(p => p.Id, ct); }
    private static bool SameDefinition(ProductionRecipe a, ProductionRecipe b) => a.FamilyId == b.FamilyId && a.PreviousVersionId == b.PreviousVersionId
        && a.Code == b.Code && a.Name == b.Name && a.ProductId == b.ProductId && a.Yield == b.Yield && a.WastePercent == b.WastePercent
        && a.IndirectCost == b.IndirectCost && a.Accounts == b.Accounts
        && a.Components.OrderBy(c => c.ProductId).Select(c => (c.ProductId, c.Quantity)).SequenceEqual(b.Components.Select(c => (c.ProductId, c.Quantity)));
    private static ProductionRecipeResponse Response(ProductionRecipe r, Dictionary<Guid, ProductionProductOption> names)
    {
        var p = names[r.ProductId];
        return new(r.Id, r.FamilyId, r.PreviousVersionId, r.Code, r.Name, r.Version, r.IsActive, r.ProductId, p.Code, p.Name, p.Unit,
            r.Yield, r.WastePercent, r.IndirectCost, r.Accounts,
            r.Components.OrderBy(c => c.ProductId).Select(c => new ProductionRecipeMaterialResponse(c.ProductId, names[c.ProductId].Code, names[c.ProductId].Name, names[c.ProductId].Unit, c.Quantity)).ToList(),
            r.CreatedAtUtc, r.CreatedBy, r.StatusChangedAtUtc, r.StatusChangedBy);
    }
}
