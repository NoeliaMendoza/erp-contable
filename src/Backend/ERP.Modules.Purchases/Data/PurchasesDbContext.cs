
using System.Text.Json;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Infrastructure.Tenancy;
using ERP.Modules.Purchases.Models;
using ERP.Tributario.Identification;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ERP.Modules.Purchases.Data;

/// <summary>
/// Contexto de persistencia del módulo Purchases.
/// Utiliza el esquema purchases de PostgreSQL.
/// </summary>
public sealed class PurchasesDbContext(
    DbContextOptions<PurchasesDbContext> options,
    ITenantContext tenantContext)
    : TenantAwareDbContext(options, tenantContext)
{
    public const string Schema = "purchases";

    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Purchase> Purchases => Set<Purchase>();
    public DbSet<PurchaseLine> PurchaseLines => Set<PurchaseLine>();
    public DbSet<PurchaseLineLot> PurchaseLineLots => Set<PurchaseLineLot>();
    public DbSet<PurchaseLineSerial> PurchaseLineSerials => Set<PurchaseLineSerial>();
    public DbSet<PurchasePayment> PurchasePayments => Set<PurchasePayment>();
    public DbSet<PurchaseBankAccount> BankAccounts => Set<PurchaseBankAccount>();
    public DbSet<PurchaseBankMovement> BankMovements => Set<PurchaseBankMovement>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Supplier>(b =>
        {
            var supplierTypes = string.Join(", ", EcuadorIdentificationCatalog.ForSuppliers
                .Select(type => $"'{type.SriCode}'"));
            b.ToTable("suppliers", table =>
            {
                table.HasCheckConstraint("ck_suppliers_identification_type", $"identification_type IN ({supplierTypes})");
                table.HasCheckConstraint("ck_suppliers_identification_number_nonempty", "length(btrim(identification_number)) > 0");
                table.HasCheckConstraint("ck_suppliers_name_nonempty", "length(btrim(name)) > 0");
            });

            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });

            b.HasIndex(x => new
            {
                x.TenantId,
                x.IdentificationType,
                x.IdentificationNumber
            }).IsUnique().HasDatabaseName("ux_suppliers_tenant_identification");

            b.Property(x => x.IdentificationType)
                .HasMaxLength(Supplier.IdentificationTypeMaxLength)
                .IsRequired();

            b.Property(x => x.IdentificationNumber)
                .HasColumnType("text")
                .IsRequired();

            b.Property(x => x.Name)
                .HasMaxLength(Supplier.NameMaxLength)
                .IsRequired();

            b.Property(x => x.Email)
                .HasMaxLength(Supplier.EmailMaxLength);

            b.Property(x => x.Phone)
                .HasMaxLength(Supplier.PhoneMaxLength);

            b.Property(x => x.Address)
                .HasMaxLength(Supplier.AddressMaxLength);
        });

        modelBuilder.Entity<Purchase>(b =>
        {
            b.ToTable("purchases", table =>
            {
                table.HasCheckConstraint("ck_purchases_total_cost_nonnegative", "total_cost >= 0");
                table.HasCheckConstraint("ck_purchases_number_nonempty", "length(btrim(number)) > 0");
            });
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.Number }).IsUnique()
                .HasDatabaseName("ux_purchases_tenant_number");
            b.Property(x => x.Number).HasMaxLength(30).IsRequired();
            b.Property(x => x.SupplierName).HasMaxLength(200).IsRequired();
            b.Property(x => x.PayableAccountCode).HasMaxLength(40);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            b.Property(x => x.TotalCost).HasPrecision(18, 2);
            b.Property(x => x.FiscalDocument).HasColumnType("jsonb").HasConversion(
                document => JsonSerializer.Serialize(document, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<PurchaseFiscalDocument>(json, (JsonSerializerOptions?)null));
            b.Ignore(x => x.ReceiptIdempotencyKey);
            b.HasOne<Supplier>().WithMany().HasForeignKey(x => new { x.TenantId, x.SupplierId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchaseBankAccount>(b =>
        {
            b.ToTable("bank_accounts");
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.Property(x => x.Name).HasMaxLength(PurchaseBankAccount.NameMaxLength).IsRequired();
            b.Property(x => x.LastFour).HasMaxLength(4).IsRequired();
            b.Property(x => x.LedgerAccountCode).HasMaxLength(PurchaseBankAccount.LedgerCodeMaxLength).IsRequired();
        });

        modelBuilder.Entity<PurchaseBankMovement>(b =>
        {
            b.ToTable("bank_movements", table =>
            {
                table.HasCheckConstraint("ck_bank_movements_nonzero_amount", "amount <> 0");
                table.HasCheckConstraint("ck_bank_movements_discard",
                    "(discarded_at_utc IS NULL AND discard_reason IS NULL AND discarded_by IS NULL) OR (discarded_at_utc IS NOT NULL AND discard_reason IS NOT NULL AND length(btrim(discard_reason)) > 0 AND reconciled_at_utc IS NULL)");
                table.HasCheckConstraint("ck_bank_movements_reconciliation",
                    """
                    (purchase_payment_id IS NULL AND journal_entry_id IS NULL AND journal_line_number IS NULL AND reconciled_at_utc IS NULL AND reconciled_by IS NULL)
                    OR (purchase_payment_id IS NOT NULL AND journal_entry_id IS NULL AND journal_line_number IS NULL AND reconciled_at_utc IS NOT NULL AND amount < 0)
                    OR (purchase_payment_id IS NULL AND journal_entry_id IS NOT NULL AND journal_line_number IS NOT NULL AND journal_line_number > 0 AND reconciled_at_utc IS NOT NULL)
                    """);
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.BankAccountId, x.Date, x.ReferenceKey, x.Amount }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.PurchasePaymentId }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.JournalEntryId, x.JournalLineNumber }).IsUnique()
                .HasFilter("journal_entry_id IS NOT NULL");
            b.Property(x => x.Reference).HasMaxLength(PurchasePaymentDetails.ReferenceMaxLength).IsRequired();
            b.Property(x => x.ReferenceKey).HasMaxLength(PurchasePaymentDetails.ReferenceMaxLength).IsRequired();
            b.Property(x => x.Description).HasMaxLength(PurchaseBankMovement.DescriptionMaxLength).IsRequired();
            b.Property(x => x.DiscardReason).HasMaxLength(PurchaseBankMovement.DiscardReasonMaxLength);
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.HasOne<PurchaseBankAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.BankAccountId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<PurchasePayment>().WithMany().HasForeignKey(x => new { x.TenantId, x.PurchasePaymentId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchasePayment>(b =>
        {
            b.ToTable("purchase_payments", table =>
            {
                table.HasCheckConstraint("ck_purchase_payments_positive_amount", "amount > 0");
                table.HasCheckConstraint("ck_purchase_payments_nonnegative_balance", "balance_after >= 0");
                table.HasCheckConstraint("ck_purchase_payments_method_details",
                    "(method = 'Cash' AND bank_account_id IS NULL) OR (method = 'BankTransfer' AND bank_account_id IS NOT NULL AND reference IS NOT NULL AND length(btrim(reference)) > 0)");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.Property(x => x.BalanceAfter).HasPrecision(18, 2);
            b.Property(x => x.Method).HasConversion<string>().HasMaxLength(16).HasDefaultValue(PurchasePaymentMethod.Cash);
            b.Property(x => x.Reference).HasMaxLength(PurchasePaymentDetails.ReferenceMaxLength);
            b.HasOne<PurchaseBankAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.BankAccountId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Purchase>().WithMany().HasForeignKey(x => new { x.TenantId, x.PurchaseId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchaseLine>(b =>
        {
            b.ToTable("purchase_lines", table =>
            {
                table.HasCheckConstraint("ck_purchase_lines_quantity_positive", "quantity > 0");
                table.HasCheckConstraint("ck_purchase_lines_unit_cost_nonnegative", "unit_cost >= 0");
                table.HasCheckConstraint("ck_purchase_lines_line_cost_nonnegative", "line_cost >= 0");
            });
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.PurchaseId, x.ProductId }).IsUnique()
                .HasDatabaseName("ux_purchase_lines_purchase_product");
            b.Property(x => x.Code).HasMaxLength(40).IsRequired();
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.UnitCode).HasMaxLength(20).IsRequired();
            b.Property(x => x.Quantity).HasPrecision(18, 4);
            b.Property(x => x.UnitCost).HasPrecision(18, 4);
            b.Property(x => x.LineCost).HasPrecision(18, 2);
            b.HasOne<Purchase>().WithMany(x => x.Lines).HasForeignKey(x => new { x.TenantId, x.PurchaseId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PurchaseLineLot>(b =>
        {
            b.ToTable("purchase_line_lots", table =>
            {
                table.HasCheckConstraint("ck_purchase_line_lots_quantity", "quantity > 0 AND length(btrim(lot_code)) > 0");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.PurchaseLineId, x.LotCode }).IsUnique();
            b.Property(x => x.LotCode).HasMaxLength(40).IsRequired();
            b.Property(x => x.Quantity).HasPrecision(18, 4);
            b.HasOne<Purchase>().WithMany().HasForeignKey(x => new { x.TenantId, x.PurchaseId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<PurchaseLine>().WithMany(x => x.Lots).HasForeignKey(x => new { x.TenantId, x.PurchaseLineId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PurchaseLineSerial>(b =>
        {
            b.ToTable("purchase_line_serials", table =>
            {
                table.HasCheckConstraint("ck_purchase_line_serials_number", "length(btrim(serial_number)) > 0");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.PurchaseLineId, x.SerialNumber }).IsUnique();
            b.Property(x => x.SerialNumber).HasMaxLength(60).IsRequired();
            b.HasOne<Purchase>().WithMany().HasForeignKey(x => new { x.TenantId, x.PurchaseId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<PurchaseLine>().WithMany(x => x.Serials).HasForeignKey(x => new { x.TenantId, x.PurchaseLineId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        });

        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>
/// Factory utilizada por dotnet ef para generar migraciones.
/// </summary>
internal sealed class PurchasesDesignTimeFactory
    : IDesignTimeDbContextFactory<PurchasesDbContext>
{
    public PurchasesDbContext CreateDbContext(string[] args)
    {
        var builder =
            new DbContextOptionsBuilder<PurchasesDbContext>();

        PersistenceRegistration.ConfigureNpgsql(
            builder,
            "Host=localhost;Database=erp_design_time",
            PurchasesDbContext.Schema);

        return new PurchasesDbContext(
            builder.Options,
            TenantSession.ForSystem());
    }
}
