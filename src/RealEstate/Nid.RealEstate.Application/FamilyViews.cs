using System.Globalization;
using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using static Nid.RealEstate.Domain.LoanReading;

namespace Nid.RealEstate.Application;

public sealed record FamilyGiftView(LocalDate On, string Amount, bool Exempt);

/// <summary><c>PersonId</c>: a person of the household; otherwise <c>Name</c>, an outside partner's when <c>PartnerId</c> is set.</summary>
public sealed record FamilyRelativeView(
    string Link, Guid? PersonId, Guid? PartnerId, string? Name, LocalDate? BirthDate, bool OfCouple, IReadOnlyList<FamilyGiftView> Gifts, string? WillPercent);

/// <summary>
/// <c>Set</c> false: nothing is recorded, the rest is a blank to fill in. <c>OtherAssets</c>: the typed amount; <c>KnownAssets</c>: what Nid knows of a
/// household partner, as this reader sees it. <c>Version</c>: the SCI's.
/// </summary>
public sealed record FamilyView(
    bool Set, bool CanEdit, uint Version, string Union, string? Regime, bool SharesOfCouple, bool PartnerSharesOfCouple, bool GiftBetweenSpouses,
    IReadOnlyList<FamilyRelativeView> Relatives, string? OtherAssets, string? KnownAssets);

/// <summary><c>OtherAssetsTyped</c>: the household's own amount rather than what Nid knows.</summary>
public sealed record SuccessionEstateView(string SharesValue, string Owed, string OtherAssets, bool OtherAssetsTyped, string Furniture, string Funeral, string Net);

/// <summary>One of the person's other items; <c>Amount</c> null when Nid has no value for it.</summary>
public sealed record SuccessionAssetView(ItemId Id, string Module, string Name, string? Amount);

/// <summary>The part of the taxable amount in one bracket.</summary>
public sealed record SuccessionBracketView(string RatePercent, string Amount, string Duties);

/// <summary><c>Full</c>, <c>Bare</c>, <c>Use</c>: what they receive in full, in bare ownership, in usufruct, as « 1/2 » or « 33.33% »; null for none.</summary>
public sealed record SuccessionHeirView(
    string Link, Guid? PersonId, string? Name, string? Full, string? Bare, string? Use, string Received, string Allowance, string GiftsCounted, string Taxable,
    string Duties, IReadOnlyList<SuccessionBracketView> Brackets);

/// <summary>A holder of the SCI afterwards: <c>Bare</c> of its <c>Shares</c> in bare ownership, and the use of <c>UseOf</c> held by others.</summary>
public sealed record SuccessionSplitView(Guid? PersonId, string? Name, int Shares, int Bare, int UseOf);

/// <summary><c>Option</c>: <c>only</c>, or the spouse's choice, <c>usufruct</c> or <c>quarter</c>.</summary>
public sealed record SuccessionScenarioView(string Option, IReadOnlyList<SuccessionHeirView> Heirs, IReadOnlyList<SuccessionSplitView> Split, string Duties);

/// <summary>
/// An estimate in euros, never a notary's work. <c>Reason</c>: why there is none (<c>estate.…</c>); then the rest is empty. <c>Assets</c>: what
/// <c>Estate.OtherAssets</c> adds up, empty for a typed amount; <c>LifeInsurance</c>: out of the estate, null without any.
/// </summary>
public sealed record SuccessionView(
    ItemId Id, string? Reason, SuccessionEstateView? Estate, IReadOnlyList<SuccessionAssetView> Assets, string? LifeInsurance, int? PartnerAge,
    string? UsufructPercent, IReadOnlyList<SuccessionScenarioView> Scenarios, IReadOnlyList<string> Warnings) : IExposesItems
{
    public static SuccessionView Without(ItemId id, string reason) => new(id, reason, null, [], null, null, null, [], []);

    public IEnumerable<ItemId> ExposedItems() => [Id, .. Assets.Select(a => a.Id)];
}

internal static class FamilyViews
{
    /// <summary>What enters the estate of the items known: life insurance has its own rules, an item without a value counts for nothing.</summary>
    public static decimal Counted(IReadOnlyList<PersonHolding> holdings) => holdings.Where(h => !h.LifeInsurance).Sum(h => h.Amount ?? 0m);

