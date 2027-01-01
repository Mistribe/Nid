using Nid.Platform.Infrastructure.Persistence;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nid.Platform.Infrastructure.Audit;

namespace Nid.RealEstate.Infrastructure.Persistence;

public sealed class RealEstateDbContext(DbContextOptions<RealEstateDbContext> options) : DbContext(options)
{
    public const string Schema = "realestate";

    public DbSet<LoanRow> Loans => Set<LoanRow>();

    public DbSet<LoanPhaseRow> Phases => Set<LoanPhaseRow>();

    public DbSet<LoanInsuranceRow> Insurances => Set<LoanInsuranceRow>();

    public DbSet<LoanFeeRow> Fees => Set<LoanFeeRow>();

    public DbSet<LoanEventRow> Events => Set<LoanEventRow>();

    public DbSet<LoanBankScheduleRow> BankSchedule => Set<LoanBankScheduleRow>();

    public DbSet<PropertyRow> Properties => Set<PropertyRow>();

    public DbSet<PropertyRecurringCostRow> RecurringCosts => Set<PropertyRecurringCostRow>();

    public DbSet<PropertyTenancyRow> Tenancies => Set<PropertyTenancyRow>();

    public DbSet<CompanyRow> Companies => Set<CompanyRow>();

    public DbSet<CompanyPartnerRow> CompanyPartners => Set<CompanyPartnerRow>();

    public DbSet<CompanyStatementRow> CompanyStatements => Set<CompanyStatementRow>();

    public DbSet<CompanyPartnerAccountRow> CompanyPartnerAccounts => Set<CompanyPartnerAccountRow>();

    public DbSet<PartnerFamilyRow> PartnerFamilies => Set<PartnerFamilyRow>();

    public DbSet<PartnerRelativeRow> PartnerRelatives => Set<PartnerRelativeRow>();

    public DbSet<PartnerGiftRow> PartnerGifts => Set<PartnerGiftRow>();

    public DbSet<IrlRow> Irl => Set<IrlRow>();

    public DbSet<IrlRunRow> IrlRuns => Set<IrlRunRow>();

    public DbSet<DvfSaleRow> DvfSales => Set<DvfSaleRow>();

    public DbSet<DvfLoadRow> DvfLoads => Set<DvfLoadRow>();

    public DbSet<DvfRunRow> DvfRuns => Set<DvfRunRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<LoanRow>(e =>
        {
            e.ToTable("loan", t =>
            {
                t.HasCheckConstraint("ck_loan_principal", "principal > 0");
                t.HasCheckConstraint("ck_loan_dates", "first_payment_date >= disbursed_on");
                t.HasCheckConstraint("ck_loan_total_payments", "total_payments between 1 and 600");
                t.HasCheckConstraint("ck_loan_rounding_mode", "rounding_mode in ('half_up','truncate')");
                t.HasCheckConstraint("ck_loan_first_period_mode", "first_period_mode in ('full','prorata_actual_365')");
                t.HasCheckConstraint("ck_loan_import", ImportCheck);
                t.HasCheckConstraint("ck_loan_schedule_source", "schedule_source in ('computed','bank')");
                t.HasCheckConstraint("ck_loan_financed", "num_nonnulls(property_item_id, envelope_item_id, asset_item_id) <= 1");
            });
            e.HasKey(x => x.ItemId);
            e.Property(x => x.ItemId).ValueGeneratedNever();
            e.Property(x => x.Principal).HasColumnType("numeric(19,4)");
            e.HasIndex(x => x.PropertyItemId);
            e.HasIndex(x => x.EnvelopeItemId);
            e.HasIndex(x => x.AssetItemId);
            e.Property(x => x.ScheduleSource).HasDefaultValue("computed"); // the loans stored before 3F2 read the calculation
            MapXmin(e.Property(x => x.Version));
        });

