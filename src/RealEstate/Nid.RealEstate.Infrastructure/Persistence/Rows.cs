using NodaTime;

namespace Nid.RealEstate.Infrastructure.Persistence;

/// <summary>realestate.loan (spec 3A2 §2): 1:1 with its Core item; <c>Version</c> is <c>xmin</c>, the contract's version.</summary>
public sealed class LoanRow : IImportMarked
{
    public Guid ItemId { get; set; }
    public string? Lender { get; set; }
    public decimal Principal { get; set; }
    public LocalDate DisbursedOn { get; set; }
    public LocalDate FirstPaymentDate { get; set; }
    public int TotalPayments { get; set; }
    public string RoundingMode { get; set; } = "";
    public string FirstPeriodMode { get; set; } = "";
    public string? Note { get; set; }

    /// <summary>Spec 3C1 §2: the property financed; no foreign key across items (a property it finances refuses its delete, #23).</summary>
    public Guid? PropertyItemId { get; set; }

    /// <summary>#180: the SCPI envelope financed instead of a property; no foreign key across modules (it refuses the envelope's delete).</summary>
    public Guid? EnvelopeItemId { get; set; }

    /// <summary>#188: the asset financed instead; no foreign key across modules (it refuses the asset's delete).</summary>
    public Guid? AssetItemId { get; set; }

    /// <summary>Spec 3F2 §2: <c>computed</c> or <c>bank</c>, the schedule the loan's readers read.</summary>
    public string ScheduleSource { get; set; } = "computed";

    public string? ImportRef { get; set; }
    public string? ImportHash { get; set; }
    public Guid? ImportedBy { get; set; }
    public uint Version { get; set; }
}

public sealed class LoanPhaseRow : IImportMarked
{
    public Guid Id { get; set; }
    public Guid LoanItemId { get; set; }
    public int Seq { get; set; }
    public string Mode { get; set; } = "";
    public decimal AnnualRate { get; set; }
    public string RateType { get; set; } = "";
    public int? Payments { get; set; }
    public decimal? PaymentOverride { get; set; }
    public decimal? OpeningBalanceOverride { get; set; }
    public string? Note { get; set; }
    public string? ImportRef { get; set; }
    public string? ImportHash { get; set; }
    public Guid? ImportedBy { get; set; }
}

public sealed class LoanInsuranceRow : IImportMarked
{
    public Guid Id { get; set; }
    public Guid LoanItemId { get; set; }
    public string Mode { get; set; } = "";
    public decimal? MonthlyAmount { get; set; }
    public decimal? AnnualRate { get; set; }
    public LocalDate StartsOn { get; set; }
    public LocalDate? EndsOn { get; set; }
    public string? Note { get; set; }
    public bool PaidApart { get; set; }
    public string? ImportRef { get; set; }
    public string? ImportHash { get; set; }
    public Guid? ImportedBy { get; set; }
}

public sealed class LoanFeeRow : IImportMarked
{
    public Guid Id { get; set; }
    public Guid LoanItemId { get; set; }
    public string Kind { get; set; } = "";
    public decimal Amount { get; set; }
    public LocalDate OnDate { get; set; }
    public string? Note { get; set; }
    public string? ImportRef { get; set; }
    public string? ImportHash { get; set; }
    public Guid? ImportedBy { get; set; }
    public uint Version { get; set; }
}

/// <summary>realestate.loan_event: an early repayment, the only event (no <c>kind</c> column); <c>FeeId</c> is its penalty.</summary>
public sealed class LoanEventRow : IImportMarked
{
    public Guid Id { get; set; }
    public Guid LoanItemId { get; set; }
    public LocalDate OnDate { get; set; }
    public decimal Amount { get; set; }
    public string Effect { get; set; } = "";
    public Guid? FeeId { get; set; }
    public string? Note { get; set; }
    public string? ImportRef { get; set; }
    public string? ImportHash { get; set; }
    public Guid? ImportedBy { get; set; }
    public uint Version { get; set; }
}

/// <summary>
/// realestate.loan_bank_schedule_row (spec 3F2 §2, loans.md §2.6): a row of the bank's table, unique by (loan, due date);
/// <c>Crd</c> is the remaining balance right after the payment, before an early repayment dated that day or later.
/// </summary>
public sealed class LoanBankScheduleRow : IImportMarked
{
    public Guid Id { get; set; }
    public Guid LoanItemId { get; set; }
    public LocalDate DueDate { get; set; }
    public decimal Payment { get; set; }
    public decimal Interest { get; set; }
    public decimal Principal { get; set; }
    public decimal? Insurance { get; set; }
    public decimal Crd { get; set; }
    public string? ImportRef { get; set; }
    public string? ImportHash { get; set; }
    public Guid? ImportedBy { get; set; }
}

