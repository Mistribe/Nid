using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;

namespace Nid.RealEstate.Tests;

/// <summary>Succession spec, « Duties »: the scales, the usufruct's rates and what a will may leave.</summary>
public class EstateRulesTests
{
    private static readonly EstateYear Year = EstateRules.For(new LocalDate(2027, 1, 1));

    [Theory]
    [InlineData(FamilyLink.Child, 0, 0)]
    [InlineData(FamilyLink.Child, 8_072, 403.60)]
    [InlineData(FamilyLink.Child, 12_109, 807.30)]
    [InlineData(FamilyLink.Child, 15_932, 1_380.75)]
    [InlineData(FamilyLink.Child, 102_950, 18_784.35)]
    [InlineData(FamilyLink.Child, 552_324, 108_659.15)]
    [InlineData(FamilyLink.Child, 902_838, 213_813.35)]
    [InlineData(FamilyLink.Child, 1_805_677, 574_948.95)]
    [InlineData(FamilyLink.Child, 1_805_777, 574_993.95)]
    [InlineData(FamilyLink.Parent, 8_072, 403.60)]
    [InlineData(FamilyLink.Sibling, 24_430, 8_550.50)]
    [InlineData(FamilyLink.Sibling, 24_431, 8_550.95)]
    [InlineData(FamilyLink.NephewNiece, 1_000, 550)]
    [InlineData(FamilyLink.Relative, 1_000, 550)]
    [InlineData(FamilyLink.Other, 1_000, 600)]
    [InlineData(FamilyLink.Partner, 1_000_000, 0)]
    public void Each_bracket_s_edge(FamilyLink link, double taxable, double duties)
        => Assert.Equal(Math.Round((decimal)duties, 2), EstateRules.Scale(Year, link, (decimal)taxable));

    [Theory]
    [InlineData(FamilyLink.Child, 100_000)]
    [InlineData(FamilyLink.Parent, 100_000)]
    [InlineData(FamilyLink.Sibling, 15_932)]
    [InlineData(FamilyLink.NephewNiece, 7_967)]
    [InlineData(FamilyLink.Relative, 1_594)]
    [InlineData(FamilyLink.Other, 1_594)]
    public void Each_link_s_allowance(FamilyLink link, int allowance) => Assert.Equal(allowance, Year.Allowance(link));

    [Theory]
    [InlineData(20, 0.9)]
    [InlineData(21, 0.8)]
    [InlineData(31, 0.7)]
    [InlineData(41, 0.6)]
    [InlineData(50, 0.6)]
    [InlineData(51, 0.5)]
    [InlineData(61, 0.4)]
    [InlineData(71, 0.3)]
    [InlineData(81, 0.2)]
    [InlineData(90, 0.2)]
    [InlineData(91, 0.1)]
    public void The_usufruct_by_age(int age, double rate) => Assert.Equal(Math.Round((decimal)rate, 1), EstateRules.UsufructRate(age));

    [Fact]
    public void What_a_will_may_leave()
    {
        Assert.Equal(1m / 2, EstateRules.Free(1, true));
        Assert.Equal(1m / 3, EstateRules.Free(2, false));
        Assert.Equal(1m / 4, EstateRules.Free(3, false));
        Assert.Equal(1m / 4, EstateRules.Free(5, true));
        Assert.Equal(3m / 4, EstateRules.Free(0, true));
        Assert.Equal(1m, EstateRules.Free(0, false));
    }
}
