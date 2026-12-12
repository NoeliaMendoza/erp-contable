using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Infrastructure.Tenancy;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ERP.Modules.Accounting.Data;

public sealed class AccountingDbContext(DbContextOptions<AccountingDbContext> options, ITenantContext tenantContext)
    : TenantAwareDbContext(options, tenantContext)
{
    public const string Schema = "accounting";

    /// <summary>Intercalación de los códigos de cuenta con orden numérico.</summary>
    public const string AccountCodeCollation = "account_code";
    public DbSet<JournalEntryEntity> JournalEntries => Set<JournalEntryEntity>();
    public DbSet<JournalEntryLineEntity> JournalLines => Set<JournalEntryLineEntity>();

    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<CostCenter> CostCenters => Set<CostCenter>();
    public DbSet<BudgetLine> BudgetLines => Set<BudgetLine>();

    /// <summary>Configuración «función contable → cuenta» por empresa (ACC-04).</summary>
    public DbSet<PostingAccountMapEntry> PostingAccountMap => Set<PostingAccountMapEntry>();

    /// <summary>Catálogo de períodos contables por empresa (ACC-04, segunda entrega).</summary>
    public DbSet<AccountingPeriod> AccountingPeriods => Set<AccountingPeriod>();

    /// <summary>Historial auditable de creación, cierre y reapertura de períodos.</summary>
    public DbSet<AccountingPeriodEvent> AccountingPeriodEvents => Set<AccountingPeriodEvent>();
    public DbSet<FixedAsset> FixedAssets => Set<FixedAsset>();
    public DbSet<FixedAssetDepreciation> FixedAssetDepreciations => Set<FixedAssetDepreciation>();
    public DbSet<FixedAssetDisposal> FixedAssetDisposals => Set<FixedAssetDisposal>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // Orden natural de los códigos del plan: 1.1.2 antes que 1.1.10 (ICU compara los números como números).
        // Es determinista, así que el índice único sigue distinguiendo 1.01 de 1.1.
        modelBuilder.HasCollation(AccountCodeCollation, locale: "und-u-kn", provider: "icu", deterministic: true);
        modelBuilder.Entity<JournalEntryEntity>(b =>
        {
            b.ToTable("journal_entries", t =>
            {
                t.HasCheckConstraint("ck_journal_entries_description", "length(btrim(description)) BETWEEN 1 AND 300");
                t.HasCheckConstraint("ck_journal_entries_source", "length(btrim(source_module)) > 0 AND length(btrim(source_document_type)) > 0");
                t.HasCheckConstraint("ck_journal_entries_source_document", "source_document_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            });
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();

            // Libro diario por empresa con filtro de fechas.
            b.HasIndex(x => new { x.TenantId, x.AccountingDate, x.Id });

            // Trazabilidad documento -> asiento sin leer tablas de otro módulo.
            b.HasIndex(x => new { x.TenantId, x.SourceModule, x.SourceDocumentType, x.SourceDocumentId });
            b.Property(x => x.IdempotencyKey).HasMaxLength(JournalEntryEntity.IdempotencyKeyMaxLength).IsRequired();
            b.Property(x => x.Description).HasMaxLength(JournalEntryEntity.DescriptionMaxLength).IsRequired();
            // Se conservan como text: estrechar a varchar(40) rompería la actualización de bases que ya
            // tengan valores de origen más largos. La longitud de las solicitudes nuevas la valida
            // AccountingPostingService con JournalEntryEntity.SourceMaxLength (posting_source_invalid),
            // así que el límite sigue aplicándose sin poner en riesgo los datos históricos.
            b.Property(x => x.SourceModule).HasColumnType("text").IsRequired();
            b.Property(x => x.SourceDocumentType).HasColumnType("text").IsRequired();
        });
        modelBuilder.Entity<JournalEntryLineEntity>(b =>
        {
            b.ToTable("journal_entry_lines", t =>
            {
                // Partida doble en la base: cada línea tiene importe en debe o en haber, nunca en ambos ni en ninguno.
                t.HasCheckConstraint("ck_journal_entry_lines_side", "(debit > 0) <> (credit > 0)");
                t.HasCheckConstraint("ck_journal_entry_lines_not_negative", "debit >= 0 AND credit >= 0");
                t.HasCheckConstraint("ck_journal_entry_lines_number", "line_number >= 1");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.JournalEntryId, x.LineNumber }).IsUnique();
            b.Property(x => x.AccountCode).HasMaxLength(Account.CodeMaxLength).IsRequired();
            b.Property(x => x.Debit).HasPrecision(18, 2);
            b.Property(x => x.Credit).HasPrecision(18, 2);
            b.HasOne<JournalEntryEntity>().WithMany().HasForeignKey(x => new { x.TenantId, x.JournalEntryId })
                .HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Cascade);

            // La línea pertenece al plan de cuentas de la misma empresa; Restrict impide perder el asiento
            // si alguien intentara borrar la cuenta.
            b.HasOne<Account>().WithMany().HasForeignKey(x => new { x.TenantId, x.AccountId })
                .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CostCenter>().WithMany().HasForeignKey(x => new { x.TenantId, x.CostCenterId })
                .HasPrincipalKey(c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CostCenter>(b =>
        {
            b.ToTable("cost_centers", t =>
            {
                t.HasCheckConstraint("ck_cost_centers_code", "code ~ '^[A-Z0-9._-]{1,40}$'");
                t.HasCheckConstraint("ck_cost_centers_name", "length(btrim(name)) BETWEEN 1 AND 160");
            });
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            b.Property(x => x.Code).HasMaxLength(40).IsRequired();
            b.Property(x => x.Name).HasMaxLength(160).IsRequired();
        });
        modelBuilder.Entity<BudgetLine>(b =>
        {
            b.ToTable("budget_lines", t =>
            {
                t.HasCheckConstraint("ck_budget_lines_year", "year BETWEEN 2000 AND 2100");
                t.HasCheckConstraint("ck_budget_lines_month", "month BETWEEN 1 AND 12");
            });
            b.HasKey(x => x.Id);
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.HasIndex(x => new { x.TenantId, x.Year, x.Month, x.AccountId, x.CostCenterId }).IsUnique()
                .HasFilter("cost_center_id IS NOT NULL");
            b.HasIndex(x => new { x.TenantId, x.Year, x.Month, x.AccountId }).IsUnique()
                .HasFilter("cost_center_id IS NULL");
            b.HasOne<Account>().WithMany().HasForeignKey(x => new { x.TenantId, x.AccountId })
                .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CostCenter>().WithMany().HasForeignKey(x => new { x.TenantId, x.CostCenterId })
                .HasPrincipalKey(c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Account>(b =>
        {
            b.ToTable("accounts", t =>
            {
                t.HasCheckConstraint("ck_accounts_not_own_parent", "parent_id IS NULL OR parent_id <> id");
                t.HasCheckConstraint("ck_accounts_kind", "kind IN ('Asset', 'Liability', 'Equity', 'Income', 'Expense')");
                t.HasCheckConstraint("ck_accounts_normal_balance", "normal_balance IN ('Debit', 'Credit')");
                t.HasCheckConstraint("ck_accounts_code", "code ~ '^[A-Z0-9._-]{1,40}$'");
                t.HasCheckConstraint("ck_accounts_name", "length(btrim(name)) BETWEEN 1 AND 160");
            });
            b.HasAlternateKey(a => new { a.TenantId, a.Id });
            b.HasIndex(a => new { a.TenantId, a.Code }).IsUnique();
            b.Property(a => a.Code).HasMaxLength(Account.CodeMaxLength).IsRequired().UseCollation(AccountCodeCollation);
            b.Property(a => a.Name).HasMaxLength(Account.NameMaxLength).IsRequired();
            b.Property(a => a.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.NormalBalance).HasConversion<string>().HasMaxLength(10);
            b.HasOne<Account>().WithMany()
                .HasForeignKey(a => new { a.TenantId, a.ParentId })
                .HasPrincipalKey(a => new { a.TenantId, a.Id })
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<PostingAccountMapEntry>(b =>
        {
            b.ToTable("posting_account_map", t =>
            {
                // El enum es cerrado (contrato ACC-04): la base rechaza una función inventada.
                t.HasCheckConstraint("ck_posting_account_map_function",
                    "function IN ('Cash', 'Revenue', 'Inventory', 'CostOfGoodsSold', 'VatPurchases', 'VatPayable', 'AccountsReceivable', 'AccountsPayable')");
            });

            // Clave única por empresa y función: una función tiene como máximo una cuenta asignada.
            b.HasKey(x => new { x.TenantId, x.Function });
            b.Property(x => x.Function).HasConversion<string>().HasMaxLength(40);

            // FK compuesta al plan de la MISMA empresa: una cuenta de otra empresa no puede asignarse.
            // Restrict impide borrar una cuenta que esté configurada; se desactiva, no se borra.
            b.HasOne<Account>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.AccountId })
                .HasPrincipalKey(a => new { a.TenantId, a.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AccountingPeriod>(b =>
        {
            b.ToTable("accounting_periods", t =>
            {
                // Rango con ambos extremos incluidos; la base rechaza un rango invertido.
                t.HasCheckConstraint("ck_accounting_periods_range", "start_date <= end_date");
                t.HasCheckConstraint("ck_accounting_periods_status", "status IN ('Open', 'Closed')");
                t.HasCheckConstraint("ck_accounting_periods_name", "length(btrim(name)) BETWEEN 1 AND 40");
            });
            b.HasKey(x => x.Id);

            // Clave alterna para la FK compuesta del historial: un evento nunca cruza de empresa.
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.StartDate, x.EndDate });
            b.Property(x => x.Name).HasMaxLength(AccountingPeriod.NameMaxLength).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
            b.Property(x => x.LastReason).HasMaxLength(AccountingPeriod.ReasonMaxLength);

            // La prohibición de solapamiento es EXCLUDE USING gist y se añade en la migración:
            // EF no modela restricciones de exclusión, igual que no modela las políticas RLS.
        });

        modelBuilder.Entity<AccountingPeriodEvent>(b =>
        {
            b.ToTable("accounting_period_events", t =>
            {
                t.HasCheckConstraint("ck_accounting_period_events_action", "action IN ('Created', 'Closed', 'Reopened')");
            });
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.PeriodId, x.AtUtc });
            b.Property(x => x.Action).HasConversion<string>().HasMaxLength(10);
            b.Property(x => x.Reason).HasMaxLength(AccountingPeriod.ReasonMaxLength);

            // Cascade: el historial pertenece al período y no tiene sentido sin él.
            b.HasOne<AccountingPeriod>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.PeriodId })
                .HasPrincipalKey(p => new { p.TenantId, p.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FixedAsset>(b =>
        {
            b.ToTable("fixed_assets", t =>
            {
                t.HasCheckConstraint("ck_fixed_assets_code", "code ~ '^[A-Z0-9._-]{1,40}$'");
                t.HasCheckConstraint("ck_fixed_assets_amounts", "acquisition_cost > 0 AND residual_value >= 0 AND residual_value <= acquisition_cost");
                t.HasCheckConstraint("ck_fixed_assets_useful_life", "(is_land AND useful_life_months = 0) OR (NOT is_land AND useful_life_months BETWEEN 1 AND 1200)");
                t.HasCheckConstraint("ck_fixed_assets_accounts_distinct", "asset_account_code <> accumulated_depreciation_account_code");
            });
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            b.Property(x => x.Code).HasMaxLength(FixedAsset.CodeMaxLength).IsRequired();
            b.Property(x => x.Description).HasMaxLength(FixedAsset.DescriptionMaxLength).IsRequired();
            foreach (var property in new[] { nameof(FixedAsset.AcquisitionCost), nameof(FixedAsset.ResidualValue) })
                b.Property<decimal>(property).HasPrecision(18, 2);
            b.Property(x => x.AssetAccountCode).HasMaxLength(Account.CodeMaxLength).IsRequired();
            b.Property(x => x.AccumulatedDepreciationAccountCode).HasMaxLength(Account.CodeMaxLength).IsRequired();
            b.Property(x => x.DepreciationExpenseAccountCode).HasMaxLength(Account.CodeMaxLength).IsRequired();
            b.Property(x => x.DisposalGainAccountCode).HasMaxLength(Account.CodeMaxLength).IsRequired();
            b.Property(x => x.DisposalLossAccountCode).HasMaxLength(Account.CodeMaxLength).IsRequired();
            b.HasOne<CostCenter>().WithMany().HasForeignKey(x => new { x.TenantId, x.CostCenterId })
                .HasPrincipalKey(c => new { c.TenantId, c.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FixedAssetDepreciation>(b =>
        {
            b.ToTable("fixed_asset_depreciations", t =>
            {
                t.HasCheckConstraint("ck_fixed_asset_depreciations_amount", "amount > 0");
                t.HasCheckConstraint("ck_fixed_asset_depreciations_period", "EXTRACT(DAY FROM period) = 1");
            });
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.AssetId, x.Period }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.JournalEntryId }).IsUnique();
            b.HasOne<FixedAsset>().WithMany().HasForeignKey(x => new { x.TenantId, x.AssetId })
                .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntryEntity>().WithMany().HasForeignKey(x => new { x.TenantId, x.JournalEntryId })
                .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntryEntity>().WithMany().HasForeignKey(x => new { x.TenantId, x.ReversalJournalEntryId })
                .HasPrincipalKey(a => new { a.TenantId, a.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.Amount).HasPrecision(18, 2);
        });

        modelBuilder.Entity<FixedAssetDisposal>(b =>
        {
            b.ToTable("fixed_asset_disposals", t =>
            {
                t.HasCheckConstraint("ck_fixed_asset_disposals_reason", "length(btrim(reason)) BETWEEN 1 AND 300");
                t.HasCheckConstraint("ck_fixed_asset_disposals_amounts", "proceeds >= 0");
            });
            b.HasKey(x => x.Id);
            b.HasAlternateKey(x => new { x.TenantId, x.Id });
            b.HasIndex(x => new { x.TenantId, x.AssetId }).IsUnique().HasFilter("reversal_journal_entry_id IS NULL");
            b.HasIndex(x => new { x.TenantId, x.OperationId }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.JournalEntryId }).IsUnique();
            b.HasOne<FixedAsset>().WithMany().HasForeignKey(x => new { x.TenantId, x.AssetId })
                .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntryEntity>().WithMany().HasForeignKey(x => new { x.TenantId, x.JournalEntryId })
                .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntryEntity>().WithMany().HasForeignKey(x => new { x.TenantId, x.ReversalJournalEntryId })
                .HasPrincipalKey(a => new { a.TenantId, a.Id }).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.Reason).HasMaxLength(300).IsRequired();
            b.Property(x => x.Proceeds).HasPrecision(18, 2);
            b.Property(x => x.GainOrLoss).HasPrecision(18, 2);
        });

        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Solo construcción del modelo; no abre conexiones ni genera migraciones automáticamente.</summary>
internal sealed class AccountingDesignTimeFactory : IDesignTimeDbContextFactory<AccountingDbContext>
{
    public AccountingDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AccountingDbContext>();
        PersistenceRegistration.ConfigureNpgsql(options, "Host=localhost;Database=erp_design_time", AccountingDbContext.Schema);
        return new AccountingDbContext(options.Options, TenantSession.ForSystem());
    }
}
