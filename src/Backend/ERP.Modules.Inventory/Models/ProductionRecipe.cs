using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Modules.Accounting.Contracts;

namespace ERP.Modules.Inventory.Models;

public sealed class ProductionRecipe : ITenantOwned
{
    private readonly List<ProductionRecipeComponent> _components = [];
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid FamilyId { get; private set; }
    public Guid? PreviousVersionId { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public int Version { get; private set; }
    public bool IsActive { get; private set; }
    public Guid ProductId { get; private set; }
    public decimal Yield { get; private set; }
    public decimal WastePercent { get; private set; }
    public decimal IndirectCost { get; private set; }
    public string MaterialsAccount { get; private set; } = string.Empty;
    public string FinishedGoodsAccount { get; private set; } = string.Empty;
    public string? OverheadAccount { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public DateTimeOffset? StatusChangedAtUtc { get; private set; }
    public Guid? StatusChangedBy { get; private set; }
    public IReadOnlyList<ProductionRecipeComponent> Components => _components;
    public ProductionAccounts Accounts => new(MaterialsAccount, FinishedGoodsAccount, OverheadAccount);

    public static ProductionRecipe Create(Guid id, Guid tenantId, Guid familyId, Guid? previousVersionId, int version,
        string code, string name, Guid productId, decimal yield, decimal wastePercent, decimal indirectCost,
        ProductionAccounts accounts, IReadOnlyList<(Guid ProductId, decimal Quantity)> components, DateTimeOffset now, Guid? actor)
    {
        if (id == Guid.Empty || productId == Guid.Empty || familyId == Guid.Empty || version < 1
            || wastePercent < 0m || wastePercent >= 100m || decimal.Round(wastePercent, 4) != wastePercent
            || components.Count is 0 or > 100 || components.Any(c => c.ProductId == Guid.Empty || c.ProductId == productId)
            || components.Select(c => c.ProductId).Distinct().Count() != components.Count)
        { throw new DomainException("production_recipe_invalid", "La receta requiere producto, versión, componentes distintos del terminado y merma entre 0 y menos de 100 %."); }
        var a = ProductionRules.Accounts(accounts);
        var recipe = new ProductionRecipe
        {
            Id = id,
            TenantId = tenantId,
            FamilyId = familyId,
            PreviousVersionId = previousVersionId,
            Version = version,
            Code = ProductionRules.Code(code),
            Name = ProductionRules.Text(name),
            ProductId = productId,
            Yield = ProductionRules.Quantity(yield),
            WastePercent = wastePercent,
            IndirectCost = ProductionRules.Money(indirectCost),
            MaterialsAccount = a.Materials,
            FinishedGoodsAccount = a.FinishedGoods,
            OverheadAccount = a.Overhead,
            IsActive = true,
            CreatedAtUtc = now,
            CreatedBy = actor,
        };
        foreach (var c in components.OrderBy(c => c.ProductId))
        { recipe._components.Add(new ProductionRecipeComponent(tenantId, id, c.ProductId, ProductionRules.Quantity(c.Quantity))); }
        return recipe;
    }

    public void SetActive(bool active, DateTimeOffset now, Guid? actor)
    { IsActive = active; StatusChangedAtUtc = now; StatusChangedBy = actor; }
}

public sealed class ProductionRecipeComponent : ITenantOwned
{
    private ProductionRecipeComponent() { }
    internal ProductionRecipeComponent(Guid tenantId, Guid recipeId, Guid productId, decimal quantity)
    { TenantId = tenantId; RecipeId = recipeId; ProductId = productId; Quantity = quantity; }
    public Guid TenantId { get; private set; }
    public Guid RecipeId { get; private set; }
    public Guid ProductId { get; private set; }
    public decimal Quantity { get; private set; }
}
