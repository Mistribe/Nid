using Nid.RealEstate.Domain;

namespace Nid.RealEstate.Tests;

public class DvfDepartementsTests
{
    private static readonly string[] All = [.. Enumerable.Range(1, 95).Where(n => n != 20).Select(n => n.ToString("00")), "2A", "2B", "971", "972", "973", "974", "976"];

    [Theory]
    [InlineData("69382", "69")]
    [InlineData("2A004", "2A")]
    [InlineData("97105", "971")]
    [InlineData("75111", "75")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("69", null)]
    [InlineData(" 69382 ", "69")]
    [InlineData(" 69 ", null)]
    public void Reads_the_departement_from_the_city_code(string? cityCode, string? expected)
        => Assert.Equal(expected, DvfDepartements.Of(cityCode));

    [Fact]
    public void Every_departement_is_listed()
    {
        Assert.Equal(101, All.Length);
        Assert.Equal(101, DvfDepartements.Listed.Count);
        Assert.All(All, d => Assert.Contains(d, DvfDepartements.Listed));
    }

    [Fact]
    public void Neighbours_are_symmetric()
    {
        foreach (var a in All)
        {
            Assert.DoesNotContain(a, DvfDepartements.Neighbours(a));
            foreach (var b in DvfDepartements.Neighbours(a))
                Assert.Contains(a, DvfDepartements.Neighbours(b));
        }
    }

    [Fact]
    public void Paris_neighbours_its_inner_ring() => Assert.Equal(new HashSet<string> { "92", "93", "94" }, DvfDepartements.Neighbours("75"));

    [Fact]
    public void Corsica_and_overseas()
    {
        Assert.Equal(new HashSet<string> { "2B" }, DvfDepartements.Neighbours("2A"));
        Assert.Empty(DvfDepartements.Neighbours("971"));
        Assert.Empty(DvfDepartements.Neighbours("zz"));
    }

    [Fact]
    public void Uncovered_departements_load_nothing()
    {
        var plan = DvfDepartements.Plan(["57"]);
        Assert.Empty(plan.Load);
        Assert.Equal(new HashSet<string> { "57" }, plan.NotCovered);
        Assert.False(DvfDepartements.Covered("976"));
        Assert.True(DvfDepartements.Covered("54"));
        Assert.Equal(new HashSet<string> { "54", "55", "88" }, DvfDepartements.Plan(["54"]).Load);
    }

    [Fact]
    public void Plan_merges_homes()
        => Assert.Equal(new HashSet<string> { "75", "92", "93", "94", "2A", "2B" }, DvfDepartements.Plan(["75", "75", "2A"]).Load);
}
