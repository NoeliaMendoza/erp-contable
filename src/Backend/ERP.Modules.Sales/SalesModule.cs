using ERP.BuildingBlocks.Security;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Sales.Data;
using ERP.Modules.Sales.Services;
using ERP.Modules.Sales.Validators;
using ERP.Tributario.Sri;
using ERP.Tributario.Tax;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.Modules.Sales;

/// <summary>
/// Módulo Ventas y adaptación SRI (Integrante 3). Estado: <b>pendiente</b> (registro y catálogo de permisos).
/// Contabiliza a través de <c>IAccountingPostingService</c> y mueve stock a través de <c>IInventoryMovementService</c>.
/// </summary>
public static class SalesModule
{
    public const string Module = "sales";

    public static readonly ModuleDescriptor Descriptor = new(Module, "Ventas", "Integrante 3");

    public static IServiceCollection AddSalesModule(this IServiceCollection services, IConfiguration configuration)
    {
        _ = configuration;
        services.AddControllers().AddApplicationPart(typeof(SalesModule).Assembly);
        services.AddModuleDbContext<SalesDbContext>(configuration, SalesDbContext.Schema);
        // Tarifas de IVA sintéticas hasta verificar la fuente oficial (SaleService las necesita para calcular el IVA).
        services.AddSingleton<ITaxRateCatalogProvider, SalesTaxRateCatalogProvider>();
        services.AddSingleton<IAccessKeyGenerator, SriAccessKeyGenerator>();
        services.AddSingleton<IElectronicDocumentXmlBuilder, SriInvoiceXmlBuilder>();
        services.AddScoped<SaleService>();
        services.AddScoped<IBankCollectionDirectory, BankCollectionDirectory>();
        services.AddScoped<SalesReportService>();
        services.AddScoped<IAtsDocumentSource, SaleAtsDocumentSource>();
        services.AddScoped<CustomerService>();
        services.AddValidatorsFromAssemblyContaining<SaveCustomerRequestValidator>();
        services.AddSingleton<IPermissionProvider, SalesPermissionProvider>();
        return services;
    }
}

public static class SalesPermissions
{
    public const string CustomersRead = "sales.customers.read";
    public const string CustomersManage = "sales.customers.manage";
    public const string CustomersWrite = "sales.customers.write";
    public const string InvoicesRead = "sales.invoices.read";
    public const string InvoicesIssue = "sales.invoices.issue";
    public const string ReceivablesRead = "sales.receivables.read";
    public const string ReceivablesCollect = "sales.receivables.collect";
}

public sealed class SalesPermissionProvider : IPermissionProvider
{
    public IEnumerable<PermissionDefinition> GetPermissions() =>
    [
        new(SalesPermissions.CustomersRead, SalesModule.Module, "Consultar clientes"),
        new(SalesPermissions.CustomersWrite, SalesModule.Module, "Crear, editar y desactivar clientes"),
        new(SalesPermissions.CustomersManage, SalesModule.Module, "Administrar clientes"),
        new(SalesPermissions.InvoicesRead, SalesModule.Module, "Consultar documentos de venta"),
        new(SalesPermissions.InvoicesIssue, SalesModule.Module, "Emitir documentos de venta"),
        new(SalesPermissions.ReceivablesRead, SalesModule.Module, "Consultar cuentas por cobrar"),
        new(SalesPermissions.ReceivablesCollect, SalesModule.Module, "Registrar cobros de clientes"),
    ];
}
