using Nid.Core.Contracts;
using NodaTime;
using UnambitiousFx.Functional;

namespace Nid.Tax.Contracts;

/// <summary>
/// Tax estimate spec §6: one figure a module holds for a revenue year, in euros. <c>Person</c> is set when the figure is a
/// person's (a salary, a PER contribution: one line per owner, at their share); <c>On</c> and <c>Surface</c> describe a
/// rental property (its purchase date, its surface). Rental 2044 spec §4: <c>On</c>, <c>Category</c> and <c>Note</c> describe a flow
/// « À vérifier » (<see cref="TaxLineCodes.RentalToCheck"/>).
/// </summary>
public sealed record TaxLine(
    string Code, ItemId Item, string Name, PersonId? Person, decimal Amount, LocalDate? On = null, decimal? Surface = null,
    string? Category = null, string? Note = null);

/// <summary>Tax estimate spec §6: the codes of <see cref="TaxLine"/>.</summary>
public static class TaxLineCodes
{
    public const string SalaryGross = "salary_gross";
    /// <summary>A phase without its gross: the net paid stands in, with a warning.</summary>
    public const string SalaryNet = "salary_net";
    public const string SalaryOneOff = "salary_one_off";
    /// <summary>Tax-per spec §3.3: a payment's net taxable income (« net imposable »), entered on the phase or the one-off.</summary>
    public const string SalaryTaxable = "salary_taxable";
    /// <summary>One line per payment (<c>On</c>, <c>Note</c>, <c>Category</c>: <see cref="DetailEntered"/>, <see cref="DetailGross"/> or <see cref="DetailNet"/>): shown, never summed.</summary>
    public const string SalaryDetail = "salary_detail";
    public const string DetailEntered = "entered";
    public const string DetailGross = "gross";
    public const string DetailNet = "net";
    /// <summary>The gross and the net taxable of the phase payments that hold both: the observed rate between them, never summed into the estimate.</summary>
    public const string SalaryRateGross = "salary_rate_gross";
    public const string SalaryRateTaxable = "salary_rate_taxable";
    public const string OtherTaxable = "other_taxable";
    public const string NonTaxable = "non_taxable";
    /// <summary>A retirement pension, net taxable (the net paid where the phase has no taxable amount), under the pensions' allowance.</summary>
    public const string Pension = "pension";
    /// <summary>Alimony received, counted as <see cref="Pension"/> but outside the retirement pensions' own cap.</summary>
    public const string AlimonyReceived = "alimony_received";
    /// <summary>An income the estimate does not compute (self-employment, other): shown, never counted.</summary>
    public const string Unsupported = "unsupported";
    /// <summary>Rental 2044 spec §3: a property's amount on a line of the form; <c>Item</c> is the property, a loan's interest included.</summary>
    public const string Rental211 = "rental_211";
    public const string Rental221 = "rental_221";
    public const string Rental222 = "rental_222";
    public const string Rental223 = "rental_223";
    public const string Rental224 = "rental_224";
    public const string Rental227 = "rental_227";
    public const string Rental229 = "rental_229";
    public const string Rental250 = "rental_250";
    /// <summary>Rental 2044 spec §3: one expense « À vérifier » (<c>works</c>, <c>other</c>), out of the totals.</summary>
    public const string RentalToCheck = "rental_to_check";
    /// <summary>Rental 2044 spec §4: a property's charges taken out of rents recorded with them.</summary>
    public const string RentalChargesRemoved = "rental_charges_removed";
    /// <summary>Rental 2044 spec §3: a loan's early-repayment penalties and other fees of the year, not counted on line 250.</summary>
    public const string RentalFeeNotCounted = "rental_fee_not_counted";
    /// <summary>A rental property: its cost price, purchase date and surface (the 20 € per property, Pinel's base).</summary>
    public const string RentalProperty = "rental_property";
    public const string CapitalIncome = "capital_income";
    /// <summary>#234: a brokerage account's dividends, eligible to the 40 % allowance under the scale; counted in the capital income too.</summary>
    public const string CapitalDividends = "capital_dividends";
    /// <summary>#234: a savings account that is no regulated livret: its taxable interest of the year, counted with the capital income.</summary>
    public const string SavingsInterest = "savings_interest";
    /// <summary>#234: a taxable savings account whose interest cannot be told from its deposits (a bank balance, no payment recorded): amount 0.</summary>
    public const string SavingsInterestUnknown = "savings_interest_unknown";
    /// <summary>#234: a brokerage account's net gain (negative: loss) on the securities sold in the year (3VG / 3VH).</summary>
    public const string RealisedGain = "realised_gain";
    /// <summary>#234: a brokerage account's sales of the year without units or cost per unit: their amount, the gain left out.</summary>
    public const string RealisedGainUnknown = "realised_gain_unknown";
    /// <summary>Childcare spec decision 21: a validated childminder statement's tax base (net pay + upkeep + contributions left to the household + exemption on the extra hours − CMG), without a person.</summary>
    public const string ChildcareOutsideHome = "childcare_outside_home";
    /// <summary>#14: a month of the current year left to validate, at the mean tax base of the validated months, without a person.</summary>
    public const string ChildcareProjected = "childcare_projected";
    /// <summary>#94: a recorded month of a nanny at home, its net cost (paid − CMG), without a person: the home-employment credit's base.</summary>
    public const string HomeEmploymentTracked = "home_employment_tracked";
    /// <summary>#94: a month left of the current year after a nanny's latest recorded one, at the mean net cost of the recorded months.</summary>
    public const string HomeEmploymentProjected = "home_employment_projected";
    public const string PerContribution = "per_contribution";
    /// <summary>Tax-per spec §4.5: a PER open in the year with a value and neither a payment nor an opening in it (amount 0, one line per owner).</summary>
    public const string PerNoContribution = "per_no_contribution";
    /// <summary>A withdrawal from a PEA, a life insurance or a PER: its tax is not estimated.</summary>
    public const string Withdrawal = "withdrawal";
    /// <summary>An item outside the euro: left out.</summary>
    public const string OtherCurrency = "other_currency";

