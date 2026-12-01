using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;

namespace Nid.RealEstate.Tests;

public class DvfRulesTests
{
    private const string Address = "12 rue des Lilas 44000 Nantes";
    private static readonly PropertyLocation Located = new(47.2m, -1.5m, Address, 0.9m, "44109", Address, Instant.FromUtc(2026, 12, 1, 8, 0));
    private static readonly PropertyDvf On = PropertyDvf.Off with { OptedIn = true, OptedInBy = PersonId.New(), Dwelling = Dwelling.Flat };

    [Fact]
    public void Only_dwellings_are_eligible()
    {
        Assert.True(DvfRules.Eligible(PropertyType.PrimaryResidence));
        Assert.True(DvfRules.Eligible(PropertyType.SecondaryResidence));
        Assert.True(DvfRules.Eligible(PropertyType.Rental));
        Assert.False(DvfRules.Eligible(PropertyType.Parking));
        Assert.False(DvfRules.Eligible(PropertyType.Land));
        Assert.False(DvfRules.Eligible(PropertyType.Other));
    }

    [Fact]
    public void Geocodes_a_new_or_changed_address()
    {
        Assert.True(DvfRules.NeedsGeocoding(On, Address));
        Assert.False(DvfRules.NeedsGeocoding(On with { Location = Located }, $"  {Address} "));
        Assert.True(DvfRules.NeedsGeocoding(On with { Location = Located }, "3 quai de la Fosse 44000 Nantes"));
        Assert.False(DvfRules.NeedsGeocoding(On with { UnlocatedAddress = "zzz" }, "zzz"));
        Assert.False(DvfRules.NeedsGeocoding(PropertyDvf.Off, Address));
        Assert.False(DvfRules.NeedsGeocoding(On, "  "));
        Assert.False(DvfRules.NeedsGeocoding(On, null));
    }

    [Fact]
    public void Current_location_needs_the_same_address()
    {
        const string Lyon = "10 rue de l'Exemple, 69002 Lyon";
        var dvf = On with { Location = Located with { Address = Lyon } };
        Assert.Equal(dvf.Location, DvfRules.CurrentLocation(PropertyType.PrimaryResidence, dvf, $" {Lyon} "));
        Assert.Null(DvfRules.CurrentLocation(PropertyType.PrimaryResidence, dvf, "3 quai de la Fosse 44000 Nantes"));
        Assert.Null(DvfRules.CurrentLocation(PropertyType.PrimaryResidence, dvf with { OptedIn = false }, Lyon));
        Assert.Null(DvfRules.CurrentLocation(PropertyType.Parking, dvf, Lyon));
        Assert.Null(DvfRules.CurrentLocation(PropertyType.PrimaryResidence, On, Lyon));
    }

    [Fact]
    public void Accepts_from_the_minimum_score()
    {
        Assert.True(DvfRules.Accept(new GeocodeMatch(1m, 2m, "x", 0.6m, "44109"), 0.6m));
        Assert.False(DvfRules.Accept(new GeocodeMatch(1m, 2m, "x", 0.59m, "44109"), 0.6m));
        Assert.False(DvfRules.Accept(null, 0.6m));
    }
}
