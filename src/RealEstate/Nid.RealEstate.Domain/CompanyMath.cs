using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using NodaTime;

namespace Nid.RealEstate.Domain;

/// <summary>SCI spec, « Value »: the only place an SCI's figures are computed. Pure, exact decimals, in euros.</summary>
public static class CompanyMath
{
    private const int FullShareBp = 10_000;

    /// <summary>The figures at <paramref name="d"/>, from the latest statement on or before it; null before the first.</summary>
    public static CompanyFigures? At(IReadOnlyList<CompanyPartner> partners, IReadOnlyList<CompanyStatement> statements, LocalDate d)
        => statements.Where(s => s.AsOf <= d).MaxBy(s => s.AsOf) is { } latest ? Of(partners, latest, d) : null;

    public static CompanyFigures Of(IReadOnlyList<CompanyPartner> partners, CompanyStatement statement, LocalDate d)
    {
        var owedTotal = statement.Owed.Values.Sum();
        var value = statement.HouseValue - statement.LoanBalance - owedTotal;
        // In cents, on the absolute value: a negative value splits as its opposite.
        var cents = Split(Math.Abs(value) * 100m, partners.Select(p => (decimal)p.Shares).ToList());
        var figures = partners.Select((p, i) =>
        {
            var shares = Math.Sign(value) * cents[i] / 100m;
            var owed = statement.Owed.GetValueOrDefault(p.Id);
            return new PartnerFigures(p.Id, p.Person, shares, owed, shares + owed);
        }).ToList();
        return new CompanyFigures(statement.AsOf, Period.DaysBetween(statement.AsOf, d) > PropertyMath.YearlyStaleDays,
            statement.HouseValue, statement.LoanBalance, owedTotal, value, figures, figures.Where(p => p.Person is not null).Sum(p => p.Total));
    }

    /// <summary>The Core owners of the SCI: its household partners, 1 basis point at least each. For access and owner chips, never for an amount.</summary>
    public static IReadOnlyList<OwnerShare> OwnerShares(IReadOnlyList<CompanyPartner> partners)
    {
        var members = partners.Where(p => p.Person is not null).ToList();
        if (members.Count == 0)
            return [];
        var points = Split(FullShareBp, members.Select(p => (decimal)p.Shares).ToList()).Select(p => (int)p).ToList();
        for (var i = 0; i < points.Count; i++)
            if (points[i] == 0)
            {
                points[points.IndexOf(points.Max())]--;
                points[i] = 1;
            }
        return members.Select((p, i) => new OwnerShare(p.Person!.Value, points[i])).ToList();
    }

    /// <summary>A whole number split by weight, largest remainder first (the first of the list on a tie): the parts always add up to it.</summary>
    internal static decimal[] Split(decimal whole, IReadOnlyList<decimal> weights)
    {
        var total = weights.Sum();
        var parts = weights.Select(w => decimal.Floor(whole * w / total)).ToArray();
        var left = (int)(whole - parts.Sum());
        // Rounded, so that two thirds of different sizes tie in spite of their last decimal.
        foreach (var i in Enumerable.Range(0, parts.Length).OrderByDescending(i => Math.Round(whole * weights[i] / total - parts[i], 9)).Take(left))
            parts[i]++;
        return parts;
    }
}
