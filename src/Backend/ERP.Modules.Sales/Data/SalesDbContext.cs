using System.Text.Json;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Infrastructure.Tenancy;
using ERP.Modules.Sales.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ERP.Modules.Sales.Data;

public sealed class SalesDbContext(DbContextOptions<SalesDbContext> options, ITenantContext tenantContext)
    : TenantAwareDbContext(options, tenantContext)
{
    public const string Schema = "sales";
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<SaleLine> SaleLines => Set<SaleLine>();
    public DbSet<SaleLineComponent> SaleLineComponents => Set<SaleLineComponent>();
    public DbSet<SaleReturn> SaleReturns => Set<SaleReturn>();
    public DbSet<SaleReturnLine> SaleReturnLines => Set<SaleReturnLine>();
    public DbSet<SalesInvoiceSequence> InvoiceSequences => Set<SalesInvoiceSequence>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<SalesProforma> Proformas => Set<SalesProforma>();
    public DbSet<SalesProformaLine> ProformaLines => Set<SalesProformaLine>();
    public DbSet<SalesOrder> Orders => Set<SalesOrder>();
    public DbSet<SalesOrderLine> OrderLines => Set<SalesOrderLine>();
    public DbSet<SalesOrderDelivery> Deliveries => Set<SalesOrderDelivery>();
    public DbSet<SalesOrderDeliveryLine> DeliveryLines => Set<SalesOrderDeliveryLine>();
    public DbSet<SaleCollection> SaleCollections => Set<SaleCollection>();
    public DbSet<SaleReceivedWithholding> ReceivedWithholdings => Set<SaleReceivedWithholding>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Sale>(b =>
        {
            b.ToTable("sales", table => table.HasCheckConstraint("ck_sales_credit_due_date",
                "(is_credit = TRUE AND due_date IS NOT NULL) OR (is_credit = FALSE AND due_date IS NULL)"));
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            b.Property(x => x.Number).HasMaxLength(30).IsRequired();
            b.Property(x => x.CustomerName).HasMaxLength(200).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(x => new { x.TenantId, x.CustomerId, x.DueDate });
            b.Property(x => x.AccessKey).HasMaxLength(49);
            b.Property(x => x.EstablishmentCode).HasMaxLength(3);
            b.Property(x => x.EmissionPointCode).HasMaxLength(3);
            b.Property(x => x.InvoiceSchemaVersion).HasMaxLength(10);
            b.HasIndex(x => new { x.TenantId, x.AccessKey }).IsUnique();
            b.Property(x => x.Subtotal).HasPrecision(18, 2);
            b.Property(x => x.TaxTotal).HasPrecision(18, 2);
            b.Property(x => x.Total).HasPrecision(18, 2);
            b.Property(x => x.FiscalDocument).HasColumnType("jsonb").HasConversion(
                document => JsonSerializer.Serialize(document, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<SaleFiscalDocument>(json, (JsonSerializerOptions?)null));
        });
        modelBuilder.Entity<SaleReceivedWithholding>(b =>
        {
            b.ToTable("received_withholdings", table => table.HasCheckConstraint("ck_received_withholdings_amount",
                "income_tax >= 0 AND vat >= 0 AND (income_tax > 0 OR vat > 0)"));
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.SaleId, x.Authorization }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.WithholdingDate });
            b.Property(x => x.Authorization).HasMaxLength(49).IsRequired();
            b.Property(x => x.IncomeTax).HasPrecision(18, 2);
            b.Property(x => x.Vat).HasPrecision(18, 2);
            b.HasOne<Sale>().WithMany().HasForeignKey(x => new { x.TenantId, x.SaleId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<SaleCollection>(b =>
        {
            b.ToTable("sale_collections", table =>
            {
                table.HasCheckConstraint("ck_sale_collections_amount", "amount > 0 AND balance_after >= 0");
                table.HasCheckConstraint("ck_sale_collections_reference", "length(btrim(reference)) > 0");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.JournalEntryId }).IsUnique();
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.Property(x => x.BalanceAfter).HasPrecision(18, 2);
            b.Property(x => x.Reference).HasMaxLength(SaleCollection.ReferenceMaxLength).IsRequired();
            b.HasOne<Sale>().WithMany().HasForeignKey(x => new { x.TenantId, x.SaleId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<SalesInvoiceSequence>(b =>
        {
            b.ToTable("invoice_sequences", t => t.HasCheckConstraint("ck_invoice_sequences_number", "last_number >= 0 AND last_number <= 999999999"));
            b.HasKey(x => new { x.TenantId, x.EstablishmentId, x.EmissionPointId, x.DocumentTypeCode });
            b.Property(x => x.DocumentTypeCode).HasMaxLength(2).IsRequired();
        });
        modelBuilder.Entity<SaleLine>(b =>
        {
            b.Property(x => x.LotAllocationsJson).HasColumnType("jsonb");
            b.ToTable("sale_lines");
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.SaleId, x.Id });
            b.Property(x => x.Sku).HasMaxLength(40).IsRequired();
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.Quantity).HasPrecision(18, 4);
            b.Property(x => x.UnitPrice).HasPrecision(18, 4);
            b.Property(x => x.Discount).HasPrecision(18, 2);
            b.Property(x => x.TaxRate).HasPrecision(8, 4);
            b.Property(x => x.TaxAmount).HasPrecision(18, 2);
            b.Property(x => x.LineTotal).HasPrecision(18, 2);
            b.Property(x => x.PriceListCode).HasMaxLength(30);
            b.Property(x => x.SuggestedUnitPrice).HasPrecision(18, 4);
            b.HasOne<Sale>().WithMany(s => s.Lines).HasForeignKey(x => new { x.TenantId, x.SaleId })
                .HasPrincipalKey(s => new { s.TenantId, s.Id }).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SaleLineComponent>(b =>
        {
            b.ToTable("sale_line_components", t =>
            {
                t.HasCheckConstraint(
                    "ck_sale_line_components_quantities",
                    "quantity_per_kit > 0 AND total_quantity > 0");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.SaleLineId, x.ComponentProductId }).IsUnique();
            b.Property(x => x.ComponentSku).HasMaxLength(40).IsRequired();
            b.Property(x => x.ComponentName).HasMaxLength(200).IsRequired();
            b.Property(x => x.QuantityPerKit).HasPrecision(18, 4);
            b.Property(x => x.TotalQuantity).HasPrecision(18, 4);
            b.HasOne<SaleLine>().WithMany(l => l.Components)
                .HasForeignKey(x => new { x.TenantId, x.SaleId, x.SaleLineId })
                .HasPrincipalKey(l => new { l.TenantId, l.SaleId, l.Id })
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Sale>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.SaleId })
                .HasPrincipalKey(s => new { s.TenantId, s.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SaleReturn>(b =>
        {
            b.ToTable("sale_returns", t =>
            {
                t.HasCheckConstraint("ck_sale_returns_reason", "length(btrim(reason)) > 0");
                t.HasCheckConstraint("ck_sale_returns_stock_cost", "stock_cost >= 0");
            });
            b.HasKey(x => new { x.TenantId, x.Id });
            b.HasAlternateKey(x => new { x.TenantId, x.SaleId, x.Id });
            b.Property(x => x.Reason).HasMaxLength(200).IsRequired();
            b.Property(x => x.StockCost).HasPrecision(18, 2);
            b.HasOne<Sale>().WithMany().HasForeignKey(x => new { x.TenantId, x.SaleId })
                .HasPrincipalKey(s => new { s.TenantId, s.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<SaleReturnLine>(b =>
        {
            b.Property(x => x.LotAllocationsJson).HasColumnType("jsonb");
            b.ToTable("sale_return_lines", t =>
            {
                t.HasCheckConstraint("ck_sale_return_lines_amounts", "quantity > 0 AND subtotal >= 0 AND tax >= 0 AND discount >= 0");
            });
            b.HasKey(x => new { x.TenantId, x.SaleReturnId, x.SaleLineId });
            b.Property(x => x.Quantity).HasPrecision(18, 4);
            b.Property(x => x.Subtotal).HasPrecision(18, 2);
            b.Property(x => x.Tax).HasPrecision(18, 2);
            b.Property(x => x.Discount).HasPrecision(18, 2);
            b.HasOne<SaleReturn>().WithMany(s => s.Lines).HasForeignKey(x => new { x.TenantId, x.SaleId, x.SaleReturnId })
                .HasPrincipalKey(s => new { s.TenantId, s.SaleId, s.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<SaleLine>().WithMany().HasForeignKey(x => new { x.TenantId, x.SaleId, x.SaleLineId })
                .HasPrincipalKey(s => new { s.TenantId, s.SaleId, s.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Customer>(b =>
        {
            b.ToTable("customers");
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.IdentificationType, x.IdentificationNumber }).IsUnique();
            b.Property(x => x.IdentificationType).HasMaxLength(2).IsRequired();
            b.Property(x => x.IdentificationNumber).HasMaxLength(Customer.IdentificationNumberMaxLength).IsRequired();
            b.Property(x => x.Name).HasMaxLength(Customer.NameMaxLength).IsRequired();
            b.Property(x => x.Email).HasMaxLength(Customer.EmailMaxLength);
            b.Property(x => x.Phone).HasMaxLength(Customer.PhoneMaxLength);
            b.Property(x => x.Address).HasMaxLength(Customer.AddressMaxLength);
        });
        modelBuilder.Entity<SalesProforma>(b =>
        {
            b.ToTable("proformas", table => table.HasCheckConstraint("ck_sales_proformas_validity", "valid_until >= created_on"));
            b.HasKey(x => new { x.TenantId, x.Id });
            b.HasOne<Customer>().WithMany().HasForeignKey(x => new { x.TenantId, x.CustomerId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.CustomerName).HasMaxLength(200).IsRequired();
            b.Property(x => x.Subtotal).HasPrecision(18, 2);
            b.Property(x => x.TaxTotal).HasPrecision(18, 2);
            b.Property(x => x.Total).HasPrecision(18, 2);
            b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => new { x.TenantId, x.ProformaId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        modelBuilder.Entity<SalesProformaLine>(b =>
        {
            b.ToTable("proforma_lines", table => table.HasCheckConstraint("ck_sales_proforma_lines_amounts",
                "quantity > 0 AND unit_price >= 0 AND discount >= 0 AND subtotal >= 0 AND tax_amount >= 0 AND total >= 0"));
            b.HasKey(x => new { x.TenantId, x.ProformaId, x.Id });
            b.Property(x => x.Sku).HasMaxLength(40).IsRequired();
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.Quantity).HasPrecision(18, 4);
            b.Property(x => x.UnitPrice).HasPrecision(18, 4);
            b.Property(x => x.Discount).HasPrecision(18, 2);
            b.Property(x => x.TaxRate).HasPrecision(8, 4);
            b.Property(x => x.Subtotal).HasPrecision(18, 2);
            b.Property(x => x.TaxAmount).HasPrecision(18, 2);
            b.Property(x => x.Total).HasPrecision(18, 2);
        });
        modelBuilder.Entity<SalesOrder>(b =>
        {
            b.ToTable("orders", table => table.HasCheckConstraint("ck_sales_orders_due_date",
                "(is_credit = TRUE AND due_date IS NOT NULL) OR (is_credit = FALSE AND due_date IS NULL)"));
            b.HasKey(x => new { x.TenantId, x.Id });
            b.HasOne<SalesProforma>().WithMany().HasForeignKey(x => new { x.TenantId, x.ProformaId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Customer>().WithMany().HasForeignKey(x => new { x.TenantId, x.CustomerId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.CustomerName).HasMaxLength(200).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.ReviewDecision).HasMaxLength(20);
            b.Property(x => x.ReviewReason).HasMaxLength(300);
            b.Property(x => x.CloseReason).HasMaxLength(300);
            b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => new { x.TenantId, x.OrderId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasMany(x => x.Deliveries).WithOne().HasForeignKey(x => new { x.TenantId, x.OrderId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.Navigation(x => x.Deliveries).HasField("_deliveries").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(x => new { x.TenantId, x.Status, x.OrderedOn });
        });
        modelBuilder.Entity<SalesOrderLine>(b =>
        {
            b.ToTable("order_lines", table => table.HasCheckConstraint("ck_sales_order_lines_quantities",
                "quantity > 0 AND delivered_quantity >= 0 AND cancelled_quantity >= 0 AND delivered_quantity + cancelled_quantity <= quantity"));
            b.HasKey(x => new { x.TenantId, x.OrderId, x.Id });
            b.Property(x => x.Sku).HasMaxLength(40).IsRequired();
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.Quantity).HasPrecision(18, 4);
            b.Property(x => x.DeliveredQuantity).HasPrecision(18, 4);
            b.Property(x => x.CancelledQuantity).HasPrecision(18, 4);
            b.Property(x => x.UnitPrice).HasPrecision(18, 4);
            b.Property(x => x.Discount).HasPrecision(18, 2);
            b.Property(x => x.DeliveredDiscount).HasPrecision(18, 2);
            b.Property(x => x.TaxRate).HasPrecision(8, 4);
            b.Property(x => x.Subtotal).HasPrecision(18, 2);
            b.Property(x => x.TaxAmount).HasPrecision(18, 2);
            b.Property(x => x.Total).HasPrecision(18, 2);
        });
        modelBuilder.Entity<SalesOrderDelivery>(b =>
        {
            b.ToTable("order_deliveries");
            b.HasKey(x => new { x.TenantId, x.Id });
            b.HasAlternateKey(x => new { x.TenantId, x.OrderId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            b.Property(x => x.IdempotencyKey).HasMaxLength(100).IsRequired();
            b.Property(x => x.RequestHash).HasMaxLength(64).IsRequired();
            b.HasOne<Sale>().WithMany().HasForeignKey(x => new { x.TenantId, x.SaleId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => new { x.TenantId, x.OrderId, x.DeliveryId })
                .HasPrincipalKey(x => new { x.TenantId, x.OrderId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        modelBuilder.Entity<SalesOrderDeliveryLine>(b =>
        {
            b.ToTable("order_delivery_lines", table => table.HasCheckConstraint("ck_sales_order_delivery_lines_amounts",
                "quantity > 0 AND subtotal >= 0 AND tax_amount >= 0 AND total >= 0"));
            b.HasKey(x => new { x.TenantId, x.OrderId, x.DeliveryId, x.Id });
            b.HasOne<SalesOrderLine>().WithMany().HasForeignKey(x => new { x.TenantId, x.OrderId, x.OrderLineId })
                .HasPrincipalKey(x => new { x.TenantId, x.OrderId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.Sku).HasMaxLength(40).IsRequired();
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.Quantity).HasPrecision(18, 4);
            b.Property(x => x.UnitPrice).HasPrecision(18, 4);
            b.Property(x => x.Discount).HasPrecision(18, 2);
            b.Property(x => x.TaxRate).HasPrecision(8, 4);
            b.Property(x => x.Subtotal).HasPrecision(18, 2);
            b.Property(x => x.TaxAmount).HasPrecision(18, 2);
            b.Property(x => x.Total).HasPrecision(18, 2);
        });
        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class SalesDesignTimeFactory : IDesignTimeDbContextFactory<SalesDbContext>
{
    public SalesDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<SalesDbContext>();
        PersistenceRegistration.ConfigureNpgsql(builder, "Host=localhost;Database=erp_design_time", SalesDbContext.Schema);
        return new SalesDbContext(builder.Options, TenantSession.ForSystem());
    }
}