    public static FamilyView Family(StoredCompany company, FamilySituation? s, bool canEdit, decimal? known)
        => new(s is not null, canEdit, company.Version, LoanWire.Of(s?.Union ?? FamilyUnion.None), s?.Regime is { } regime ? LoanWire.Of(regime) : null,
            s?.SharesOfCouple ?? false, s?.PartnerSharesOfCouple ?? false, s?.GiftBetweenSpouses ?? false,
            (s?.Relatives ?? []).Select(r => new FamilyRelativeView(LoanWire.Of(r.Link), r.Person?.Value, r.Partner, NameOf(company, r), r.BirthDate, r.OfCouple,
                r.Gifts.Select(g => new FamilyGiftView(g.On, Amount(g.Amount), g.Exempt)).ToList(), r.WillPercent is { } p ? Number(p) : null)).ToList(),
            Amount(s?.OtherAssets), Amount(known));

    public static SuccessionView Succession(
        StoredCompany company, CompanyFigures figures, FamilySituation situation, EstateOutcome outcome, IReadOnlyList<PersonHolding> held)
    {
        if (outcome.Reason is { } reason)
            return SuccessionView.Without(company.ItemId, reason);
        var relatives = situation.Relatives.ToDictionary(r => r.Id);
        var partners = company.Partners.ToDictionary(p => p.Id);
        IReadOnlyList<PersonHolding> counted = situation.OtherAssets is null ? held.Where(h => !h.LifeInsurance).ToList() : [];
        var insured = held.Where(h => h.LifeInsurance).ToList();
        return new SuccessionView(company.ItemId, null,
            new SuccessionEstateView(Amount(outcome.SharesValue), Amount(outcome.Owed), Amount(outcome.OtherAssets), situation.OtherAssets is not null,
                Amount(outcome.Furniture), Amount(outcome.Funeral), Amount(outcome.Net)),
            counted.Select(h => new SuccessionAssetView(h.Item, h.Module, h.Name, Amount(h.Amount))).ToList(),
            insured.Count == 0 ? null : Amount(insured.Sum(h => h.Amount ?? 0m)),
            outcome.PartnerAge, outcome.UsufructRate is { } rate ? Number(rate * 100m) : null,
            outcome.Scenarios.Select(s => new SuccessionScenarioView(LoanWire.Of(s.Option),
                s.Heirs.Select(h => new SuccessionHeirView(LoanWire.Of(relatives[h.Relative].Link), relatives[h.Relative].Person?.Value, NameOf(company, relatives[h.Relative]),
                    Fraction(h.Full), Fraction(h.Bare), Fraction(h.Use), Amount(h.Received), Amount(h.Allowance), Amount(h.GiftsCounted), Amount(h.Taxable), Amount(h.Duties),
                    h.Brackets.Select(b => new SuccessionBracketView(Number(b.Rate * 100m), Amount(b.Amount), Amount(b.Duties))).ToList())).ToList(),
                s.Split.Select(l => l.Partner is { } p
                    ? new SuccessionSplitView(partners[p].Person?.Value, partners[p].Name, l.Shares, l.Bare, l.UseOf)
                    : new SuccessionSplitView(relatives[l.Relative!.Value].Person?.Value, relatives[l.Relative!.Value].Name, l.Shares, l.Bare, l.UseOf)).ToList(),
                Amount(s.Duties))).ToList(),
            [
                .. outcome.Warnings,
                .. counted.Any(h => h is { Retirement: true, Amount: not (null or 0m) }) ? ["per_in_estate"] : Array.Empty<string>(),
                .. counted.Any(h => h.Amount is null) ? ["value_missing"] : Array.Empty<string>(),
                .. figures.Stale ? ["valuation_stale"] : Array.Empty<string>(),
            ]);
    }

    private static string? NameOf(StoredCompany company, FamilyRelative r) => r.Name ?? company.Partners.FirstOrDefault(p => p.Id == r.Partner)?.Name;

    /// <summary>« 3/8 », « 1 »; a percentage when no small fraction says it exactly.</summary>
    internal static string? Fraction(decimal part)
    {
        if (part == 0m)
            return null;
        for (var n = 1; n <= 24; n++)
            if (Math.Abs(part * n - Math.Round(part * n)) < 0.000_000_001m)
                return n == 1 ? "1" : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(part * n):0}/{n}");
        return Number(Math.Round(part * 100m, 2)) + "%";
    }

    internal static string Number(decimal x) => x.ToString("0.##", CultureInfo.InvariantCulture);
}
