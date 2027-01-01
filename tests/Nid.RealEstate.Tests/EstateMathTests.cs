using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;

namespace Nid.RealEstate.Tests;

/// <summary>Succession spec, « Worked examples » and « Rules », on the SCI of <see cref="CompanyMathTests"/>.</summary>
public class EstateMathTests
{
    private static readonly LocalDate On = new(2027, 1, 1);
    private static readonly CompanyPartner Alice = Member(400);
    private static readonly CompanyPartner Bob = Member(400);
    private static readonly CompanyPartner Paul = new(Guid.NewGuid(), null, "Paul", 200);
    private static readonly CompanyPartner[] Tilleuls = [Alice, Bob, Paul];

    private static readonly FamilyRelative AliceChild = Relative(FamilyLink.Child) with { Person = Alice.Person, Name = null };
    private static readonly FamilyRelative Marc = Relative(FamilyLink.Child, "Marc");
    private static readonly FamilyRelative AliceWife = Relative(FamilyLink.Partner) with { Person = Alice.Person, Name = null };
    private static readonly FamilyRelative Lea = Relative(FamilyLink.Child, "Léa") with { OfCouple = true };

    private static readonly FamilySituation Single = new(FamilyUnion.None, null, false, false, false, [], null);

    private static CompanyPartner Member(int shares) => new(Guid.NewGuid(), new PersonId(Guid.NewGuid()), null, shares);

    private static FamilyRelative Relative(FamilyLink link, string name = "Jeanne") => new(Guid.NewGuid(), link, null, null, name, null, false, [], null);

    private static EstateOutcome Of(CompanyPartner deceased, FamilySituation situation, decimal other, decimal house = 300_000m, CompanyPartner[]? partners = null)
    {
        var all = partners ?? Tilleuls;
        var statement = new CompanyStatement(Guid.NewGuid(), On, house, 100_000m, new Dictionary<Guid, decimal> { [all[0].Id] = 10_000m }, null);
        // Alice, 45.
        return EstateMath.Of(new EstateInput(On, all, CompanyMath.Of(all, statement, On), deceased.Id, situation, other, new LocalDate(1981, 6, 1)));
    }

    private static FamilySituation Parent(params FamilyRelative[] relatives) => Single with { Relatives = relatives };

    private static FamilyRelative Given(FamilyRelative to, LocalDate on, decimal amount, bool exempt = false)
        => to with { Gifts = [new(on, amount, exempt)] };

    private static FamilySituation Married(params FamilyRelative[] others)
        => Single with { Union = FamilyUnion.Married, Regime = MarriageRegime.Community, SharesOfCouple = true, Relatives = [AliceWife, .. others] };

    private static EstateScenario Only(EstateOutcome outcome)
    {
        Assert.Null(outcome.Reason);
        return Assert.Single(outcome.Scenarios);
    }

    private static EstateHeir Heir(EstateScenario scenario, FamilyRelative relative) => scenario.Heirs.Single(h => h.Relative == relative.Id);

    /// <summary>Shares, those in bare ownership, those used, by line.</summary>
    private static (Guid Who, int Shares, int Bare, int Use)[] Split(EstateScenario scenario)
        => scenario.Split.Select(l => (l.Partner ?? l.Relative!.Value, l.Shares, l.Bare, l.UseOf)).ToArray();

    [Fact]
    public void Paul_leaves_his_shares_to_his_two_children()
    {
        var outcome = Of(Paul, Parent(AliceChild, Marc), 150_000m);
        var scenario = Only(outcome);

        Assert.Equal((38_000m, 0m, 150_000m, 9_400m, 1_500m, 195_900m),
            (outcome.SharesValue, outcome.Owed, outcome.OtherAssets, outcome.Furniture, outcome.Funeral, outcome.Net));
        Assert.Equal([97_950m, 97_950m], scenario.Heirs.Select(h => h.Received));
        Assert.All(scenario.Heirs, h => Assert.Equal((0.5m, 100_000m, 0m, 0m), (h.Full, h.Allowance, h.Taxable, h.Duties)));
        Assert.Equal([(Alice.Id, 500, 0, 0), (Bob.Id, 400, 0, 0), (Marc.Id, 100, 0, 0)], Split(scenario));
        Assert.Empty(outcome.Warnings);
    }

    [Fact]
    public void A_larger_estate_is_taxed_above_the_allowance()
    {
        var outcome = Of(Paul, Parent(AliceChild, Marc), 350_000m);

        Assert.Equal(405_900m, outcome.Net);
        Assert.All(Only(outcome).Heirs, h => Assert.Equal((102_950m, 18_784m), (h.Taxable, h.Duties)));
        Assert.Equal(37_568m, Only(outcome).Duties);
    }

