using Nid.Core.Contracts;
using NodaTime;

namespace Nid.RealEstate.Contracts;

/// <summary>SCI spec, « Partners »: a person of the household, or a relative outside it known by <c>Name</c> only.</summary>
public sealed record CompanyPartner(Guid Id, PersonId? Person, string? Name, int Shares);

/// <summary>SCI spec, « Statement »: what the SCI owns and owes at a date, in euros. <c>Owed</c> by partner id; a partner it does not name is owed nothing.</summary>
public sealed record CompanyStatement(
    Guid Id, LocalDate AsOf, decimal HouseValue, decimal LoanBalance, IReadOnlyDictionary<Guid, decimal> Owed, string? Note);

/// <summary>An SCI as stored: its partners in their order, its statements by date. <c>Version</c> moves with every write of any part.</summary>
public sealed record StoredCompany(
    ItemId ItemId, string HouseLabel, string? Note, IReadOnlyList<CompanyPartner> Partners, IReadOnlyList<CompanyStatement> Statements, uint Version);

public sealed record PartnerFigures(Guid Partner, PersonId? Person, decimal SharesValue, decimal Owed, decimal Total);

/// <summary>An SCI at a date, from its latest statement; <c>HouseholdPart</c> is all the net worth counts of it.</summary>
public sealed record CompanyFigures(
    LocalDate AsOf, bool Stale, decimal HouseValue, decimal LoanBalance, decimal OwedTotal, decimal SharesValue,
    IReadOnlyList<PartnerFigures> Partners, decimal HouseholdPart);

public static class CompanyCodes
{
    public const string InvalidField = "realestate.invalid_company_field";
    public const string InvalidFamilyField = "realestate.invalid_family_field";
    public const string Conflict = "realestate.company_conflict";
    public const string StatementExists = "realestate.statement_exists";
    public const string LastStatement = "realestate.last_statement";
    public const string PartnerOwed = "realestate.partner_owed";
}
