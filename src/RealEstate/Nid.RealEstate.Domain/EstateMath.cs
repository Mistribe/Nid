using Nid.RealEstate.Contracts;
using NodaTime;

namespace Nid.RealEstate.Domain;

/// <summary><c>OtherAssets</c>: net, without this SCI. <c>PartnerBirthDate</c>: the spouse's, for the usufruct.</summary>
public sealed record EstateInput(
    LocalDate On, IReadOnlyList<CompanyPartner> Partners, CompanyFigures Figures, Guid Deceased, FamilySituation Situation, decimal OtherAssets,
    LocalDate? PartnerBirthDate);

/// <summary>What the spouse chooses; <c>Only</c> when there is no choice to make.</summary>
public enum EstateOption { Only, Usufruct, Quarter }

/// <summary>
/// <c>Full</c>, <c>Bare</c>, <c>Use</c>: the fraction of the estate received in full, in bare ownership, in usufruct. <c>Received</c> is their fiscal value.
/// <c>Taxable</c>: what is left above the allowance, past gifts counted.
/// </summary>
public sealed record EstateHeir(
    Guid Relative, decimal Full, decimal Bare, decimal Use, decimal Received, decimal Allowance, decimal GiftsCounted, decimal Taxable, decimal Duties,
    IReadOnlyList<EstateSlice> Brackets);

/// <summary>A holder of the SCI afterwards: a partner, a relative, or a relative who is a partner. Among <c>Shares</c>, <c>Bare</c> are in bare ownership; <c>UseOf</c>: others' shares they use.</summary>
public sealed record EstateSplitLine(Guid? Partner, Guid? Relative, int Shares, int Bare, int UseOf);

public sealed record EstateScenario(EstateOption Option, IReadOnlyList<EstateHeir> Heirs, IReadOnlyList<EstateSplitLine> Split, decimal Duties);

/// <summary>A <c>Reason</c> means no estimate, and no scenario. <c>PartnerAge</c> and <c>UsufructRate</c>: set when the spouse may choose the usufruct.</summary>
public sealed record EstateOutcome(
    string? Reason, decimal SharesValue, decimal Owed, decimal OtherAssets, decimal Furniture, decimal Funeral, decimal Net,
    IReadOnlyList<EstateScenario> Scenarios, IReadOnlyList<string> Warnings, int? PartnerAge = null, decimal? UsufructRate = null);

/// <summary>Succession spec, « Rules »: the only place an SCI partner's succession is computed. Pure, in euros; an estimate, never a notary's work.</summary>
public static class EstateMath
{
    private sealed record Part(FamilyRelative Relative, decimal Full = 0m, decimal Bare = 0m, decimal Use = 0m);

    public static EstateOutcome Of(EstateInput input)
    {
        var s = input.Situation;
        var spouse = s.Union == FamilyUnion.Married ? s.Relatives.FirstOrDefault(r => r.Link == FamilyLink.Partner) : null;
        if (spouse is not null && s.Regime is not (MarriageRegime.Community or MarriageRegime.Separation))
            return None("estate.contract_unsupported");

        var warnings = new List<string>();
        var year = EstateRules.For(input.On);
        var (kept, left, sharesValue, owed) = OfTheSci(input, spouse);
        if (sharesValue + owed < 0m)
        {
            (sharesValue, owed) = (0m, 0m);
            warnings.Add("negative_shares");
        }
        var furniture = Math.Max(0m, sharesValue + owed + input.OtherAssets) * year.FurnitureRate;
        var net = Math.Max(0m, sharesValue + owed + input.OtherAssets + furniture - year.Funeral);

        var children = s.Relatives.Where(r => r.Link == FamilyLink.Child).ToList();
        var free = EstateRules.Free(children.Count, spouse is not null);
        var wished = (s.Relatives.FirstOrDefault(r => r.WillPercent is not null)?.WillPercent ?? 0m) / 100m;
        var will = Math.Min(free, wished);
        if (wished > free)
            warnings.Add("will_capped");

        var options = Law(s, spouse, children, 1m - will);
        if (will < 1m && options[0].Parts.Count == 0)
            return None("estate.no_heir");
        int? age = null;
        if (options.Any(o => o.Option == EstateOption.Usufruct))
        {
            if (input.PartnerBirthDate is not { } birth)
                return None("estate.partner_birth_date_missing");
            age = Period.Between(birth, input.On, PeriodUnits.Years).Years;
        }
        decimal? usufruct = age is { } years ? EstateRules.UsufructRate(years) : null;

        var scenarios = options.Select(o =>
        {
            var parts = Merge(s, o.Parts, will);
            var heirs = parts.Select(p => Heir(p, input.On, year, net, usufruct ?? 0m)).ToList();
            return new EstateScenario(o.Option, heirs, Split(input, spouse, kept, left, parts), heirs.Sum(h => h.Duties));
        }).ToList();
        warnings.AddRange(About(input, spouse, children.Count));
        return new EstateOutcome(null, sharesValue, owed, input.OtherAssets, furniture, year.Funeral, net, scenarios, warnings, age, usufruct);
    }

