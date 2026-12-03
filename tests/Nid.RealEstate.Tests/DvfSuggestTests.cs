using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;

namespace Nid.RealEstate.Tests;

public class DvfSuggestTests
{
    // The demo point (10 rue de l'Exemple, 69002 Lyon); sales are invented around it.
    private const decimal Lat = 45.75m;
    private const decimal Lon = 4.83m;
    private const double MetresPerDegree = 6_371_008.8 * Math.PI / 180;
    private static readonly LocalDate Today = new(2026, 12, 1);
    private static readonly LocalDate May2026 = new(2026, 5, 15);
    private static readonly DvfSubject Flat50 = new(Dwelling.Flat, 50m, Lat, Lon);

    private static decimal North(int metres) => Lat + (decimal)(metres / MetresPerDegree);

    private static DvfSale Sale(int metresNorth, decimal perM2, LocalDate soldOn, decimal surface = 50m, Dwelling dwelling = Dwelling.Flat)
        => new($"M{metresNorth}-{perM2}-{soldOn}-{surface}-{dwelling}", soldOn, "69382", dwelling, surface, 2, perM2 * surface, North(metresNorth), Lon);

    // Ten flats of 50 m², €/m² 3000 … 3900, the 3000 nearest (30 m) to the 3900 farthest (300 m).
    private static List<DvfSale> TenSales(LocalDate soldOn)
        => Enumerable.Range(0, 10).Select(i => Sale(30 * (i + 1), 3000m + 100m * i, soldOn)).ToList();

    [Fact]
    public void Distance_is_great_circle_in_metres()
    {
        Assert.InRange(DvfSuggest.DistanceM(Lat, Lon, Lat + 0.009m, Lon), 1000, 1002);
        Assert.Equal(0, DvfSuggest.DistanceM(Lat, Lon, Lat, Lon));
    }

    [Fact]
    public void Area_holds_the_widest_circle()
    {
        var area = DvfSuggest.Area(Flat50);
        var dLat = (decimal)(5000 / MetresPerDegree);
        var dLon = (decimal)(5000 / (MetresPerDegree * Math.Cos((double)Lat * Math.PI / 180)));

        Assert.Equal(Dwelling.Flat, area.Dwelling);
        Assert.Equal(35m, area.MinSurface);
        Assert.Equal(65m, area.MaxSurface);
        Assert.True(area.North > Lat + dLat && area.South < Lat - dLat);
        Assert.True(area.East > Lon + dLon && area.West < Lon - dLon);
        Assert.True(DvfSuggest.DistanceM(Lat, Lon, Lat, Lon + dLon) >= 4999);
    }

    [Fact]
    public void Keeps_the_same_dwelling_and_a_surface_within_30_percent()
    {
        // One €/m² for all: the interquartile range is zero and nothing is an outlier.
        var sales = Enumerable.Range(1, 8).Select(i => Sale(10 * i, 3000m, May2026)).ToList();
        sales.AddRange([
            Sale(100, 3000m, May2026, 35m), Sale(110, 3000m, May2026, 65m),
            Sale(120, 3000m, May2026, 34.9m), Sale(130, 3000m, May2026, 65.1m), Sale(140, 3000m, May2026, 50m, Dwelling.House),
        ]);

        var result = DvfSuggest.Compute(Flat50, sales, Today)!;

        Assert.Equal(10, result.Count);
        Assert.Equal(0, result.Discarded);
        Assert.Contains(result.Comparables, c => c.SurfaceM2 == 35m);
        Assert.Contains(result.Comparables, c => c.SurfaceM2 == 65m);
        Assert.DoesNotContain(result.Comparables, c => c.SurfaceM2 is 34.9m or 65.1m);
        Assert.Equal(150_000m, result.Value);
        Assert.Equal(150_000m, result.Low);
        Assert.Equal(150_000m, result.High);
    }

    [Fact]
    public void The_ten_sale_vector()
    {
        var result = DvfSuggest.Compute(Flat50, TenSales(May2026), Today)!;

        Assert.Equal(173_000m, result.Value);
        Assert.Equal(161_000m, result.Low);
        Assert.Equal(184_000m, result.High);
        Assert.Equal(3_450m, result.MedianPerM2);
        Assert.Equal(50m, result.SurfaceM2);
        Assert.Equal(DvfConfidence.Medium, result.Confidence);
        Assert.Equal([new DvfReason("few_sales", Count: 10)], result.Reasons);
        Assert.Equal(10, result.Count);
        Assert.Equal(0, result.Discarded);
        Assert.Equal(May2026, result.NewestSale);
        Assert.Equal(500, result.RadiusM);
        Assert.Equal(new LocalDate(2023, 12, 1), result.Since);
        Assert.Equal(10, result.Comparables.Count);
        for (var i = 0; i < 10; i++)
        {
            var c = result.Comparables[i];
            Assert.Equal(3000m + 100m * i, c.PricePerM2);
            Assert.Equal((3000m + 100m * i) * 50m, c.Price);
            Assert.InRange(c.DistanceM, 30 * (i + 1) - 1, 30 * (i + 1) + 1);
            Assert.Equal(May2026, c.SoldOn);
            Assert.Equal(2, c.Rooms);
        }
    }