    [Fact]
    public void A_gift_of_five_years_ago_uses_the_allowance()
    {
        var outcome = Of(Paul, Parent(Given(AliceChild, On.PlusYears(-5), 60_000m), Marc), 350_000m);

        Assert.Equal((60_000m, 162_950m, 30_784m),
            (Heir(Only(outcome), AliceChild).GiftsCounted, Heir(Only(outcome), AliceChild).Taxable, Heir(Only(outcome), AliceChild).Duties));
        Assert.Equal(18_784m, Heir(Only(outcome), Marc).Duties);
        Assert.Equal(["gifts_unequal"], outcome.Warnings);
    }

    [Fact]
    public void A_gift_above_the_allowance_uses_the_low_brackets()
    {
        var outcome = Of(Paul, Parent(Given(AliceChild, On.PlusYears(-5), 115_932m)), 0m);

        // 38 000 + 1 900 - 1 500 = 38 400, all at 20 %: the gift has used the brackets below.
        Assert.Equal((38_400m, 7_680m), (Only(outcome).Heirs[0].Taxable, Only(outcome).Heirs[0].Duties));
    }

    [Fact]
    public void A_gift_counts_until_its_fifteenth_year()
    {
        decimal Counted(LocalDate on, bool exempt = false)
            => Only(Of(Paul, Parent(Given(AliceChild, on, 60_000m, exempt)), 0m)).Heirs[0].GiftsCounted;

        Assert.Equal(0m, Counted(On.PlusYears(-15)));
        Assert.Equal(60_000m, Counted(On.PlusYears(-15).PlusDays(1)));
        Assert.Equal(0m, Counted(On.PlusYears(-1), exempt: true));
    }

    [Fact]
    public void A_gift_made_in_2027_is_flagged()
        => Assert.Contains("gift_2027", Of(Paul, Parent(Given(AliceChild, On, 1_000m, exempt: true)), 0m).Warnings);

    [Fact]
    public void A_typed_amount_says_nothing_of_the_couples_items()
        => Assert.Empty(Of(Bob, Married(Lea) with { OtherAssets = 100_000m }, 100_000m).Warnings);

    [Theory]
    [InlineData(75, 2, 250, 0)] // the law's 1/2 of what is left would be 1/8
    [InlineData(60, 2, 250, 75)]
    [InlineData(75, 1, 250, 0)]
    [InlineData(20, 2, 400, 200)] // above the reserve: the law's shares as they are
    public void A_will_leaves_the_spouse_their_reserve(int percent, int parents, int spouseThousandths, int eachThousandths)
    {
        var friend = Relative(FamilyLink.Other) with { WillPercent = percent };
        var living = Enumerable.Range(0, parents).Select(_ => Relative(FamilyLink.Parent)).ToArray();
        var scenario = Only(Of(Bob, Married([.. living, friend]), 0m));

        Assert.Equal((spouseThousandths / 1000m, percent / 100m), (Heir(scenario, AliceWife).Full, Heir(scenario, friend).Full));
        Assert.All(living, p => Assert.Equal(eachThousandths / 1000m, scenario.Heirs.SingleOrDefault(h => h.Relative == p.Id)?.Full ?? 0m));
    }

    [Fact]
    public void A_will_for_the_spouse_already_gives_their_reserve()
    {
        var (father, mother) = (Relative(FamilyLink.Parent), Relative(FamilyLink.Parent));
        var scenario = Only(Of(Bob, Married(father, mother) with { Relatives = [AliceWife with { WillPercent = 75m }, father, mother] }, 0m));

        Assert.Equal((0.875m, 0.0625m), (Heir(scenario, AliceWife).Full, Heir(scenario, father).Full));
    }

    [Fact]
    public void Bob_usufruct()
    {
        var outcome = Of(Bob, Married(Lea), 100_000m);
        var usufruct = outcome.Scenarios[0];

        Assert.Equal((38_000m, 6_900m, 143_400m), (outcome.SharesValue, outcome.Furniture, outcome.Net));
        Assert.Equal(EstateOption.Usufruct, usufruct.Option);
        Assert.Equal((1m, 57_360m, 0m), (Heir(usufruct, Lea).Bare, Heir(usufruct, Lea).Received, Heir(usufruct, Lea).Duties));
        Assert.Equal((1m, 86_040m, 0m), (Heir(usufruct, AliceWife).Use, Heir(usufruct, AliceWife).Received, Heir(usufruct, AliceWife).Duties));
        Assert.Equal([(Alice.Id, 600, 0, 200), (Paul.Id, 200, 0, 0), (Lea.Id, 200, 200, 0)], Split(usufruct));
        Assert.Equal(["couple_assets"], outcome.Warnings);
    }

