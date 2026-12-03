using Nid.RealEstate.Contracts;
using NodaTime;

namespace Nid.RealEstate.Domain;

/// <summary>The property a valuation is sought for; its surface is checked positive upstream.</summary>
public sealed record DvfSubject(Dwelling Dwelling, decimal SurfaceM2, decimal Latitude, decimal Longitude);

/// <summary>Wire <c>good</c> / <c>medium</c> / <c>low</c>.</summary>
public enum DvfConfidence { Good, Medium, Low }

/// <summary>A criterion that kept the confidence from good: <c>few_sales</c> (Count), <c>old_sales</c> (Newest), <c>spread</c> (Percent).</summary>
public sealed record DvfReason(string Code, int? Count = null, LocalDate? Newest = null, int? Percent = null);

public sealed record DvfComparable(LocalDate SoldOn, decimal SurfaceM2, int? Rooms, decimal Price, decimal PricePerM2, int DistanceM);

/// <summary>
/// A valuation from comparable sales. <c>Since</c> null: every loaded year; <c>Count</c> the kept sales; <c>Comparables</c> the kept
/// ones, nearest first, at most <see cref="DvfSuggest.MaxListed"/>.
/// </summary>
public sealed record DvfSuggestion(
    decimal Value, decimal Low, decimal High, decimal MedianPerM2, decimal SurfaceM2, DvfConfidence Confidence, IReadOnlyList<DvfReason> Reasons,
    int Count, int Discarded, LocalDate NewestSale, int RadiusM, LocalDate? Since, IReadOnlyList<DvfComparable> Comparables);

/// <summary>Suggests a value from nearby public sales (DVF): comparables, outliers dropped, median €/m², confidence.</summary>
public static class DvfSuggest
{
    public const decimal SurfaceTolerance = 0.30m;
    public const int RecentMonths = 36;
    public static readonly IReadOnlyList<int> Radii = [500, 1000, 2000, 5000];
    public const int Enough = 10;
    public const int Minimum = 5;
    public const int MaxListed = 100;

    public const int GoodCount = 20;
    public const int LowCount = 10;
    public const int GoodMonths = 12;
    public const int LowMonths = 24;
    public const decimal GoodSpread = 0.25m;
    public const decimal LowSpread = 0.50m;

    private const double EarthRadiusM = 6_371_008.8;
    private const double MetresPerDegree = 111_320;

    /// <summary>The box holding the widest circle (each side widened by 1 %), surfaces within the tolerance.</summary>
    public static DvfArea Area(DvfSubject s)
    {
        double r = Radii[^1] * 1.01;
        var dLat = (decimal)(r / MetresPerDegree);
        var dLon = (decimal)(r / (MetresPerDegree * Math.Cos(Rad(s.Latitude))));
        return new DvfArea(s.Dwelling, s.SurfaceM2 * (1 - SurfaceTolerance), s.SurfaceM2 * (1 + SurfaceTolerance),
            s.Latitude - dLat, s.Latitude + dLat, s.Longitude - dLon, s.Longitude + dLon);
    }