    [Fact]
    public void Widens_the_radius_until_ten_sales()
    {
        var sales = Enumerable.Range(0, 8).Select(i => Sale(400, 3000m + 100m * i, May2026))
            .Concat(Enumerable.Range(0, 4).Select(i => Sale(900, 3200m + 100m * i, May2026))).ToList();

        var result = DvfSuggest.Compute(Flat50, sales, Today)!;

        Assert.Equal(1000, result.RadiusM);
        Assert.Equal(12, result.Count);
        Assert.NotNull(result.Since);
    }

    [Fact]
    public void Widens_to_all_years_when_36_months_are_not_enough()
    {
        var sales = Enumerable.Range(0, 6).Select(i => Sale(3000, 3000m + 100m * i, May2026))
            .Concat(Enumerable.Range(0, 6).Select(i => Sale(300, 3000m + 100m * i, new LocalDate(2021, 6, 1)))).ToList();

        var result = DvfSuggest.Compute(Flat50, sales, Today)!;

        Assert.Equal(5000, result.RadiusM);
        Assert.Null(result.Since);
        Assert.Equal(12, result.Count);
    }

    [Fact]
    public void Between_five_and_nine_suggests_with_low_confidence()
    {
        var result = DvfSuggest.Compute(Flat50, TenSales(May2026).Take(7).ToList(), Today)!;

        Assert.Equal(7, result.Count);
        Assert.Equal(DvfConfidence.Low, result.Confidence);
        Assert.Contains(new DvfReason("few_sales", Count: 7), result.Reasons);
        // Odd count: median h = 3 → 3300, P25 h = 1.5 → 3150, P75 h = 4.5 → 3450 (× 50 m²).
        Assert.Equal(165_000m, result.Value);
        Assert.Equal(158_000m, result.Low);
        Assert.Equal(173_000m, result.High);
        // Seven recent sales within 300 m: the fallback names the narrowest step holding them.
        Assert.Equal(500, result.RadiusM);
        Assert.Equal(new LocalDate(2023, 12, 1), result.Since);
    }

    [Fact]
    public void Fewer_than_five_kept_after_outliers_is_too_few()
    {
        var sales = new[] { 3000m, 3100m, 3200m, 3300m, 40_000m }.Select((perM2, i) => Sale(30 * (i + 1), perM2, May2026)).ToList();

        Assert.Null(DvfSuggest.Compute(Flat50, sales, Today));
    }

    [Fact]
    public void The_spread_percent_is_above_the_threshold_that_fired()
    {
        // Ten €/m² 3950 ± 222 steps: P25 3450.5, median 3950, P75 4449.5 → 999 / 3950 = 0.2529, shown as 26 (not 25).
        var sales = Enumerable.Range(0, 10).Select(i => Sale(30 * (i + 1), 3950m + 222m * (i - 4.5m), May2026)).ToList();

        var result = DvfSuggest.Compute(Flat50, sales, Today)!;

        Assert.Contains(new DvfReason("spread", Percent: 26), result.Reasons);
    }

    [Fact]
    public void Under_five_at_the_widest_is_too_few()
        => Assert.Null(DvfSuggest.Compute(Flat50, TenSales(May2026).Take(4).ToList(), Today));

    [Fact]
    public void A_surface_ten_times_too_big_finds_none()
        => Assert.Null(DvfSuggest.Compute(Flat50 with { SurfaceM2 = 500m }, TenSales(May2026), Today));

    [Fact]
    public void Discards_outliers_beyond_one_and_a_half_iqr()
    {
        var sales = TenSales(May2026);
        sales.AddRange([Sale(310, 400m, May2026), Sale(320, 40_000m, May2026)]);

        var result = DvfSuggest.Compute(Flat50, sales, Today)!;

        Assert.Equal(2, result.Discarded);
        Assert.Equal(10, result.Count);
        Assert.Equal(173_000m, result.Value);
        Assert.Equal(161_000m, result.Low);
        Assert.Equal(184_000m, result.High);
    }

    [Fact]
    public void Good_with_twenty_recent_close_sales()
    {
        var newest = new LocalDate(2026, 5, 1);
        var sales = Enumerable.Range(0, 20).Select(i => Sale(20 * (i + 1), 3000m + 50m * i, newest.PlusDays(-i))).ToList();

        var result = DvfSuggest.Compute(Flat50, sales, Today)!;

        Assert.Equal(DvfConfidence.Good, result.Confidence);
        Assert.Empty(result.Reasons);
        Assert.Equal(newest, result.NewestSale);
    }