    [Fact]
    public void Bob_quarter()
    {
        var quarter = Of(Bob, Married(Lea), 100_000m).Scenarios[1];

        Assert.Equal(EstateOption.Quarter, quarter.Option);
        Assert.Equal((107_550m, 378m), (Heir(quarter, Lea).Received, Heir(quarter, Lea).Duties));
        Assert.Equal([(Alice.Id, 650, 0, 0), (Paul.Id, 200, 0, 0), (Lea.Id, 150, 0, 0)], Split(quarter));
    }

    [Fact]
    public void Both_spouses_shares_belong_to_the_couple()
    {
        var outcome = Of(Bob, Married(Lea) with { PartnerSharesOfCouple = true }, 0m);

        Assert.Equal((76_000m, 5_000m, 83_550m), (outcome.SharesValue, outcome.Owed, outcome.Net));
        Assert.Equal([(Alice.Id, 400, 0, 400), (Paul.Id, 200, 0, 0), (Lea.Id, 400, 400, 0)], Split(outcome.Scenarios[0]));
    }

    [Fact]
    public void Only_the_spouse_s_shares_belong_to_the_couple()
    {
        var outcome = Of(Bob, Married(Lea) with { SharesOfCouple = false, PartnerSharesOfCouple = true }, 0m);

        // Bob's own 400 and half of Alice's 400.
        Assert.Equal((114_000m, 5_000m), (outcome.SharesValue, outcome.Owed));
        Assert.Equal([(Alice.Id, 200, 0, 600), (Paul.Id, 200, 0, 0), (Lea.Id, 600, 600, 0)], Split(outcome.Scenarios[0]));
    }

    [Fact]
    public void A_spouse_outside_the_SCI_keeps_half_of_the_couple_s_shares()
    {
        var jeanne = Relative(FamilyLink.Partner);
        var outcome = Of(Bob, Married(Lea) with { Relatives = [jeanne, Lea] }, 0m);

        Assert.Equal([(Alice.Id, 400, 0, 0), (Paul.Id, 200, 0, 0), (jeanne.Id, 200, 0, 200), (Lea.Id, 200, 200, 0)], Split(outcome.Scenarios[0]));
    }

    [Fact]
    public void With_a_separation_of_property_only_their_own_shares_enter()
        => Assert.Equal(76_000m, Of(Bob, Married(Lea) with { Regime = MarriageRegime.Separation }, 0m).SharesValue);

    [Fact]
    public void A_child_of_another_union_leaves_only_the_quarter()
    {
        var scenario = Only(Of(Bob, Married(Lea, Marc), 0m));

        Assert.Equal(EstateOption.Quarter, scenario.Option);
        Assert.Equal([0.25m, 0.375m, 0.375m], scenario.Heirs.Select(h => h.Full));
    }

    [Fact]
    public void Married_without_child()
    {
        FamilyRelative mother = Relative(FamilyLink.Parent), father = Relative(FamilyLink.Parent, "Paul");

        Assert.Equal([0.5m, 0.25m, 0.25m], Only(Of(Bob, Married(mother, father), 0m)).Heirs.Select(h => h.Full));
        Assert.Equal([0.75m, 0.25m], Only(Of(Bob, Married(mother), 0m)).Heirs.Select(h => h.Full));
        Assert.Equal([1m], Only(Of(Bob, Married(), 0m)).Heirs.Select(h => h.Full));
        Assert.Contains("family_return", Of(Bob, Married(), 0m).Warnings);
    }

    [Fact]
    public void Unmarried_without_child()
    {
        FamilyRelative mother = Relative(FamilyLink.Parent), brother = Relative(FamilyLink.Sibling, "Marc"), sister = Relative(FamilyLink.Sibling);
        // 38 000 + 58 666.67, 5 % and -1 500: 100 000.
        var scenario = Only(Of(Paul, Parent(mother, brother, sister), 101_500m / 1.05m - 38_000m));

        Assert.Equal([0.25m, 0.375m, 0.375m], scenario.Heirs.Select(h => h.Full));
        Assert.Equal((37_500m, 7_549m), (Heir(scenario, brother).Received, Heir(scenario, brother).Duties));
    }

    [Fact]
    public void Parents_alone_take_everything()
        => Assert.Equal([0.5m, 0.5m], Only(Of(Paul, Parent(Relative(FamilyLink.Parent), Relative(FamilyLink.Parent)), 0m)).Heirs.Select(h => h.Full));

    [Fact]
    public void Siblings_alone_take_everything()
        => Assert.Equal([1m], Only(Of(Paul, Parent(Relative(FamilyLink.Sibling)), 0m)).Heirs.Select(h => h.Full));