    /// <summary>One line per owner at their share, or one line without a person when the item has no owner.</summary>
    public static IEnumerable<TaxLine> Split(string code, ItemAccess item, decimal amount)
        => item.Owners.Count == 0
            ? [new TaxLine(code, item.Id, item.DisplayName, null, amount)]
            : item.Owners.Select(o => new TaxLine(code, item.Id, item.DisplayName, o.PersonId, amount * o.ShareBp / 10_000m));

    /// <summary>1 January to 31 December of the revenue year.</summary>
    public static DateRange Year(int year)
        => DateRange.Create(new LocalDate(year, 1, 1), new LocalDate(year + 1, 1, 1)).TryGetValue(out var r) ? r : throw new InvalidOperationException();

    /// <summary>Rental 2044 spec §2: the <c>Category</c> of an <see cref="OtherCurrency"/> line left out of the 2044 (a rental property, its loan).</summary>
    public const string Rental2044 = "rental_2044";

    /// <summary>
    /// The year's lines are in euros only: another currency gives one <see cref="OtherCurrency"/> line, of <paramref name="category"/>
    /// (<see cref="Rental2044"/> for RealEstate's items).
    /// </summary>
    public static bool InEuros(ItemAccess item, ICollection<TaxLine> lines, string? category = null)
    {
        if (item.Currency?.Trim() is null or "EUR")
            return true;
        lines.Add(new TaxLine(OtherCurrency, item.Id, item.DisplayName, null, 0m, Category: category));
        return false;
    }
}

/// <summary>
/// Tax estimate spec §6: a module's figures for revenue year <c>year</c>, over the items the reader sees in the scope. <c>today</c>
/// may shape the reading year's lines (what is recorded so far, then projected), never an earlier year's: those are the same on any
/// later day, as the estimate reads the year before once per request (issue #438).
/// </summary>
public interface ITaxContribution
{
    Task<Result<IReadOnlyList<TaxLine>>> TaxLinesAsync(PersonId reader, VisibilityScope scope, int year, LocalDate today, CancellationToken ct);
}

/// <summary>Sale tax spec §6: what a module supplies about the items the reader sees in the scope, to estimate the tax if each were sold today.</summary>
public interface ISaleContribution
{
    Task<Result<SaleAssets>> SaleAssetsAsync(PersonId reader, VisibilityScope scope, LocalDate today, CancellationToken ct);
}

/// <summary>A module's visible active properties and envelopes, open or closed; one module fills one list.</summary>
public sealed record SaleAssets(IReadOnlyList<PropertyForSale> Properties, IReadOnlyList<EnvelopeForSale> Envelopes);