    /// <summary>Great-circle (haversine) distance, rounded to the metre.</summary>
    public static int DistanceM(decimal lat1, decimal lon1, decimal lat2, decimal lon2)
    {
        double dLat = Rad(lat2 - lat1), dLon = Rad(lon2 - lon1);
        var a = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Pow(Math.Sin(dLon / 2), 2);
        return (int)Math.Round(2 * EarthRadiusM * Math.Asin(Math.Sqrt(a)), MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Null when too few: the first ladder step (36 months then every year, each over the radii) with <see cref="Enough"/> sales,
    /// else the widest when it holds <see cref="Minimum"/>; outliers beyond 1.5 × IQR of the €/m² are then dropped.
    /// <paramref name="sales"/> must hold every sale within the radius picked; the ones outside the area are ignored.
    /// <paramref name="maxRadiusM"/>: a read cut at its cap holds every sale only up to its farthest one, so no wider radius is tried (the first always is).
    /// </summary>
    public static DvfSuggestion? Compute(DvfSubject subject, IReadOnlyList<DvfSale> sales, LocalDate today, int? maxRadiusM = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(subject.SurfaceM2);
        var area = Area(subject);
        var candidates = sales
            .Where(s => s.Dwelling == subject.Dwelling && s.SurfaceM2 >= area.MinSurface && s.SurfaceM2 <= area.MaxSurface)
            .Select(s => (Sale: s, Distance: DistanceM(subject.Latitude, subject.Longitude, s.Latitude, s.Longitude), PerM2: s.Price / s.SurfaceM2))
            .ToList();

        // The first radius always: a read cut inside it is a denser, closer sample, not a missing one.
        var radii = Radii.Where((r, i) => i == 0 || r <= (maxRadiusM ?? int.MaxValue)).ToList();
        var recent = today.PlusMonths(-RecentMonths);
        var steps = radii.Select(r => (Since: (LocalDate?)recent, Radius: r)).Concat(radii.Select(r => (Since: (LocalDate?)null, Radius: r))).ToList();
        bool Within(int distance, LocalDate soldOn, (LocalDate? Since, int Radius) step)
            => distance <= step.Radius && (step.Since is not { } d || soldOn >= d);
        var chosen = steps
            .Select(st => candidates.Where(c => Within(c.Distance, c.Sale.SoldOn, st)).ToList())
            .FirstOrDefault(set => set.Count >= Enough)
            ?? candidates.Where(c => Within(c.Distance, c.Sale.SoldOn, steps[^1])).ToList();
        if (chosen.Count < Minimum)
            return null;

        var all = chosen.Select(c => c.PerM2).Order().ToList();
        var (q1, q3) = (Quantile(all, 0.25m), Quantile(all, 0.75m));
        var fence = 1.5m * (q3 - q1);
        var kept = chosen.Where(c => c.PerM2 >= q1 - fence && c.PerM2 <= q3 + fence).ToList();
        if (kept.Count < Minimum)
            return null;

        var perM2 = kept.Select(c => c.PerM2).Order().ToList();
        var (p25, median, p75) = (Quantile(perM2, 0.25m), Quantile(perM2, 0.5m), Quantile(perM2, 0.75m));
        var spread = (p75 - p25) / median;
        var newest = kept.Max(c => c.Sale.SoldOn);
        // The narrowest step holding every kept sale, so a fallback to the widest step names where the sales actually are.
        var (since, radius) = steps.First(st => kept.All(c => Within(c.Distance, c.Sale.SoldOn, st)));

        var reasons = new List<DvfReason>();
        if (kept.Count < GoodCount)
            reasons.Add(new DvfReason("few_sales", Count: kept.Count));
        if (newest < today.PlusMonths(-GoodMonths))
            reasons.Add(new DvfReason("old_sales", Newest: newest));
        if (spread > GoodSpread)
            reasons.Add(new DvfReason("spread", Percent: (int)Math.Ceiling(spread * 100)));
        var confidence = reasons.Count == 0 ? DvfConfidence.Good
            : kept.Count < LowCount || newest < today.PlusMonths(-LowMonths) || spread > LowSpread ? DvfConfidence.Low
            : DvfConfidence.Medium;

        var comparables = kept
            .OrderBy(c => c.Distance).ThenByDescending(c => c.Sale.SoldOn).ThenBy(c => c.Sale.MutationId, StringComparer.Ordinal)
            .Take(MaxListed)
            .Select(c => new DvfComparable(c.Sale.SoldOn, c.Sale.SurfaceM2, c.Sale.Rooms, c.Sale.Price, Euro(c.PerM2), c.Distance))
            .ToList();

        return new DvfSuggestion(Thousand(median * subject.SurfaceM2), Thousand(p25 * subject.SurfaceM2), Thousand(p75 * subject.SurfaceM2),
            Euro(median), subject.SurfaceM2, confidence, reasons, kept.Count, chosen.Count - kept.Count, newest, radius, since, comparables);
    }

    /// <summary>
    /// Whether a suggested <paramref name="value"/> is worth proposing against the <paramref name="latest"/> valuation: none, or not
    /// positive, or more than <paramref name="threshold"/> away from it (exactly the threshold is not enough).
    /// </summary>
    public static bool Moved(decimal value, decimal? latest, decimal threshold)
        => latest is not > 0m || Math.Abs(value - latest.Value) / latest.Value > threshold;

    /// <summary>Linear interpolation between closest ranks (Excel <c>PERCENTILE.INC</c>, h = (n − 1)·p) over sorted values.</summary>
    private static decimal Quantile(List<decimal> sorted, decimal p)
    {
        var h = (sorted.Count - 1) * p;
        var lo = (int)Math.Floor(h);
        return lo + 1 < sorted.Count ? sorted[lo] + (h - lo) * (sorted[lo + 1] - sorted[lo]) : sorted[lo];
    }

    private static decimal Euro(decimal amount) => Math.Round(amount, 0, MidpointRounding.AwayFromZero);

    private static decimal Thousand(decimal amount) => Math.Round(amount / 1000, 0, MidpointRounding.AwayFromZero) * 1000;

    private static double Rad(decimal degrees) => (double)degrees * Math.PI / 180;
}