    [Fact]
    public void A_pacs_partner_inherits_by_will_only()
    {
        var jeanne = Relative(FamilyLink.Partner);
        var pacs = Single with { Union = FamilyUnion.Pacs, Relatives = [jeanne, Marc] };
        var without = Of(Paul, pacs, 0m);
        var with = Of(Paul, pacs with { Relatives = [jeanne with { WillPercent = 30m }, Marc] }, 1_000_000m);

        Assert.Equal(["pacs_no_will"], without.Warnings);
        Assert.Equal([Marc.Id], Only(without).Heirs.Select(h => h.Relative));
        Assert.Empty(with.Warnings);
        Assert.Equal((0.3m, 0m), (Heir(Only(with), jeanne).Full, Heir(Only(with), jeanne).Duties));
        Assert.Equal(0.7m, Heir(Only(with), Marc).Full);
    }

    [Fact]
    public void A_will_is_capped()
    {
        var friend = Relative(FamilyLink.Other);
        var outcome = Of(Paul, Parent(AliceChild, Marc, friend with { WillPercent = 60m }), 101_500m / 1.05m - 38_000m);

        Assert.Equal(1m / 3, Heir(Only(outcome), friend).Full);
        Assert.Equal(19_044m, Heir(Only(outcome), friend).Duties);
        Assert.Equal(["will_capped"], outcome.Warnings);
    }

    [Fact]
    public void A_child_named_in_the_will_gets_one_line()
    {
        var outcome = Of(Bob, Married(Lea with { WillPercent = 50m }), 0m);
        var usufruct = outcome.Scenarios[0];

        Assert.Equal((0.5m, 0.5m), (Heir(usufruct, Lea).Full, Heir(usufruct, Lea).Bare));
        Assert.Equal([(Alice.Id, 600, 0, 100), (Paul.Id, 200, 0, 0), (Lea.Id, 200, 100, 0)], Split(usufruct));
        Assert.Contains("partner_part_may_differ", outcome.Warnings);
    }

    [Fact]
    public void A_will_to_everyone_s_stranger_needs_no_heir()
    {
        var friend = Relative(FamilyLink.Other);

        Assert.Equal([1m], Only(Of(Paul, Parent(friend with { WillPercent = 100m }), 0m)).Heirs.Select(h => h.Full));
    }

    [Fact]
    public void Shares_stay_whole()
    {
        var scenario = Only(Of(Paul, Parent(AliceChild, Marc, Relative(FamilyLink.Child)), 0m));

        Assert.Equal([467, 400, 67, 66], scenario.Split.Select(l => l.Shares));
        CompanyPartner[] odd = [Member(7), Member(5), Member(1)];
        var usufruct = Of(odd[1], Married() with
        {
            Relatives = [AliceWife with { Person = odd[0].Person }, Lea, Lea with { Id = Guid.NewGuid() }], PartnerSharesOfCouple = true,
        }, 0m, partners: odd).Scenarios[0];
        Assert.Equal(13, usufruct.Split.Sum(l => l.Shares));
        Assert.Equal(usufruct.Split.Sum(l => l.Bare), usufruct.Split.Sum(l => l.UseOf));
    }

    [Fact]
    public void Negative_shares_count_for_zero()
    {
        var outcome = Of(Paul, Parent(Marc), 50_000m, house: 50_000m);

        Assert.Equal((0m, 0m, 51_000m), (outcome.SharesValue, outcome.Owed, outcome.Net));
        Assert.Equal(["negative_shares"], outcome.Warnings);
    }

    [Fact]
    public void Debts_above_the_assets_leave_nothing()
    {
        var outcome = Of(Paul, Parent(Marc), -500_000m);

        Assert.Equal((0m, 0m), (outcome.Furniture, outcome.Net));
        Assert.Equal(0m, Only(outcome).Duties);
    }

    [Fact]
    public void No_estimate()
    {
        static void Refused(string reason, EstateOutcome outcome)
        {
            Assert.Equal(reason, outcome.Reason);
            Assert.Empty(outcome.Scenarios);
        }

        Refused("estate.contract_unsupported", Of(Bob, Married(Lea) with { Regime = MarriageRegime.Other }, 0m));
        Refused("estate.no_heir", Of(Paul, Single, 0m));
        var figures = CompanyMath.Of(Tilleuls, new CompanyStatement(Guid.NewGuid(), On, 300_000m, 0m, new Dictionary<Guid, decimal>(), null), On);
        Refused("estate.partner_birth_date_missing", EstateMath.Of(new EstateInput(On, Tilleuls, figures, Bob.Id, Married(Lea), 0m, null)));
    }
}
