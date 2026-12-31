using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;

namespace Nid.RealEstate.Tests;

/// <summary>SCI spec, « Rules »: the value of the shares, its split by partner and the household's part.</summary>
public class CompanyMathTests
{
    private static readonly LocalDate On = new(2026, 12, 30);
    private static readonly CompanyPartner Alice = Member(400);
    private static readonly CompanyPartner Bob = Member(400);
    private static readonly CompanyPartner Paul = Outside("Paul", 200);
    private static readonly CompanyPartner[] Family = [Alice, Bob, Paul];

    private static CompanyPartner Member(int shares) => new(Guid.NewGuid(), new PersonId(Guid.NewGuid()), null, shares);

    private static CompanyPartner Outside(string name, int shares) => new(Guid.NewGuid(), null, name, shares);

    private static CompanyStatement Statement(LocalDate on, decimal house, decimal loan = 0m, params (CompanyPartner Partner, decimal Amount)[] owed)
        => new(Guid.NewGuid(), on, house, loan, owed.ToDictionary(o => o.Partner.Id, o => o.Amount), null);

    private static decimal[] Shares(CompanyFigures figures) => figures.Partners.Select(p => p.SharesValue).ToArray();

    [Fact]
    public void The_spec_example()
    {
        var figures = CompanyMath.Of(Family, Statement(On, 300_000m, 100_000m, (Alice, 10_000m)), On);

        Assert.Equal(190_000m, figures.SharesValue);
        Assert.Equal(10_000m, figures.OwedTotal);
        Assert.Equal([76_000m, 76_000m, 38_000m], Shares(figures));
        Assert.Equal([86_000m, 76_000m, 38_000m], figures.Partners.Select(p => p.Total));
        Assert.Equal(162_000m, figures.HouseholdPart);
    }

    [Fact]
    public void Thirds_add_up_to_the_cent()
        => Assert.Equal([33.34m, 33.33m, 33.33m], Shares(CompanyMath.Of([Member(1), Member(1), Member(1)], Statement(On, 100m), On)));

    [Fact]
    public void Debts_above_the_house_give_a_negative_value()
    {
        var figures = CompanyMath.Of(Family, Statement(On, 100_000m, 150_000m), On);

        Assert.Equal(-50_000m, figures.SharesValue);
        Assert.Equal([-20_000m, -20_000m, -10_000m], Shares(figures));
        Assert.Equal(-40_000m, figures.HouseholdPart);
    }

    [Fact]
    public void An_outside_majority_counts_only_the_household_part()
        => Assert.Equal(1_000m, CompanyMath.Of([Member(1), Outside("Paul", 99)], Statement(On, 100_000m), On).HouseholdPart);

    [Fact]
    public void The_latest_date_wins_whatever_the_order()
    {
        CompanyStatement[] statements = [Statement(On, 300_000m), Statement(new LocalDate(2025, 6, 1), 250_000m)];

        Assert.Equal(300_000m, CompanyMath.At(Family, statements, new LocalDate(2026, 12, 31))?.HouseValue);
        Assert.Equal(250_000m, CompanyMath.At(Family, statements, new LocalDate(2025, 12, 31))?.HouseValue);
        Assert.Null(CompanyMath.At(Family, statements, new LocalDate(2025, 5, 31)));
    }

    [Fact]
    public void A_partner_missing_from_a_statement_is_owed_nothing()
        => Assert.Equal(0m, CompanyMath.Of(Family, Statement(On, 300_000m, 0m, (Alice, 10_000m)), On).Partners[1].Owed);

    [Theory]
    [InlineData(400, false)]
    [InlineData(401, true)]
    public void A_statement_is_stale_after_400_days(int days, bool stale)
        => Assert.Equal(stale, CompanyMath.Of(Family, Statement(On, 300_000m), On.PlusDays(days)).Stale);

    [Fact]
    public void Owner_shares_leave_outside_partners_out()
    {
        Assert.Equal([new OwnerShare(Alice.Person!.Value, 5_000), new OwnerShare(Bob.Person!.Value, 5_000)], CompanyMath.OwnerShares(Family));
        Assert.Equal([3_334, 3_333, 3_333], CompanyMath.OwnerShares([Member(1), Member(1), Member(1)]).Select(o => o.ShareBp));
        Assert.Equal([1, 9_999], CompanyMath.OwnerShares([Member(1), Member(1_000_000)]).Select(o => o.ShareBp));
        Assert.Equal([10_000], CompanyMath.OwnerShares([Member(400), Paul, Outside("Jeanne", 400)]).Select(o => o.ShareBp));
    }

    [Fact]
    public void The_largest_shares_and_amounts_do_not_overflow()
    {
        var figures = CompanyMath.Of([Member(int.MaxValue), Member(int.MaxValue)], Statement(On, 999_999_999_999.99m), On);

        Assert.Equal(999_999_999_999.99m, figures.HouseholdPart);
    }
}
