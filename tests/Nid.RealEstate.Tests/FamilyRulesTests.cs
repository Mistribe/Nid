using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;

namespace Nid.RealEstate.Tests;

/// <summary>Succession spec, « The family situation »: the first refusal, at the body's field.</summary>
public class FamilyRulesTests
{
    private static readonly LocalDate Today = new(2027, 1, 1);
    private static readonly CompanyPartner Alice = new(Guid.NewGuid(), new PersonId(Guid.NewGuid()), null, 400);
    private static readonly CompanyPartner Paul = new(Guid.NewGuid(), null, "Paul", 200);
    private static readonly CompanyPartner Jeanne = new(Guid.NewGuid(), null, "Jeanne", 200);

    private static readonly FamilyRelative Marc = Named("Marc");

    private static readonly FamilySituation Situation = new(FamilyUnion.None, null, false, false, false, [Marc], 0m);

    private static FamilyRelative Named(string name, FamilyLink link = FamilyLink.Child) => new(Guid.NewGuid(), link, null, null, name, null, false, [], null);

    private static string? Refused(FamilySituation situation, CompanyPartner? of = null)
    {
        var failure = FamilyRules.Check(situation, [Alice, Paul, Jeanne], of ?? Paul, Today);
        Assert.True(failure is null || failure.Code == CompanyCodes.InvalidFamilyField, failure?.Code);
        return (string?)failure?.Metadata!["field"];
    }

    private static string? Refused(params FamilyRelative[] relatives) => Refused(Situation with { Relatives = relatives });

    [Fact]
    public void A_complete_situation_is_accepted()
    {
        Assert.Null(Refused(Situation));
        Assert.Null(Refused(Situation with
        {
            Union = FamilyUnion.Married, Regime = MarriageRegime.Community, SharesOfCouple = true,
            Relatives =
            [
                Marc with { Name = null, Partner = Jeanne.Id, Link = FamilyLink.Partner, BirthDate = new LocalDate(1960, 1, 1) },
                Marc with { Name = null, Person = Alice.Person, OfCouple = true, Gifts = [new(Today, 0.01m, true)], WillPercent = 100m },
            ],
        }));
        Assert.Null(Refused(Situation with { OtherAssets = null }, Alice));
    }

    [Fact]
    public void A_union_and_a_partner_go_together()
    {
        var spouse = Named("Jeanne", FamilyLink.Partner);

        Assert.Equal("regime", Refused(Situation with { Union = FamilyUnion.Married, Relatives = [spouse] }));
        Assert.Equal("regime", Refused(Situation with { Union = FamilyUnion.Pacs, Regime = MarriageRegime.Community, Relatives = [spouse] }));
        Assert.Equal("relatives", Refused(Situation with { Union = FamilyUnion.Pacs }));
        Assert.Equal("relatives", Refused(spouse));
        Assert.Equal("relatives", Refused(Situation with { Union = FamilyUnion.Pacs, Relatives = [spouse, Named("Marc", FamilyLink.Partner)] }));
    }

    [Fact]
    public void A_relative_is_one_other_person()
    {
        Assert.Equal("relatives[1].name", Refused(Marc, Marc with { Name = " " }));
        Assert.Equal("relatives[0].name", Refused(Marc with { Person = Alice.Person }));
        Assert.Equal("relatives[0].name", Refused(Marc with { Partner = Jeanne.Id }));
        Assert.Equal("relatives[0].partnerId", Refused(Marc with { Name = null, Partner = Guid.NewGuid() }));
        Assert.Equal("relatives[0].partnerId", Refused(Marc with { Name = null, Partner = Alice.Id }));
        Assert.Equal("relatives[0].partnerId", Refused(Marc with { Name = null, Partner = Paul.Id }));
        Assert.Equal("relatives[0].personId", Refused(Situation with { Relatives = [Marc with { Name = null, Person = Alice.Person }] }, Alice));
        Assert.Equal("relatives", Refused(Marc with { Name = null, Person = Alice.Person }, Marc with { Name = null, Person = Alice.Person }));
        Assert.Equal("relatives", Refused(Marc with { Name = null, Partner = Jeanne.Id }, Marc with { Name = null, Partner = Jeanne.Id }));
        Assert.Null(Refused(Marc, Named("Marc"))); // two relatives may share a name
    }

    [Fact]
    public void Two_parents_at_most()
        => Assert.Equal("relatives", Refused(Named("A", FamilyLink.Parent), Named("B", FamilyLink.Parent), Named("C", FamilyLink.Parent)));

    [Fact]
    public void A_situation_keeps_a_sensible_size()
    {
        Assert.Equal("relatives", Refused(Enumerable.Range(0, FamilyRules.RelativesMax + 1).Select(i => Named($"{i}")).ToArray()));
        Assert.Equal("relatives[0].gifts", Refused(Marc with { Gifts = Enumerable.Repeat(new FamilyGift(Today, 1m, false), FamilyRules.GiftsMax + 1).ToList() }));
    }

    [Fact]
    public void Dates_are_past()
    {
        Assert.Equal("relatives[0].birthDate", Refused(Marc with { BirthDate = Today.PlusDays(1) }));
        Assert.Equal("relatives[0].birthDate", Refused(Marc with { BirthDate = new LocalDate(1899, 12, 31) }));
        Assert.Equal("relatives[0].gifts[1].on", Refused(Marc with { Gifts = [new(Today, 1m, false), new(Today.PlusDays(1), 1m, false)] }));
        Assert.Equal("relatives[0].gifts[0].on", Refused(Marc with { Gifts = [new(new LocalDate(1899, 12, 31), 1m, false)] }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_gift_has_a_value(int amount)
        => Assert.Equal("relatives[0].gifts[0].amount", Refused(Marc with { Gifts = [new(Today, amount, false)] }));

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("33.333")]
    public void A_will_leaves_a_percentage(string percent)
        => Assert.Equal("relatives[0].willPercent", Refused(Marc with { WillPercent = decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture) }));

    [Fact]
    public void A_will_names_one_person()
        => Assert.Equal("relatives[1].willPercent", Refused(Marc with { WillPercent = 10m }, Named("Jeanne") with { WillPercent = 10m }));

    [Fact]
    public void An_outside_partner_says_what_else_they_own()
    {
        Assert.Equal("otherAssets", Refused(Situation with { OtherAssets = null }));
        Assert.Equal("otherAssets", Refused(Situation with { OtherAssets = -1m }));
    }
}