        modelBuilder.Entity<LoanPhaseRow>(e =>
        {
            e.ToTable("loan_phase", t =>
            {
                t.HasCheckConstraint("ck_loan_phase_mode", "mode in ('annuity','deferred_partial','deferred_total')");
                t.HasCheckConstraint("ck_loan_phase_rate_type", "rate_type in ('fixed','variable')");
                t.HasCheckConstraint("ck_loan_phase_annual_rate", "annual_rate >= 0 and annual_rate < 1");
                t.HasCheckConstraint("ck_loan_phase_import", ImportCheck);
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.AnnualRate).HasColumnType("numeric(9,6)");
            e.Property(x => x.PaymentOverride).HasColumnType("numeric(19,4)");
            e.Property(x => x.OpeningBalanceOverride).HasColumnType("numeric(19,4)");
            e.HasIndex(x => new { x.LoanItemId, x.Seq }).IsUnique();
        });

        modelBuilder.Entity<LoanInsuranceRow>(e =>
        {
            e.ToTable("loan_insurance", t =>
            {
                t.HasCheckConstraint("ck_loan_insurance_mode", "mode in ('fixed_monthly','rate_on_initial','rate_on_remaining')");
                t.HasCheckConstraint("ck_loan_insurance_import", ImportCheck);
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.MonthlyAmount).HasColumnType("numeric(19,4)");
            e.Property(x => x.AnnualRate).HasColumnType("numeric(9,6)");
            e.HasIndex(x => x.LoanItemId);
        });

        modelBuilder.Entity<LoanFeeRow>(e =>
        {
            e.ToTable("loan_fee", t =>
            {
                t.HasCheckConstraint("ck_loan_fee_kind", "kind in ('file','guarantee','early_repayment_penalty','renegotiation','other')");
                t.HasCheckConstraint("ck_loan_fee_amount", "amount > 0");
                t.HasCheckConstraint("ck_loan_fee_import", ImportCheck);
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Amount).HasColumnType("numeric(19,4)");
            e.HasIndex(x => x.LoanItemId);
            MapXmin(e.Property(x => x.Version));
        });

        modelBuilder.Entity<LoanEventRow>(e =>
        {
            e.ToTable("loan_event", t =>
            {
                t.HasCheckConstraint("ck_loan_event_effect", "effect in ('reduce_term','reduce_payment')");
                t.HasCheckConstraint("ck_loan_event_amount", "amount > 0");
                t.HasCheckConstraint("ck_loan_event_import", ImportCheck);
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Amount).HasColumnType("numeric(19,4)");
            e.HasIndex(x => x.LoanItemId);
            MapXmin(e.Property(x => x.Version));
        });

        // Spec 3F2 §2: the key is (loan, due date); the row id is the import's (a file id resolves to a row).
        modelBuilder.Entity<LoanBankScheduleRow>(e =>
        {
            e.ToTable("loan_bank_schedule_row", t =>
            {
                t.HasCheckConstraint("ck_loan_bank_schedule_row_amounts",
                    "payment >= 0 and interest >= 0 and principal >= 0 and (insurance is null or insurance >= 0) and crd >= 0");
                t.HasCheckConstraint("ck_loan_bank_schedule_row_import", ImportCheck);
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Payment).HasColumnType("numeric(19,4)");
            e.Property(x => x.Interest).HasColumnType("numeric(19,4)");
            e.Property(x => x.Principal).HasColumnType("numeric(19,4)");
            e.Property(x => x.Insurance).HasColumnType("numeric(19,4)");
            e.Property(x => x.Crd).HasColumnType("numeric(19,4)");
            e.HasIndex(x => new { x.LoanItemId, x.DueDate }).IsUnique();
        });

        modelBuilder.Entity<PropertyRow>(e =>
        {
            e.ToTable("property", t =>
            {
                t.HasCheckConstraint("ck_property_type",
                    "property_type in ('primary_residence','secondary_residence','rental','parking','land','other')");
                t.HasCheckConstraint("ck_property_purchase_price", "purchase_price > 0");
                t.HasCheckConstraint("ck_property_fees", "notary_fees >= 0 and agency_fees >= 0 and other_acquisition_costs >= 0");
                t.HasCheckConstraint("ck_property_surface", "surface_m2 is null or surface_m2 > 0");
                t.HasCheckConstraint("ck_property_cadence", "valuation_cadence in ('yearly','manual')");
                t.HasCheckConstraint("ck_property_stale_after_days", "stale_after_days is null or stale_after_days between 1 and 3650");
                t.HasCheckConstraint("ck_property_rental_starts_on", "rental_starts_on is null or rental_starts_on >= purchase_date");
                t.HasCheckConstraint("ck_property_energy_class", "energy_class is null or energy_class in ('A','B','C','D','E','F','G')");
                t.HasCheckConstraint("ck_property_dwelling", "dwelling is null or dwelling in ('flat','house')");
                t.HasCheckConstraint("ck_property_geocoded",
                    "(latitude is null and longitude is null and geocoded_label is null and geocoded_score is null and geocoded_city_code is null)"
                    + " or (latitude is not null and longitude is not null and geocoded_label is not null and geocoded_score is not null and geocoded_city_code is not null)");
                t.HasCheckConstraint("ck_property_import", ImportCheck);
            });
            e.HasKey(x => x.ItemId);
            e.Property(x => x.ItemId).ValueGeneratedNever();
            e.Property(x => x.PurchasePrice).HasColumnType("numeric(19,4)");
            e.Property(x => x.NotaryFees).HasColumnType("numeric(19,4)");
            e.Property(x => x.AgencyFees).HasColumnType("numeric(19,4)");
            e.Property(x => x.OtherAcquisitionCosts).HasColumnType("numeric(19,4)");
            e.Property(x => x.SurfaceM2).HasColumnType("numeric(19,4)");
            e.Property(x => x.ReturnAssumptions).HasColumnType("jsonb");
            e.Property(x => x.DvfOptIn).HasDefaultValue(false);
            e.Property(x => x.Latitude).HasColumnType("numeric(9,6)");
            e.Property(x => x.Longitude).HasColumnType("numeric(9,6)");
            e.Property(x => x.GeocodedScore).HasColumnType("numeric(4,3)");
            MapXmin(e.Property(x => x.Version));
        });

        // Spec 3C2 §2. No foreign key to the property, as the loan's link: a property delete (#23) removes its costs itself.
        modelBuilder.Entity<PropertyRecurringCostRow>(e =>
        {
            e.ToTable("property_recurring_cost", t =>
            {
                t.HasCheckConstraint("ck_property_recurring_cost_category",
                    "category in ('property_tax','condo_fees','insurance','energy','maintenance','management_fees','other')");
                t.HasCheckConstraint("ck_property_recurring_cost_amount", "amount > 0");
                t.HasCheckConstraint("ck_property_recurring_cost_every", "every_count between 1 and 120 and every_unit in ('month','year')");
                t.HasCheckConstraint("ck_property_recurring_cost_dates", "ends_on is null or ends_on > starts_on");
                t.HasCheckConstraint("ck_property_recurring_cost_import", ImportCheck);
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Amount).HasColumnType("numeric(19,4)");
            e.HasIndex(x => x.PropertyItemId);
            MapXmin(e.Property(x => x.Version));
        });

        modelBuilder.Entity<PropertyTenancyRow>(e =>
        {
            e.ToTable("property_tenancy", t =>
            {
                t.HasCheckConstraint("ck_property_tenancy_amounts", "rent_monthly > 0 and charges_monthly >= 0 and (deposit is null or deposit > 0)");
                t.HasCheckConstraint("ck_property_tenancy_dates", "ends_on is null or ends_on > starts_on");
                t.HasCheckConstraint("ck_property_tenancy_irl_quarter", "irl_reference_quarter is null or irl_reference_quarter between 1 and 4");
                t.HasCheckConstraint("ck_property_tenancy_indexed", "not indexed or irl_reference_quarter is not null");
                t.HasCheckConstraint("ck_property_tenancy_import", ImportCheck);
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.RentMonthly).HasColumnType("numeric(19,4)");
            e.Property(x => x.ChargesMonthly).HasColumnType("numeric(19,4)");
            e.Property(x => x.Deposit).HasColumnType("numeric(19,4)");
            e.Property(x => x.Indexed).HasDefaultValue(false);
            e.HasIndex(x => x.PropertyItemId);
            // A revision keeps its predecessor: it is deleted first, never the other way (rental spec §3.2).
            e.HasOne<PropertyTenancyRow>().WithMany().HasForeignKey(x => x.RevisedFrom).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.RevisedFrom);
            MapXmin(e.Property(x => x.Version));
        });

        modelBuilder.Entity<CompanyRow>(e =>
        {
            e.ToTable("company", t => t.HasCheckConstraint("ck_company_import", ImportCheck));
            e.HasKey(x => x.ItemId);
            e.Property(x => x.ItemId).ValueGeneratedNever();
            MapXmin(e.Property(x => x.Version));
        });

        modelBuilder.Entity<CompanyPartnerRow>(e =>
        {
            e.ToTable("company_partner", t =>
            {
                t.HasCheckConstraint("ck_company_partner_identity", "num_nonnulls(person_id, name) = 1");
                t.HasCheckConstraint("ck_company_partner_shares", "shares >= 1");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasOne<CompanyRow>().WithMany().HasForeignKey(x => x.CompanyItemId).OnDelete(DeleteBehavior.Cascade);
            // Not unique: one edit may exchange two partners, which a unique index refuses halfway. CompanyRules refuses a person twice, under the SCI's lock.
            e.HasIndex(x => x.CompanyItemId);
        });

        modelBuilder.Entity<CompanyStatementRow>(e =>
        {
            e.ToTable("company_statement", t => t.HasCheckConstraint("ck_company_statement_amounts", "house_value > 0 and loan_balance >= 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.HouseValue).HasColumnType("numeric(19,4)");
            e.Property(x => x.LoanBalance).HasColumnType("numeric(19,4)");
            e.HasOne<CompanyRow>().WithMany().HasForeignKey(x => x.CompanyItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.CompanyItemId, x.AsOf }).IsUnique();
        });

        modelBuilder.Entity<CompanyPartnerAccountRow>(e =>
        {
            e.ToTable("company_partner_account", t => t.HasCheckConstraint("ck_company_partner_account_amount", "amount >= 0"));
            e.HasKey(x => new { x.StatementId, x.PartnerId });
            e.Property(x => x.Amount).HasColumnType("numeric(19,4)");
            e.HasOne<CompanyStatementRow>().WithMany().HasForeignKey(x => x.StatementId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CompanyPartnerRow>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.CompanyItemId);
        });

        modelBuilder.Entity<PartnerFamilyRow>(e =>
        {
            e.ToTable("partner_family", t =>
            {
                t.HasCheckConstraint("ck_partner_family_union", "family_union in ('none','pacs','married')");
                t.HasCheckConstraint("ck_partner_family_regime", "(family_union = 'married') = (regime is not null) and regime in ('community','separation','other')");
                t.HasCheckConstraint("ck_partner_family_other_assets", "other_assets >= 0");
            });
            e.HasKey(x => x.PartnerId);
            e.Property(x => x.PartnerId).ValueGeneratedNever();
            e.Property(x => x.OtherAssets).HasColumnType("numeric(19,4)");
            e.HasOne<CompanyPartnerRow>().WithOne().HasForeignKey<PartnerFamilyRow>(x => x.PartnerId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.CompanyItemId);
        });

        modelBuilder.Entity<PartnerRelativeRow>(e =>
        {
            e.ToTable("partner_relative", t =>
            {
                t.HasCheckConstraint("ck_partner_relative_link", "link in ('partner','child','parent','sibling','nephew_niece','relative','other')");
                t.HasCheckConstraint("ck_partner_relative_identity", "num_nonnulls(person_id, linked_partner_id, name) = 1");
                t.HasCheckConstraint("ck_partner_relative_will", "will_percent > 0 and will_percent <= 100");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.WillPercent).HasColumnType("numeric(5,2)");
            e.HasOne<PartnerFamilyRow>().WithMany().HasForeignKey(x => x.PartnerId).OnDelete(DeleteBehavior.Cascade);
            // A partner who leaves is turned into a name first (CompanyStore.UpdateAsync).
            e.HasOne<CompanyPartnerRow>().WithMany().HasForeignKey(x => x.LinkedPartnerId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => x.CompanyItemId);
            e.HasIndex(x => x.PersonId);
        });

        modelBuilder.Entity<PartnerGiftRow>(e =>
        {
            e.ToTable("partner_gift", t => t.HasCheckConstraint("ck_partner_gift_amount", "amount > 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Amount).HasColumnType("numeric(19,4)");
            e.HasOne<PartnerRelativeRow>().WithMany().HasForeignKey(x => x.RelativeId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.CompanyItemId);
        });

        modelBuilder.Entity<IrlRow>(e =>
        {
            e.ToTable("irl", t =>
            {
                t.HasCheckConstraint("ck_irl_quarter", "quarter ~ '^[0-9]{4}-Q[1-4]$'");
                t.HasCheckConstraint("ck_irl_value", "value > 0");
                t.HasCheckConstraint("ck_irl_source", "source in ('insee','manual')");
            });
            e.HasKey(x => x.Quarter);
            e.Property(x => x.Quarter).ValueGeneratedNever();
            e.Property(x => x.Value).HasColumnType("numeric(10,4)");
        });

        modelBuilder.Entity<IrlRunRow>(e =>
        {
            e.ToTable("irl_run", t => t.HasCheckConstraint("ck_irl_run_status", "status in ('running','succeeded','failed')"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            // At most one running row, as investments.price_run: a second start fails on this index.
            e.HasIndex(x => x.Status).IsUnique().HasFilter("status = 'running'");
            e.HasIndex(x => x.StartedAt);
        });

        modelBuilder.Entity<DvfSaleRow>(e =>
        {
            e.ToTable("dvf_sale", t => t.HasCheckConstraint("ck_dvf_sale_dwelling", "dwelling in ('flat','house')"));
            e.HasKey(x => new { x.MutationId, x.Departement, x.Year });
            e.Property(x => x.SurfaceM2).HasColumnType("numeric(9,2)");
            e.Property(x => x.Price).HasColumnType("numeric(14,2)");
            e.Property(x => x.Latitude).HasColumnType("numeric(9,6)");
            e.Property(x => x.Longitude).HasColumnType("numeric(9,6)");
            e.HasIndex(x => new { x.Departement, x.Year });
            e.HasIndex(x => new { x.Dwelling, x.Latitude, x.Longitude });
        });

        modelBuilder.Entity<DvfLoadRow>(e =>
        {
            e.ToTable("dvf_load");
            e.HasKey(x => new { x.Departement, x.Year });
        });

        modelBuilder.Entity<DvfRunRow>(e =>
        {
            e.ToTable("dvf_run", t => t.HasCheckConstraint("ck_dvf_run_status", "status in ('running','succeeded','failed')"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasIndex(x => x.Status).IsUnique().HasFilter("status = 'running'");
            e.HasIndex(x => x.StartedAt);
        });

        // Spec 3F1 §2: every table an import writes keeps the file id it came from, unique per importer (import-format.md §8);
        // no foreign key to core.person across contexts (2B1a §3.2).
        foreach (var entity in modelBuilder.Model.GetEntityTypes().Where(t => typeof(IImportMarked).IsAssignableFrom(t.ClrType)).ToList())
        {
            var builder = modelBuilder.Entity(entity.ClrType);
            builder.Property(nameof(IImportMarked.ImportHash)).HasColumnType("char(64)");
            builder.HasIndex(nameof(IImportMarked.ImportedBy), nameof(IImportMarked.ImportRef)).IsUnique().HasFilter("import_ref is not null");
        }

        modelBuilder.MapAuditLog(ownedHere: false);
        ModelNaming.Apply(modelBuilder);
    }

    private static void MapXmin(PropertyBuilder<uint> property)
        => property.HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

    /// <summary>A row is imported or it is not: ref, hash and importer come together (as investments.envelope).</summary>
    private const string ImportCheck = "(import_ref is null) = (import_hash is null) and (import_ref is null) = (imported_by is null)";
}