    private static EstateOutcome None(string reason) => new(reason, 0m, 0m, 0m, 0m, 0m, 0m, [], []);

    /// <summary>The shares the spouse keeps, those that enter the estate and what these are worth: the couple's shares are halved, whoever holds them.</summary>
    private static (decimal Kept, decimal Left, decimal SharesValue, decimal Owed) OfTheSci(EstateInput input, FamilyRelative? spouse)
    {
        var s = input.Situation;
        var community = spouse is not null && s.Regime == MarriageRegime.Community;
        var deceased = (Partner: input.Partners.Single(p => p.Id == input.Deceased), Part: community && s.SharesOfCouple ? 0.5m : 1m);
        var other = spouse is null ? null : PartnerOf(input.Partners, spouse);
        var half = community && s.PartnerSharesOfCouple ? 0.5m : 0m;
        PartnerFigures Figures(CompanyPartner p) => input.Figures.Partners.Single(f => f.Partner == p.Id);
        decimal Estate(Func<CompanyPartner, decimal> of) => of(deceased.Partner) * deceased.Part + (other is null ? 0m : of(other) * half);
        var left = Estate(p => p.Shares);
        return (deceased.Partner.Shares + (other?.Shares ?? 0) - left, left, Estate(p => Figures(p).SharesValue), Estate(p => Figures(p).Owed));
    }

    private static CompanyPartner? PartnerOf(IReadOnlyList<CompanyPartner> partners, FamilyRelative relative)
        => partners.FirstOrDefault(p => p.Id == relative.Partner || (relative.Person is not null && p.Person == relative.Person));

    /// <summary>Spec « Who inherits »: what the law gives of the <paramref name="rest"/> a will leaves; one line per option of the spouse.</summary>
    private static List<(EstateOption Option, List<Part> Parts)> Law(FamilySituation s, FamilyRelative? spouse, List<FamilyRelative> children, decimal rest)
    {
        var parents = s.Relatives.Where(r => r.Link == FamilyLink.Parent).ToList();
        var siblings = s.Relatives.Where(r => r.Link == FamilyLink.Sibling).ToList();
        IEnumerable<Part> Equal(List<FamilyRelative> heirs, decimal part) => heirs.Select(h => new Part(h, Full: rest * part / heirs.Count));

        if (children.Count > 0 && spouse is null)
            return [(EstateOption.Only, [.. Equal(children, 1m)])];
        if (children.Count > 0)
        {
            (EstateOption, List<Part>) quarter = (EstateOption.Quarter, [new Part(spouse!, Full: rest / 4m), .. Equal(children, 3m / 4)]);
            return children.All(c => c.OfCouple)
                ? [(EstateOption.Usufruct, [new Part(spouse!, Use: rest), .. children.Select(c => new Part(c, Bare: rest / children.Count))]), quarter]
                : [quarter];
        }
        var ofParents = parents.Count / 4m;
        // Without a child, a will cannot take the spouse below their reserve (Code civil, art. 914-1); the parents have none.
        if (spouse is { WillPercent: null })
            ofParents = Math.Min(ofParents, 1m - EstateRules.SpouseReserve / rest);
        return [(EstateOption.Only, spouse is not null ? [new Part(spouse, Full: rest * (1m - ofParents)), .. Equal(parents, ofParents)]
            : siblings.Count > 0 ? [.. Equal(parents, ofParents), .. Equal(siblings, 1m - ofParents)]
            : [.. Equal(parents, 1m)])];
    }