/// <summary>
/// A property: <c>Type</c> on the wire (<c>primary_residence</c>…); <c>ActualFees</c> the notary, agency and other acquisition costs;
/// <c>ActualWorks</c> the <c>works</c> expenses dated on or before today; <c>Value</c> its latest valuation, null without one or when
/// its facts cannot be read.
/// </summary>
public sealed record PropertyForSale(
    ItemId Item, string Name, string? Currency, IReadOnlyList<Owner> Owners, string Type, LocalDate PurchasedOn, decimal PurchasePrice,
    decimal ActualFees, decimal ActualWorks, decimal? Value, LocalDate? ValueOn, bool Stale);

/// <summary>
/// An envelope's payment or withdrawal: <c>Kind</c> is <c>opening</c>, <c>contribution</c> or <c>withdrawal</c>. A transfer leg carries
/// its <c>TransferRef</c> (the legs' shared reference) and <c>CounterpartKind</c>, the other leg's envelope kind when the reader sees it.
/// </summary>
public sealed record SaleFlow(LocalDate On, string Kind, decimal Amount, string? TransferRef, string? CounterpartKind);

public sealed record SaleValue(LocalDate On, decimal Value);

/// <summary>A holding of the latest snapshot: its value (estimated when the envelope's value is), units and cost per unit (PRU).</summary>
public sealed record SaleLine(decimal Value, decimal? Units, decimal? CostPerUnit);

/// <summary>
/// An envelope: <c>Kind</c> on the wire; <c>Value</c> its value today (the estimate when newer than the latest valuation), null
/// without one or when its facts cannot be read; <c>Lines</c> the latest snapshot on or before today, dated <c>LinesOn</c>, null
/// without one. A closed one (<c>ClosedOn</c>) comes for its flows and values only, without value or lines: never sold, replayed as a
/// transfer's source.
/// </summary>
public sealed record EnvelopeForSale(
    ItemId Item, string Name, string? Currency, IReadOnlyList<Owner> Owners, string Kind, LocalDate? OpenedOn, decimal? PremiumsBefore2017,
    decimal? Value, LocalDate? ValueOn, bool Stale, bool Estimated, IReadOnlyList<SaleFlow> Flows, IReadOnlyList<SaleValue> Values,
    IReadOnlyList<SaleLine>? Lines, LocalDate? LinesOn, bool LinesComplete, LocalDate? ClosedOn);

/// <summary>Tax estimate spec §5: a rental property under Pinel.</summary>
public sealed record PinelCommitment(Guid Property, int InitialYears, int TotalYears, int? StartYear, bool Plus);

/// <summary>
/// Tax estimate spec §7: the household's declarations for a revenue year. <c>Statuses</c> maps an adult to
/// <c>non_executive</c>, <c>executive</c> or <c>public</c>; <c>Dependents</c> null counts the household's dependents;
/// <c>RentalRegime</c> is <c>micro</c>, <c>real</c> or null (micro when allowed). <c>ContributionRates</c> (fractions) and
/// <c>ActualExpenses</c> map an adult to the payslip's rate and to frais réels; absent, the status's rate and the 10 % allowance.
/// <c>PerUnusedCeilings</c> maps an adult to the unused PER ceilings of the three previous years (the avis d'imposition's);
/// <c>RentalDeficitCarried</c> is the household's earlier rental deficits not yet imputed. Tax-per spec §4.1: <c>PerCeilings</c> maps an
/// adult to the PER ceiling of the avis d'imposition (already total, the unused ceilings included), <c>PerCeilingsExpiring</c> to the
/// part of it lost on 31 December; <c>PerPooling</c>: the spouses pool their ceilings. <c>ExemptIncomes</c> maps an adult to the
/// exempt income the reference income counts (overtime, the value-sharing bonus). <c>DonationsAid</c> is box 7UD, <c>DonationsAidLate</c>
/// 7UQ (the aid donations of 2025 made from 14 October); <c>RentalEnergyWorks</c> the energy renovation works among the rental charges.
/// Issue #409: <c>Department</c>, the household's department code (<see cref="TaxCalendar.IsDepartment"/>), dates the filing deadline.
/// Issue #320: <c>AlternateUnder6</c>, how many of the <c>ChildrenUnder6</c> live in alternate custody (half the childcare cap each).
/// </summary>
public sealed record TaxProfile(
    IReadOnlyDictionary<Guid, string> Statuses, int? Dependents, int ChildrenUnder6, string? RentalRegime,
    IReadOnlyList<PinelCommitment> Pinel, decimal ChildcareOutsideHome, decimal HomeEmployment, decimal Donations, decimal DonationsAid,
    IReadOnlyDictionary<Guid, decimal>? ContributionRates = null, IReadOnlyDictionary<Guid, decimal>? ActualExpenses = null,
    IReadOnlyDictionary<Guid, decimal>? PerUnusedCeilings = null, decimal RentalDeficitCarried = 0m,
    IReadOnlyDictionary<Guid, decimal>? PerCeilings = null, IReadOnlyDictionary<Guid, decimal>? PerCeilingsExpiring = null, bool PerPooling = false,
    IReadOnlyDictionary<Guid, decimal>? ExemptIncomes = null, decimal DonationsAidLate = 0m, decimal RentalEnergyWorks = 0m, string? Department = null,
    bool CapitalScale = false, decimal DeductibleCsg = 0m,
    decimal AlimonyPaid = 0m, decimal AlimonyAdultChildren = 0m, int AlimonyAdultChildrenCount = 0, decimal CapitalLossesCarried = 0m,
    int AlternateCustody = 0, bool Cohabiting = false, IReadOnlyList<Guid>? DisabledAdults = null, int DisabledDependents = 0, int AlternateUnder6 = 0)
{
    public static readonly TaxProfile Empty = new(new Dictionary<Guid, string>(), null, 0, null, [], 0m, 0m, 0m, 0m);
}

