using Nid.RealEstate.Contracts;
using NodaTime;

namespace Nid.RealEstate.Domain;

/// <summary>One bracket of a duties scale: <c>Rate</c> applies from <c>From</c> up to the next bracket.</summary>
public sealed record EstateBracket(decimal From, decimal Rate);

/// <summary>The part of a taxable amount that falls in one bracket.</summary>
public sealed record EstateSlice(decimal Rate, decimal Amount)
{
    public decimal Duties => Rate * Amount;
}

/// <summary>Succession spec, « Duties »: the figures of the successions opened from a date on.</summary>
public sealed record EstateYear(
    LocalDate From, decimal DirectAllowance, decimal SiblingAllowance, decimal NephewAllowance, decimal OtherAllowance,
    IReadOnlyList<EstateBracket> Direct, IReadOnlyList<EstateBracket> Sibling, decimal RelativeRate, decimal OtherRate,
    decimal FurnitureRate, decimal Funeral)
{
    /// <summary>What an heir receives before any duty; 0 for the spouse or PACS partner, who pays none.</summary>
    public decimal Allowance(FamilyLink link) => link switch
    {
        FamilyLink.Partner => 0m,
        FamilyLink.Child or FamilyLink.Parent => DirectAllowance,
        FamilyLink.Sibling => SiblingAllowance,
        FamilyLink.NephewNiece => NephewAllowance,
        _ => OtherAllowance,
    };
}

public static class EstateRules
{
    /// <summary>A gift counts for less than fifteen years (CGI art. 784).</summary>
    public const int GiftYears = 15;

    // Allowances: CGI art. 779 (100 000 €, 15 932 €, 7 967 €) and 788 IV (1 594 €). Scales: art. 777. Spouse and PACS partner exempt: art. 796-0 bis.
    // Furniture without an inventory: art. 764. Funeral: art. 775. As service-public.gouv.fr gives them (F14198 of 09/02/2026, F35794 of 19/08/2026).
    // Loi n° 2026-1330 (LF pour 2027) leaves arts. 777 and 779 as they are, according to the notaries' summaries.
    private static readonly EstateYear[] Years =
    [
        new(new LocalDate(2026, 1, 1), 100_000m, 15_932m, 7_967m, 1_594m,
            [new(0m, 0.05m), new(8_072m, 0.10m), new(12_109m, 0.15m), new(15_932m, 0.20m), new(552_324m, 0.30m), new(902_838m, 0.40m), new(1_805_677m, 0.45m)],
            [new(0m, 0.35m), new(24_430m, 0.45m)], RelativeRate: 0.55m, OtherRate: 0.60m, FurnitureRate: 0.05m, Funeral: 1_500m),
    ];

    public static EstateYear For(LocalDate death) => Years.LastOrDefault(y => y.From <= death) ?? Years[0];

    /// <summary>The duties on a taxable share, allowance already off.</summary>
    public static decimal Scale(EstateYear y, FamilyLink link, decimal taxable) => Slices(y, link, 0m, taxable).Sum(s => s.Duties);

    /// <summary>The same scale between two taxable amounts: past gifts have used the brackets below <paramref name="from"/>.</summary>
    public static IReadOnlyList<EstateSlice> Slices(EstateYear y, FamilyLink link, decimal from, decimal to)
    {
        IReadOnlyList<EstateBracket> brackets = link switch
        {
            FamilyLink.Partner => [],
            FamilyLink.Child or FamilyLink.Parent => y.Direct,
            FamilyLink.Sibling => y.Sibling,
            FamilyLink.NephewNiece or FamilyLink.Relative => [new(0m, y.RelativeRate)],
            _ => [new(0m, y.OtherRate)],
        };
        return brackets.Select((b, i) => new EstateSlice(b.Rate, Math.Min(to, i + 1 < brackets.Count ? brackets[i + 1].From : to) - Math.Max(from, b.From)))
            .Where(s => s.Amount > 0m).ToList();
    }

    /// <summary>The usufruct's part of the full value, by the age at the last birthday (CGI art. 669 I).</summary>
    public static decimal UsufructRate(int age) => age < 21 ? 0.9m : age >= 91 ? 0.1m : 0.8m - (age - 21) / 10 * 0.1m;

    /// <summary>What a will must leave the spouse when there is no child (Code civil, art. 914-1).</summary>
    public const decimal SpouseReserve = 1m / 4;

    /// <summary>The most a will may leave (Code civil, art. 913 and 914-1).</summary>
    public static decimal Free(int children, bool spouse) => children switch
    {
        0 => spouse ? 1m - SpouseReserve : 1m,
        1 => 1m / 2,
        2 => 1m / 3,
        _ => 1m / 4,
    };
}