    /// <summary>One line per heir, in the order the relatives were entered, the will's part added.</summary>
    private static List<Part> Merge(FamilySituation s, List<Part> parts, decimal will)
        => s.Relatives.Select(r =>
        {
            var law = parts.FirstOrDefault(p => p.Relative == r) ?? new Part(r);
            return law with { Full = law.Full + (r.WillPercent is not null ? will : 0m) };
        }).Where(p => p.Full + p.Bare + p.Use > 0m).ToList();

    private static EstateHeir Heir(Part part, LocalDate on, EstateYear year, decimal net, decimal usufruct)
    {
        var link = part.Relative.Link;
        var received = net * (part.Full + part.Bare * (1m - usufruct) + part.Use * usufruct);
        var gifts = part.Relative.Gifts.Where(g => !g.Exempt && g.On > on.PlusYears(-EstateRules.GiftYears) && g.On <= on).Sum(g => g.Amount);
        var allowance = year.Allowance(link);
        var before = Math.Max(0m, gifts - allowance);
        var after = Math.Max(0m, gifts + received - allowance);
        var brackets = EstateRules.Slices(year, link, before, after);
        return new EstateHeir(part.Relative.Id, part.Full, part.Bare, part.Use, Euro(received), allowance, gifts,
            link == FamilyLink.Partner ? 0m : Euro(after - before), Euro(brackets.Sum(b => b.Duties)), brackets);
    }

    private static decimal Euro(decimal amount) => Math.Round(amount, MidpointRounding.AwayFromZero);

    /// <summary>The SCI afterwards, in whole shares rounded once: the partners in their order, then the heirs who were not partners.</summary>
    private static List<EstateSplitLine> Split(EstateInput input, FamilyRelative? spouse, decimal kept, decimal left, List<Part> parts)
    {
        var spousePartner = spouse is null ? null : PartnerOf(input.Partners, spouse);
        var heirs = spouse is null || parts.Any(p => p.Relative == spouse) ? parts : [.. parts, new Part(spouse)];
        var lines = input.Partners.Where(p => p.Id != input.Deceased).Select(p =>
        {
            var heir = heirs.FirstOrDefault(h => PartnerOf(input.Partners, h.Relative) == p);
            return (Partner: (Guid?)p.Id, Heir: heir, Own: p == spousePartner ? kept : p.Shares);
        }).Concat(heirs.Where(h => PartnerOf(input.Partners, h.Relative) is null).Select(h => (Partner: (Guid?)null, Heir: (Part?)h, Own: h.Relative == spouse ? kept : 0m))).ToList();

        // Bare shares are weighed apart, so that those held bare and those used stay the same number.
        var whole = CompanyMath.Split(input.Partners.Sum(p => (decimal)p.Shares),
            [.. lines.Select(l => l.Own + left * (l.Heir?.Full ?? 0m)), .. lines.Select(l => left * (l.Heir?.Bare ?? 0m))]);
        var bare = whole.Skip(lines.Count).Select(b => (int)b).ToList();
        return lines.Select((l, i) => new EstateSplitLine(l.Partner, l.Heir?.Relative.Id, (int)whole[i] + bare[i], bare[i], l.Heir is { Use: > 0m } ? bare.Sum() : 0))
            .Where(l => l.Shares + l.UseOf > 0).ToList();
    }

    /// <summary>Spec « What the page always says when it applies ».</summary>
    private static IEnumerable<string> About(EstateInput input, FamilyRelative? spouse, int children)
    {
        var s = input.Situation;
        if (s.Relatives.Any(r => r.Gifts.Count > 0))
            yield return "gifts_unequal";
        if (s.Relatives.Any(r => r.Gifts.Any(g => g.On.Year == 2027)))
            yield return "gift_2027";
        if (spouse is not null && children == 0)
            yield return "family_return";
        if (spouse is not null && (s.GiftBetweenSpouses || s.Relatives.Any(r => r.WillPercent is not null)))
            yield return "partner_part_may_differ";
        if (spouse is not null && s.OtherAssets is null && input.Partners.Single(p => p.Id == input.Deceased).Person is not null)
            yield return "couple_assets";
        if (s.Union == FamilyUnion.Pacs && !s.Relatives.Any(r => r is { Link: FamilyLink.Partner, WillPercent: not null }))
            yield return "pacs_no_will";
    }
}
