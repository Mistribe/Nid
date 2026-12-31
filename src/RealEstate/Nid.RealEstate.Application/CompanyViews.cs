using System.Globalization;
using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using static Nid.RealEstate.Domain.LoanReading;

namespace Nid.RealEstate.Application;

/// <summary>A row of <c>GET /companies</c>; <c>HouseholdPart</c> is what the net worth counts of it.</summary>
public sealed record CompanySummary(
    ItemId Id, string Name, IReadOnlyList<ItemOwnerView> Owners, string Visibility, string HouseholdPart, LocalDate AsOf, bool Stale, bool Archived);

/// <summary>The archived SCIs too, each saying so.</summary>
public sealed record CompanyList(IReadOnlyList<CompanySummary> Companies) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems() => Companies.Select(c => c.Id);
}

public sealed record CompanyFiguresView(
    LocalDate AsOf, bool Stale, string HouseValue, string LoanBalance, string OwedTotal, string SharesValue, string HouseholdPart);

/// <summary><c>PersonId</c>: a person of the household; <c>Name</c>: a partner outside it. <c>Percent</c> to 0.1, its shares' part of all.</summary>
public sealed record CompanyPartnerView(
    Guid Id, Guid? PersonId, string? Name, int Shares, string Percent, string SharesValue, string Owed, string Total);

public sealed record CompanyOwedView(Guid PartnerId, string Amount);

public sealed record CompanyStatementView(
    Guid Id, LocalDate AsOf, string HouseValue, string LoanBalance, IReadOnlyList<CompanyOwedView> Owed, string? Note);

/// <summary><c>Statements</c>: newest first. <c>Warnings</c>: <c>company_negative</c>, <c>valuation_stale</c>.</summary>
public sealed record CompanyDetail(
    ItemId Id, string Name, string HouseLabel, string? Note, IReadOnlyList<ItemOwnerView> Owners, string Visibility, string ShareLevel,
    bool Archived, bool CanWrite, bool CanChangePartners, uint Version, CompanyFiguresView Figures,
    IReadOnlyList<CompanyPartnerView> Partners, IReadOnlyList<CompanyStatementView> Statements, IReadOnlyList<string> Warnings) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems() => [Id];
}

internal static class CompanyViews
{
    /// <summary>The figures today; the first statement's when none is on or before today (the household's time zone moved back a day).</summary>
    private static CompanyFigures Today(StoredCompany c, LocalDate today)
        => CompanyMath.At(c.Partners, c.Statements, today) ?? CompanyMath.Of(c.Partners, c.Statements[0], today);

    public static CompanySummary Summary(ItemAccess item, StoredCompany company, LocalDate today)
    {
        var f = Today(company, today);
        return new CompanySummary(company.ItemId, item.DisplayName, item.OwnerViews(), LoanViews.Wire(item.Visibility),
            Amount(f.HouseholdPart), f.AsOf, f.Stale, item.ArchivedAt is not null);
    }

    public static CompanyDetail Detail(ItemAccess item, StoredCompany company, LocalDate today, bool canWrite, bool canChangePartners)
    {
        var f = Today(company, today);
        var shares = company.Partners.Sum(p => (decimal)p.Shares);
        return new CompanyDetail(company.ItemId, item.DisplayName, company.HouseLabel, company.Note, item.OwnerViews(), LoanViews.Wire(item.Visibility),
            item.Visibility == Visibility.Shared && item.ShareLevel == ShareLevel.Edit ? "edit" : "view",
            item.ArchivedAt is not null, canWrite, canChangePartners, company.Version,
            new CompanyFiguresView(f.AsOf, f.Stale, Amount(f.HouseValue), Amount(f.LoanBalance), Amount(f.OwedTotal), Amount(f.SharesValue), Amount(f.HouseholdPart)),
            company.Partners.Zip(f.Partners, (p, x) => new CompanyPartnerView(p.Id, p.Person?.Value, p.Name, p.Shares,
                (p.Shares * 100m / shares).ToString("0.#", CultureInfo.InvariantCulture), Amount(x.SharesValue), Amount(x.Owed), Amount(x.Total))).ToList(),
            company.Statements.Reverse().Select(s => new CompanyStatementView(s.Id, s.AsOf, Amount(s.HouseValue), Amount(s.LoanBalance),
                s.Owed.Select(o => new CompanyOwedView(o.Key, Amount(o.Value))).ToList(), s.Note)).ToList(),
            [.. f.SharesValue < 0m ? ["company_negative"] : Array.Empty<string>(), .. f.Stale ? ["valuation_stale"] : Array.Empty<string>()]);
    }
}