/// <summary>realestate.property (spec 3C1 §2): 1:1 with its Core item; <c>Version</c> is <c>xmin</c>.</summary>
public sealed class PropertyRow : IImportMarked
{
    public Guid ItemId { get; set; }
    public string PropertyType { get; set; } = "";
    public LocalDate PurchaseDate { get; set; }
    public decimal PurchasePrice { get; set; }
    public decimal NotaryFees { get; set; }
    public decimal AgencyFees { get; set; }
    public decimal OtherAcquisitionCosts { get; set; }
    public decimal? SurfaceM2 { get; set; }
    public string? LocationLabel { get; set; }
    public string ValuationCadence { get; set; } = "";
    public int? StaleAfterDays { get; set; }
    public LocalDate? RentalStartsOn { get; set; }
    public string? Note { get; set; }
    public string? EnergyClass { get; set; }
    public string? PostalAddress { get; set; }
    public string? ReturnAssumptions { get; set; }
    public bool DvfOptIn { get; set; }
    public Guid? DvfOptedInBy { get; set; }
    public string? Dwelling { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public string? GeocodedLabel { get; set; }
    public decimal? GeocodedScore { get; set; }
    public string? GeocodedCityCode { get; set; }
    public string? GeocodedAddress { get; set; }
    public Instant? GeocodedAt { get; set; }
    public string? ImportRef { get; set; }
    public string? ImportHash { get; set; }
    public Guid? ImportedBy { get; set; }
    public uint Version { get; set; }
}

/// <summary>realestate.property_recurring_cost (spec 3C2 §2): a planned cost of a property; <c>Version</c> is <c>xmin</c>.</summary>
public sealed class PropertyRecurringCostRow : IImportMarked
{
    public Guid Id { get; set; }
    public Guid PropertyItemId { get; set; }
    public string Category { get; set; } = "";
    public decimal Amount { get; set; }
    public int EveryCount { get; set; }
    public string EveryUnit { get; set; } = "";
    public LocalDate StartsOn { get; set; }
    public LocalDate? EndsOn { get; set; }
    public string? Note { get; set; }
    public string? ImportRef { get; set; }
    public string? ImportHash { get; set; }
    public Guid? ImportedBy { get; set; }
    public uint Version { get; set; }
}

/// <summary>realestate.property_tenancy (spec 3C2 §2): a tenancy of a property; <c>Version</c> is <c>xmin</c>.</summary>
public sealed class PropertyTenancyRow : IImportMarked
{
    public Guid Id { get; set; }
    public Guid PropertyItemId { get; set; }
    public string Label { get; set; } = "";
    public LocalDate StartsOn { get; set; }
    public LocalDate? EndsOn { get; set; }
    public decimal RentMonthly { get; set; }
    public decimal ChargesMonthly { get; set; }
    public decimal? Deposit { get; set; }
    public string? Note { get; set; }
    public bool Indexed { get; set; }
    public int? IrlReferenceQuarter { get; set; }
    public string? TenantNames { get; set; }
    public string? LandlordName { get; set; }
    public string? LandlordAddress { get; set; }
    public LocalDate? RentsTrackedFrom { get; set; }

