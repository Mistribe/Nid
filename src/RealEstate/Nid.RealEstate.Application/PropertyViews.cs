using System.Globalization;
using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using static Nid.RealEstate.Domain.LoanReading;

namespace Nid.RealEstate.Application;

/// <summary>A row of <c>GET /properties</c> (spec 3C1 §4): the value today and the net value, both null without an estimate.</summary>
public sealed record PropertySummary(
    ItemId Id, string Name, string Type, string Currency, string Visibility, string? Value, LocalDate? ValueOn, bool Stale,
    string? NetValue, string? GrossYield, string? VacancyRate, bool CanWrite, IReadOnlyList<ItemOwnerView> Owners)
{
    /// <summary>The first day it no longer counts; its figures are then the day before's, and no total adds them.</summary>
    public LocalDate? ArchivedOn { get; init; }
}

/// <summary>
/// #799: the listed properties of the same owners and shares. <paramref name="Value"/> and <paramref name="NetValue"/> add up theirs in
/// the household's currency, converted today; null when a rate is missing or none has one.
/// </summary>
public sealed record PropertyGroupView(IReadOnlyList<ItemOwnerView> Owners, IReadOnlyList<Guid> Items, PropertyMoneyView? Value, PropertyMoneyView? NetValue);

public sealed record PropertyMoneyView(string Amount, string Currency);

/// <param name="Groups">The rows by owners and shares, in the rows' order.</param>
public sealed record PropertyList(IReadOnlyList<PropertySummary> Items, IReadOnlyList<PropertyGroupView> Groups) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems() => Items.Select(i => i.Id);
}

public sealed record PropertyOwnerView(Guid PersonId, int ShareBp);

/// <summary>An estimate, under an envelope's member names (precision 1).</summary>
public sealed record PropertyValuationView(Guid Id, LocalDate AsOf, string Amount, string? Note, Guid? DocumentId = null);

public sealed record PropertyFlowView(Guid Id, LocalDate OccurredOn, string Kind, string Amount, string? Category, string? Note, Guid? DocumentId = null);

/// <summary>A planned cost's period, <c>{ count, unit }</c> as the body sends it (<c>month</c> or <c>year</c>).</summary>
public sealed record PropertyEveryView(int Count, string Unit);

/// <summary>A planned cost (spec 3C2 §3): its monthly equivalent, and its next due date on or after today (null once ended).</summary>
public sealed record PropertyRecurringCostView(
    Guid Id, uint Version, string Category, string Amount, PropertyEveryView Every, LocalDate StartsOn, LocalDate? EndsOn, string? Note,
    string MonthlyEquivalent, LocalDate? NextDueOn);
/// <summary>
/// A tenancy (spec 3C2 §3); <c>Current</c>: it covers today. <c>Revision</c>: the last link of a chain's (rental spec §3.3), null on
/// a link a revision continues — the chain's rent history is its links, by <c>RevisedFrom</c>.
/// </summary>
public sealed record PropertyTenancyView(
    Guid Id, uint Version, string Label, LocalDate StartsOn, LocalDate? EndsOn, string RentMonthly, string ChargesMonthly, string? Deposit,
    string? Note, bool Current, bool Indexed, int? IrlReferenceQuarter, Guid? RevisedFrom, TenancyRevisionView? Revision,
    string? TenantNames, string? LandlordName, string? LandlordAddress, string? RentsTrackedFrom);

/// <summary>A linked loan the reader can read: its balance today, and in the property's currency (null when the rate is missing).</summary>
public sealed record PropertyLoanView(ItemId Id, string Name, string Currency, string Balance, string? BalanceConverted);

public sealed record PropertyCostLineView(string Code, string Amount);

public sealed record PropertyWarningView(string Code, ItemId? LoanId);

/// <summary><c>NetValueTurn</c> (issue #406): null unless the net value is negative today.</summary>
public sealed record PropertyFiguresView(
    string? Value, LocalDate? ValueOn, bool Stale, string CostPrice, string? LatentGain, string LinkedBalance, string? NetValue,
    string RealCost, IReadOnlyList<PropertyCostLineView> RealCostLines, string NetCostOfRents,
    LocalDate? RentedSince, string ExpectedRent, string RentReceived, string Arrears, int? VacantDays, string? VacancyRate,
    string? GrossYield, string? NetYieldBeforeTax, NetValueTurn? NetValueTurn);

