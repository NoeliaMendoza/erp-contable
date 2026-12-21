using ERP.BuildingBlocks.Security;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Services;
using ERP.Modules.Inventory.Validators;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.Modules.Inventory;

/// <summary>
/// Módulo Inventario (responsable: Mendoza). Estado: catálogo de unidades, categorías y productos/servicios (INV-01) y
/// bodegas, entradas, salidas, existencias y kardex con costo promedio (INV-03) <b>implementados</b>.
/// </summary>
public static class InventoryModule
{
    public const string Module = "inventory";

    public static readonly ModuleDescriptor Descriptor = new(Module, "Inventario", "Mendoza");

    public static IServiceCollection AddInventoryModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddControllers().AddApplicationPart(typeof(InventoryModule).Assembly);
        services.AddModuleDbContext<InventoryDbContext>(configuration, InventoryDbContext.Schema);
        services.AddScoped<UnitService>();
        services.AddScoped<ProductService>();
        services.AddScoped<CategoryService>();
        services.AddScoped<WarehouseService>();
        services.AddScoped<StockReportService>();
        services.AddScoped<StockAdjustmentService>();
        services.AddScoped<PhysicalCountService>();
        services.AddScoped<ProductionRecipeService>();
        services.AddScoped<ProductionOrderService>();
        services.AddScoped<PriceListService>();
        services.AddScoped<LossPreventionService>();
        services.AddScoped<ILossPreventionAdvisor>(sp => sp.GetRequiredService<LossPreventionService>());
        services.AddScoped<IProductCatalog, ProductCatalog>();
        services.AddScoped<IPriceListCatalog>(sp => sp.GetRequiredService<PriceListService>());
        services.AddScoped<InventoryStockService>();
        services.AddScoped<IStockQueryService>(sp => sp.GetRequiredService<InventoryStockService>());
        services.AddScoped<IInventoryMovementService>(sp => sp.GetRequiredService<InventoryStockService>());
        services.AddScoped<IInventoryReturnService>(sp => sp.GetRequiredService<InventoryStockService>());
        services.AddValidatorsFromAssemblyContaining<SaveUnitRequestValidator>();
        services.AddSingleton<IPermissionProvider, InventoryPermissionProvider>();
        return services;
    }
}

public static class InventoryPermissions
{
    public const string ProductionRead = "inventory.production.read";
    public const string ProductionWrite = "inventory.production.write";
    public const string ProductionComplete = "inventory.production.complete";
    public const string ProductionCancel = "inventory.production.cancel";
    public const string UnitsRead = "inventory.units.read";
    public const string UnitsWrite = "inventory.units.write";
    public const string ProductsRead = "inventory.products.read";
    public const string ProductsWrite = "inventory.products.write";
    public const string CategoriesRead = "inventory.categories.read";
    public const string CategoriesWrite = "inventory.categories.write";
    public const string PriceListsRead = "inventory.pricelists.read";
    public const string PriceListsWrite = "inventory.pricelists.write";

    public const string WarehousesManage = "inventory.warehouses.manage";

    /// <summary>Permite registrar ajustes de inventario con asiento contable.</summary>
    public const string MovementsRegister = "inventory.movements.register";

    /// <summary>Bodegas, existencias y kardex (lectura).</summary>
    public const string KardexRead = "inventory.kardex.read";

    /// <summary>Consultar el panel anti-pérdidas (vencimientos, mercadería quieta, fechas comerciales).</summary>
    public const string LossPreventionRead = "inventory.losses.read";

    /// <summary>Crear y terminar ofertas anti-pérdidas.</summary>
    public const string PromotionsManage = "inventory.promotions.manage";
}

public sealed class InventoryPermissionProvider : IPermissionProvider
{
    public IEnumerable<PermissionDefinition> GetPermissions() =>
    [
        new(InventoryPermissions.ProductionRead, InventoryModule.Module, "Consultar recetas, órdenes y costos de producción"),
        new(InventoryPermissions.ProductionWrite, InventoryModule.Module, "Versionar recetas y crear órdenes de producción"),
        new(InventoryPermissions.ProductionComplete, InventoryModule.Module, "Terminar producción con inventario y asiento"),
        new(InventoryPermissions.ProductionCancel, InventoryModule.Module, "Anular producción con movimientos inversos"),
        new(InventoryPermissions.UnitsRead, InventoryModule.Module, "Consultar unidades de medida"),
        new(InventoryPermissions.UnitsWrite, InventoryModule.Module, "Crear, editar y desactivar unidades de medida"),
        new(InventoryPermissions.ProductsRead, InventoryModule.Module, "Consultar productos y servicios"),
        new(InventoryPermissions.ProductsWrite, InventoryModule.Module, "Crear, editar y desactivar productos y servicios"),
        new(InventoryPermissions.CategoriesRead, InventoryModule.Module, "Consultar categorías del catálogo"),
        new(InventoryPermissions.CategoriesWrite, InventoryModule.Module, "Crear, editar y desactivar categorías del catálogo"),
        new(InventoryPermissions.PriceListsRead, InventoryModule.Module, "Consultar listas de precios y precios sugeridos"),
        new(InventoryPermissions.PriceListsWrite, InventoryModule.Module, "Crear, editar y desactivar listas de precios"),
        new(InventoryPermissions.WarehousesManage, InventoryModule.Module, "Administrar bodegas"),
        new(InventoryPermissions.MovementsRegister, InventoryModule.Module, "Registrar movimientos de inventario"),
        new(InventoryPermissions.KardexRead, InventoryModule.Module, "Consultar kardex y existencias"),
        new(InventoryPermissions.LossPreventionRead, InventoryModule.Module, "Consultar el asistente anti-pérdidas"),
        new(InventoryPermissions.PromotionsManage, InventoryModule.Module, "Crear y terminar ofertas anti-pérdidas"),
    ];
}