    // Twelve €/m² from 3850 by 300: median 5500, interquartile range 1650, a spread of 0.30.
    private static List<DvfSale> TwelveSpread(LocalDate newest)
        => Enumerable.Range(0, 12).Select(i => Sale(20 * (i + 1), 3850m + 300m * i, newest.PlusDays(-i))).ToList();

    [Fact]
    public void Names_each_criterion_that_lowered_it()
    {
        var newest = new LocalDate(2025, 6, 1);

        var result = DvfSuggest.Compute(Flat50, TwelveSpread(newest), Today)!;

        Assert.Equal(DvfConfidence.Medium, result.Confidence);
        Assert.Equal(
            [new DvfReason("few_sales", Count: 12), new DvfReason("old_sales", Newest: newest), new DvfReason("spread", Percent: 30)],
            result.Reasons);
    }

    [Fact]
    public void An_old_newest_sale_makes_it_low()
    {
        var result = DvfSuggest.Compute(Flat50, TenSales(new LocalDate(2024, 11, 1)), Today)!;

        Assert.Equal(DvfConfidence.Low, result.Confidence);
        Assert.Contains(new DvfReason("old_sales", Newest: new LocalDate(2024, 11, 1)), result.Reasons);
    }

    [Fact]
    public void Lists_the_hundred_nearest()
    {
        var sales = Enumerable.Range(0, 150).Select(i => Sale(3 * (i + 1), 3000m + 10m * (i % 10), May2026)).Reverse().ToList();

        var result = DvfSuggest.Compute(Flat50, sales, Today)!;

        Assert.Equal(150, result.Count);
        Assert.Equal(100, result.Comparables.Count);
        Assert.Equal(result.Comparables.OrderBy(c => c.DistanceM).Select(c => c.DistanceM), result.Comparables.Select(c => c.DistanceM));
        Assert.True(result.Comparables[^1].DistanceM <= 301);
    }

    [Fact]
    public void Bounds_are_inclusive()
    {
        // Sold exactly 36 months before today, on the 500 m circle: still in the first step.
        var sales = TenSales(new LocalDate(2023, 12, 1));
        sales[^1] = sales[^1] with { Latitude = North(500) };
        Assert.Equal(500, DvfSuggest.DistanceM(Lat, Lon, North(500), Lon));

        var result = DvfSuggest.Compute(Flat50, sales, Today)!;

        Assert.Equal(500, result.RadiusM);
        Assert.Equal(10, result.Count);
    }

    [Fact]
    public void A_truncated_set_trusts_only_the_radii_it_covers()
    {
        // Eight at 400 m, four at 900 m: complete, 1000 m holds ten; truncated at 950 m, the 1000 m step may miss sales.
        var sales = Enumerable.Range(0, 8).Select(i => Sale(400, 3000m + 100m * i, May2026))
            .Concat(Enumerable.Range(0, 4).Select(i => Sale(900, 3200m + 100m * i, May2026))).ToList();

        Assert.Equal(1000, DvfSuggest.Compute(Flat50, sales, Today)!.RadiusM);
        var truncated = DvfSuggest.Compute(Flat50, sales, Today, maxRadiusM: 950)!;
        Assert.Equal((500, 8), (truncated.RadiusM, truncated.Count));
        Assert.Equal(1000, DvfSuggest.Compute(Flat50, sales, Today, maxRadiusM: 1000)!.RadiusM);
    }

    [Fact]
    public void A_set_truncated_inside_the_first_radius_still_uses_it()
    {
        var result = DvfSuggest.Compute(Flat50, TenSales(May2026), Today, maxRadiusM: 300)!;

        Assert.Equal((500, 10, 173_000m), (result.RadiusM, result.Count, result.Value));
    }

    [Fact]
    public void Moved_beyond_the_threshold_only()
    {
        bool Moved(decimal value, decimal? latest) => DvfSuggest.Moved(value, latest, 0.03m);

        // No valuation, or one that cannot be compared with (zero, negative): always moved.
        Assert.True(Moved(173_000m, null));
        Assert.True(Moved(173_000m, 0m));
        Assert.True(Moved(173_000m, -1m));
        // Exactly 3 % is not enough, either way.
        Assert.False(Moved(103m, 100m));
        Assert.False(Moved(97m, 100m));
        Assert.False(Moved(173_000m, 168_000m));   // 2.98 %
        Assert.True(Moved(173_000m, 167_900m));    // 3.04 %
        Assert.True(Moved(173_000m, 180_000m));    // 3.9 % below
        Assert.False(Moved(173_000m, 173_000m));
    }
}