    /// <summary>The tenancy a rent revision continues (rental spec §3.2).</summary>
    public Guid? RevisedFrom { get; set; }
    public string? ImportRef { get; set; }
    public string? ImportHash { get; set; }
    public Guid? ImportedBy { get; set; }
    public uint Version { get; set; }
}

/// <summary>realestate.irl (rental spec §3): one IRL value per quarter, <c>2026-Q2</c>; <c>Source</c> is <c>insee</c> or <c>manual</c>.</summary>
public sealed class IrlRow
{
    public string Quarter { get; set; } = "";
    public decimal Value { get; set; }
    public LocalDate? PublishedOn { get; set; }
    public LocalDate FetchedOn { get; set; }
    public string Source { get; set; } = "";
}

/// <summary>realestate.dvf_sale (#11): one single-dwelling sale of a département's file of <c>Year</c>; keyed by the file's mutation id.</summary>
public sealed class DvfSaleRow
{
    public string MutationId { get; set; } = "";
    public string Departement { get; set; } = "";
    public short Year { get; set; }
    public LocalDate SoldOn { get; set; }
    public string CommuneCode { get; set; } = "";
    public string Dwelling { get; set; } = "";
    public decimal SurfaceM2 { get; set; }
    public short? Rooms { get; set; }
    public decimal Price { get; set; }
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
}

/// <summary>realestate.dvf_load (#11): a département-year read, at the file's <c>SourceVersion</c>.</summary>
public sealed class DvfLoadRow
{
    public string Departement { get; set; } = "";
    public int Year { get; set; }
    public Instant SourceVersion { get; set; }
    public Instant LoadedAt { get; set; }
    public int Sales { get; set; }
    public LocalDate? NewestSale { get; set; }
}

/// <summary>realestate.dvf_run (#11): one collection of the sales files.</summary>
public sealed class DvfRunRow
{
    public Guid Id { get; set; }
    public Instant StartedAt { get; set; }
    public Instant? FinishedAt { get; set; }
    public string Status { get; set; } = "";
    public int Located { get; set; }
    public int Files { get; set; }
    public int Sales { get; set; }
    public string? Message { get; set; }
}

/// <summary>realestate.irl_run (rental spec §3): one collection of the series.</summary>
public sealed class IrlRunRow
{
    public Guid Id { get; set; }
    public Instant StartedAt { get; set; }
    public Instant? FinishedAt { get; set; }
    public string Status { get; set; } = "";
    public int Added { get; set; }
    public int Replaced { get; set; }
    public int Rejected { get; set; }
    public string? Message { get; set; }
}

/// <summary>realestate.company (SCI spec, « Tables »): 1:1 with its Core item; <c>Version</c> is <c>xmin</c> and moves with every write of its partners and statements.</summary>
public sealed class CompanyRow : IImportMarked
{
    public Guid ItemId { get; set; }
    public string HouseLabel { get; set; } = "";
    public string? Note { get; set; }
    public string? ImportRef { get; set; }
    public string? ImportHash { get; set; }
    public Guid? ImportedBy { get; set; }
    public uint Version { get; set; }
}

/// <summary>realestate.company_partner: a person of the household, or a relative outside it by <c>Name</c>.</summary>
public sealed class CompanyPartnerRow
{
    public Guid Id { get; set; }
    public Guid CompanyItemId { get; set; }
    public int Seq { get; set; }
    public Guid? PersonId { get; set; }
    public string? Name { get; set; }
    public int Shares { get; set; }
}

public sealed class CompanyStatementRow
{
    public Guid Id { get; set; }
    public Guid CompanyItemId { get; set; }
    public LocalDate AsOf { get; set; }
    public decimal HouseValue { get; set; }
    public decimal LoanBalance { get; set; }
    public string? Note { get; set; }
}

/// <summary>realestate.company_partner_account: what the SCI owes a partner at a statement; <c>CompanyItemId</c> is the write log's.</summary>
public sealed class CompanyPartnerAccountRow
{
    public Guid StatementId { get; set; }
    public Guid PartnerId { get; set; }
    public Guid CompanyItemId { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>realestate.partner_family (succession spec): an SCI partner's family situation, at most one each; <c>CompanyItemId</c> is the write log's, as on the two tables below.</summary>
public sealed class PartnerFamilyRow
{
    public Guid PartnerId { get; set; }
    public Guid CompanyItemId { get; set; }
    public string FamilyUnion { get; set; } = "";
    public string? Regime { get; set; }
    public bool SharesOfCouple { get; set; }
    public bool PartnerSharesOfCouple { get; set; }
    public bool GiftBetweenSpouses { get; set; }
    public decimal? OtherAssets { get; set; }
}

/// <summary>realestate.partner_relative: a person of the household, an outside partner of the SCI (<c>LinkedPartnerId</c>), or a name.</summary>
public sealed class PartnerRelativeRow
{
    public Guid Id { get; set; }
    public Guid PartnerId { get; set; }
    public Guid CompanyItemId { get; set; }
    public int Seq { get; set; }
    public string Link { get; set; } = "";
    public Guid? PersonId { get; set; }
    public Guid? LinkedPartnerId { get; set; }
    public string? Name { get; set; }
    public LocalDate? BirthDate { get; set; }
    public bool OfCouple { get; set; }
    public decimal? WillPercent { get; set; }
}

public sealed class PartnerGiftRow
{
    public Guid Id { get; set; }
    public Guid RelativeId { get; set; }
    public Guid CompanyItemId { get; set; }
    public int Seq { get; set; }
    public LocalDate GivenOn { get; set; }
    public decimal Amount { get; set; }
    public bool Exempt { get; set; }
}