/// <summary>
/// Spec 3C1 §4: shaped like an envelope's detail. <c>ReceiptMonths</c> (<c>yyyy-mm</c>, newest first, 36 at most) are the months a rent
/// receipt is given for (rental receipts spec §4).
/// </summary>
public sealed record PropertyDetail(
    ItemId Id, string Name, string Type, string Currency, string Visibility, IReadOnlyList<PropertyOwnerView> Owners,
    LocalDate PurchaseDate, string PurchasePrice, string NotaryFees, string AgencyFees, string OtherAcquisitionCosts, string? SurfaceM2,
    string? LocationLabel, string ValuationCadence, int? StaleAfterDays, LocalDate? RentalStartsOn, string? Note, string? EnergyClass, string? PostalAddress, IReadOnlyList<string> ReceiptMonths,
    uint Version, PropertyFiguresView Figures, IReadOnlyList<PropertyWarningView> Warnings, IReadOnlyList<PropertyValuationView> Valuations,
    IReadOnlyList<PropertyFlowView> Flows, IReadOnlyList<PropertyRecurringCostView> RecurringCosts, IReadOnlyList<PropertyTenancyView> Tenancies,
    IReadOnlyList<PropertyLoanView> Loans, bool CanWrite, string ShareLevel, bool CanChangeOwners) : IExposesItems, IExposesDocuments
{
    /// <summary>The first day it no longer counts; its figures are then the day before's, and <c>CanWrite</c> is false.</summary>
    public LocalDate? ArchivedOn { get; init; }

    /// <summary>The reader may archive, unarchive and delete it, whether archived or not.</summary>
    public bool CanArchive { get; init; }

    /// <summary>The property and its readable linked loans; every warning's loan is one of them.</summary>
    public IEnumerable<ItemId> ExposedItems() => [Id, .. Loans.Select(l => l.Id)];

    public IEnumerable<Guid> ExposedDocuments() => Valuations.Select(v => v.DocumentId).Concat(Flows.Select(f => f.DocumentId)).OfType<Guid>();

    public object WithReadableDocuments(IReadOnlySet<Guid> readable) => this with
    {
        Valuations = Valuations.Select(v => v with { DocumentId = readable.Keep(v.DocumentId) }).ToList(),
        Flows = Flows.Select(f => f with { DocumentId = readable.Keep(f.DocumentId) }).ToList(),
    };
}

/// <summary>Pure builders of the views; every amount written once, two decimals, invariant (precision 7).</summary>
internal static class PropertyViews
{
    public static PropertySummary Summary(ItemAccess item, StoredProperty property, PropertyFigures f, bool canWrite, LocalDate? archivedOn = null)
        => new(property.ItemId, item.DisplayName, LoanWire.Of(property.Details.Type), LoanReading.CurrencyOf(item).Code,
            LoanViews.Wire(item.Visibility), Amount(f.Value), f.ValueOn, f.Stale, Amount(f.NetValue), Fraction(f.Rental.GrossYield),
            Fraction(f.Rental.VacancyRate), canWrite && archivedOn is null, item.OwnerViews())
        { ArchivedOn = archivedOn };