/// <summary>
/// A withholding rate really applied from the first pay of <c>FromMonth</c> (1 to 12) of its year until the next change: <c>Rates</c>
/// maps an adult to their rate in percent (one left out keeps the rate they had), <c>RentalMonthly</c> is the income tax part of the
/// monthly rental instalment (null: computed). <c>Origin</c> is one of <see cref="WithholdingOrigins"/>.
/// </summary>
public sealed record WithholdingRateChange(int FromMonth, string Origin, IReadOnlyDictionary<Guid, decimal> Rates, decimal? RentalMonthly = null);

public static class WithholdingOrigins
{
    /// <summary>The rate the tax office computed: January's, or the one a declaration changes in September.</summary>
    public const string Administration = "administration";
    /// <summary>A rate the household asked for; it stops on 31 December.</summary>
    public const string Modulation = "modulation";
}

/// <summary>Property return spec §5: the household estimate's marginal rate (null without one), the rental social rate, the property's Pinel.</summary>
public sealed record RentalTaxOutlook(decimal? MarginalRate, decimal RentalSocialRate, PinelOutlook? Pinel);

/// <summary>Property return spec §5: the tax rules a property's return reads, kept in the tax module.</summary>
public interface IRentalTaxOutlook
{
    /// <summary>The estimate of <paramref name="d"/>'s year; Pinel's base from the cost price and surface the module gives.</summary>
    Task<Result<RentalTaxOutlook>> OutlookAsync(ItemId property, decimal costPrice, decimal? surfaceM2, LocalDate purchasedOn, LocalDate d, CancellationToken ct);

    /// <summary>Spec §4.3: income tax, social tax and surtax on a sale at <paramref name="netSalePrice"/> (resale fees taken off) on <paramref name="on"/>.</summary>
    decimal CapitalGainsTax(PropertyForSale property, decimal netSalePrice, LocalDate on);
}

/// <summary>
/// Income #408: a declarant's withholding against the year's household estimate, rates in percent. <c>Rate</c> is the person's
/// recorded rate in force, else the household's computed one (individualised rates are not computed), <c>RealRate</c> the income tax over the same income, <c>MonthlyGap</c> what the rate
/// withholds each month on the declarant's salaries beyond the real rate (negative: short).
/// </summary>
public sealed record DeclarantWithholdingRates(PersonId Person, string Name, decimal Rate, decimal RealRate, decimal MonthlyGap);

public interface ITaxWithholdingRates
{
    /// <summary>
    /// The household estimate of <paramref name="today"/>'s year, per declarant with salaries; empty when the household keeps no tax
    /// profile (the tax module unused) or the year cannot be estimated.
    /// </summary>
    Task<IReadOnlyList<DeclarantWithholdingRates>> RatesAsync(LocalDate today, CancellationToken ct);
}