    public static PropertyDetail Detail(
        ItemAccess item, StoredProperty property, PropertyRead read, bool canWrite, bool canChangeOwners, LocalDate today, IReadOnlyList<IrlValue> irl,
        InflationSeries inflation, LocalDate? archivedOn = null)
    {
        var revisions = RentRevisions.Of(property, irl, today).ToDictionary(c => c.Last.Id, c => RentRevisions.View(c, inflation));
        var d = property.Details;
        var f = read.Figures;
        return new PropertyDetail(property.ItemId, item.DisplayName, LoanWire.Of(d.Type), LoanReading.CurrencyOf(item).Code,
            LoanViews.Wire(item.Visibility), item.Owners.Select(o => new PropertyOwnerView(o.PersonId.Value, o.ShareBp)).ToList(),
            d.PurchaseDate, Amount(d.PurchasePrice), Amount(d.NotaryFees), Amount(d.AgencyFees), Amount(d.OtherAcquisitionCosts),
            Amount(d.SurfaceM2), d.LocationLabel, LoanWire.Of(d.Cadence), d.StaleAfterDays, d.RentalStartsOn, d.Note, d.EnergyClass, d.PostalAddress,
            ReceiptMonths.Of(property.Tenancies, read.Flows, today).Select(ReceiptMonths.Wire).ToList(), property.Version,
            new PropertyFiguresView(Amount(f.Value), f.ValueOn, f.Stale, Amount(f.CostPrice), Amount(f.LatentGain), Amount(f.LinkedBalance),
                Amount(f.NetValue), Amount(f.RealCost), f.RealCostLines.Select(l => new PropertyCostLineView(l.Code, Amount(l.Amount))).ToList(),
                Amount(f.NetCostOfRents), f.Rental.RentedSince, Amount(f.Rental.ExpectedRent), Amount(f.Rental.RentReceived),
                Amount(f.Rental.Arrears), f.Rental.VacantDays, Fraction(f.Rental.VacancyRate), Fraction(f.Rental.GrossYield),
                Fraction(f.Rental.NetYieldBeforeTax),
                // The loans the figures count: a loan without a rate is left out of the balance (fx_missing).
                NetValueTurns.Of(d, read.Values, read.Sources.Where(s => s.Rate is not null).Select(s => new TurnLoan(s.Terms, s.Schedule, s.Rate!.Value)).ToList(), today)),
            f.Warnings.Select(w => new PropertyWarningView(w.Code, w.LoanId)).ToList(),
            read.Values.OrderBy(v => v.AsOf).Select(v => new PropertyValuationView(v.Id, v.AsOf, Amount(v.Value.Amount), v.Note, v.DocumentId)).ToList(),
            read.Flows.Select(x => new PropertyFlowView(x.Id, x.OccurredOn, LoanWire.Of(x.Kind), Amount(x.Amount.Amount), x.Category, x.Note, x.DocumentId)).ToList(),
            property.Costs.Select(c => new PropertyRecurringCostView(c.Id, c.Version, c.Cost.Category, Amount(c.Cost.Amount),
                new PropertyEveryView(c.Cost.Every.Count, LoanWire.Of(c.Cost.Every.Unit)), c.Cost.StartsOn, c.Cost.EndsOn, c.Cost.Note,
                Amount(PropertyMath.MonthlyEquivalent(c.Cost)), archivedOn is null ? PropertyMath.NextDueOn(c.Cost, today) : null)).ToList(),
            property.Tenancies.Select(t => new PropertyTenancyView(t.Id, t.Version, t.Tenancy.Label, t.Tenancy.StartsOn, t.Tenancy.EndsOn,
                Amount(t.Tenancy.RentMonthly), Amount(t.Tenancy.ChargesMonthly), Amount(t.Tenancy.Deposit), t.Tenancy.Note,
                PropertyMath.Covers(t.Tenancy, today), t.Tenancy.Indexed, t.Tenancy.IrlReferenceQuarter, t.RevisedFrom,
                revisions.GetValueOrDefault(t.Id), t.Tenancy.TenantNames, t.Tenancy.LandlordName, t.Tenancy.LandlordAddress,
                t.Tenancy.RentsTrackedFrom is { } m ? $"{m.Year:0000}-{m.Month:00}" : null)).ToList(),
            read.Loans.Zip(f.Loans, (l, b) => new PropertyLoanView(l.Id, l.DisplayName, LoanReading.CurrencyOf(l).Code, Amount(b.Balance), Amount(b.Converted))).ToList(),
            canWrite && archivedOn is null, item.Visibility == Visibility.Shared && item.ShareLevel == ShareLevel.Edit ? "edit" : "view",
            canChangeOwners && archivedOn is null)
        { ArchivedOn = archivedOn, CanArchive = canWrite };
    }

    /// <summary>Spec 3C2 §4: a rate on the wire, a fraction with four decimals, invariant (<c>"0.0384"</c>), rounded once here.</summary>
    private static string? Fraction(decimal? x) => x?.ToString("0.0000", CultureInfo.InvariantCulture);
}
