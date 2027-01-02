using Nid.Core.Contracts;
using Nid.Tax.Contracts;
using Nid.Tax.Domain;
using static Nid.Tax.Application.TaxEstimates;
using static Nid.Tax.Domain.TaxWire;

namespace Nid.Tax.Application;

/// <summary>
/// Spec §8. <c>ProfileFrom</c>: the earlier year whose profile stands in, null when the year has its own (or none). <c>Dependents</c>
/// is the household's count of dependents (the profile may say otherwise); <c>RentalProperties</c> the visible ones Pinel may name.
/// Tax assessments spec §5-§6: <c>CarriedFrom</c> what the previous year's notices lay over the profile (null: nothing), <c>Gaps</c> the
/// year's own notice against the estimate (null: no notice for these adults). <c>RentalDeficitEstimated</c>: the rental deficit last
/// year's estimate leaves for this one, a suggestion for the profile's field when no notice of last year prints one (null: none).
/// Issue #233: <c>Declaration</c> the 2042 boxes the estimate fills. #630: <c>ProfileVersion</c> the version of the year's own profile, to send
/// back with <c>PUT /tax/profile/{year}</c>; null when the year has none. <c>AppliedRates</c>: the withholding rates really applied.
/// </summary>
public sealed record TaxEstimateView(
    int Year, TaxProfileView Profile, int? ProfileFrom, TaxInputsView Inputs, TaxResultView Result, IReadOnlyList<TaxNoticeView> Notices,
    IReadOnlyList<TaxAdultView> Adults, int Dependents, IReadOnlyList<TaxPropertyView> RentalProperties,
    IReadOnlyList<TaxSalaryDetailView> SalaryDetail, IReadOnlyDictionary<Guid, string> ObservedRates,
    TaxCarryView? CarriedFrom = null, TaxGapsView? Gaps = null, string? RentalDeficitEstimated = null, TaxDeclarationView? Declaration = null,
    TaxPreviousView? Previous = null, IReadOnlyList<TaxYearView>? History = null, uint? ProfileVersion = null,
    AppliedRatesView? AppliedRates = null) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems() => Notices.Select(n => n.Item).Concat(RentalProperties.Select(p => p.Id)).Concat(SalaryDetail.Select(d => d.Item));
}

/// <summary>
/// Issue #307: a year's tax for the history curve: <c>Source</c> <c>assessment</c> (the notice's net tax, flat tax included) or <c>estimate</c>
/// (income tax plus flat tax); <c>AverageRate</c> a percent.
/// </summary>
public sealed record TaxYearView(int Year, string Source, string Tax, string? NetTaxable, string? AverageRate);

/// <summary>Issue #307: the year before, <c>Change</c> this year's tax minus <c>Tax</c> (signed), <c>ChangePct</c> to one decimal (null when <c>Tax</c> is 0).</summary>
public sealed record TaxPreviousView(int Year, string Source, string Tax, string Change, string? ChangePct);

public sealed record TaxHistoryView(IReadOnlyList<TaxYearView> Years);

/// <summary>
/// Issue #233: the 2042 boxes to fill (<c>Code</c> as the form prints it, <c>Person</c> the declarant, null for the household's; whole
/// euros) and <c>ToEnter</c>, the notices of what the estimate leaves out (unsupported income, withdrawals, another currency, a
/// person who does not declare), for the household to enter itself.
/// </summary>
public sealed record TaxDeclarationView(IReadOnlyList<Tax2042BoxView> Boxes, IReadOnlyList<TaxNoticeView> ToEnter);

public sealed record Tax2042BoxView(string Code, Guid? Person, string Amount);

/// <summary>
/// Tax-per spec §3.5: a payment of a person's salary, with the figure the estimate retained: <c>Category</c> <c>entered</c> (the net
/// taxable income), <c>gross</c> or <c>net</c>. Shown, outside every total.
/// </summary>
public sealed record TaxSalaryDetailView(Guid Person, ItemId Item, string Name, NodaTime.LocalDate On, string? Note, string Category, string Amount);

/// <summary>
/// An item the estimate left out or could not compute: <c>missing_gross</c>, <c>unsupported_income</c>, <c>withdrawal_not_estimated</c>,
/// <c>other_currency</c>, <c>not_a_declarant</c>; a property's <c>rental_charges_removed</c>, a loan's <c>rental_fee_not_counted</c>.
/// For <c>contribution_rate_differs</c> (a person's typed contribution rate strays from the one seen on their payslips) <c>Amount</c> is a
/// percent (<c>"22.85"</c>), not euros.
/// </summary>
public sealed record TaxNoticeView(string Code, ItemId Item, string Name, string Amount, int? MonthsValidated = null, int? MonthsEstimated = null);

/// <summary>
/// Rental 2044 spec §5. <c>Regime</c> <c>micro</c> or <c>real</c>; <c>Provisional</c> for the current year and after (the tenancies'
/// rents to come included); <c>ToCheck</c> the expenses « À vérifier », out of the totals.
/// </summary>
public sealed record Rental2044View(
    int Year, string Regime, bool Provisional, IReadOnlyList<Rental2044PropertyView> Properties, Rental2044TotalsView Totals,
    IReadOnlyList<Rental2044CheckView> ToCheck, IReadOnlyList<TaxNoticeView> Notices) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems()
        => Properties.Select(p => p.Id).Concat(ToCheck.Select(c => c.Property)).Concat(Notices.Select(n => n.Item));
}

/// <summary>A property's column: lines 211, 215, 221, 222, 223, 224, 227, 229, 230, 240, 250 and 263, in that order.</summary>
public sealed record Rental2044PropertyView(ItemId Id, string Name, IReadOnlyList<Rental2044LineView> Lines);

/// <summary><c>Line</c> is the form's number (<c>"211"</c>); <c>Amount</c> in whole euros.</summary>
public sealed record Rental2044LineView(string Line, string Amount);

/// <summary>
/// Spec §3: lines 420 (<c>Result</c>), 430 → 441 for a deficit, then the 2042's boxes to copy: 4BA the taxable income, 4BB the
/// deficit carried, 4BC the deficit on the global income (all <c>"0.00"</c> under the micro-foncier), 4BE the micro's gross rents.
/// </summary>
public sealed record Rental2044TotalsView(
    string Receipts, string Charges, string Interest, string Result, string InterestDeficit, string ChargesDeficit,
    string GlobalDeficit, string CarriedDeficit, string Box4BA, string Box4BB, string Box4BC, string Box4BE);

/// <summary>Spec §3: an expense « À vérifier » (<c>works</c>, <c>other</c>) of a property.</summary>
public sealed record Rental2044CheckView(ItemId Property, string Name, NodaTime.LocalDate OccurredOn, string Category, string? Note, string Amount);

public sealed record TaxAdultView(Guid Id, string DisplayName);

public sealed record TaxPropertyView(ItemId Id, string Name, int AcquiredIn);

/// <summary>
/// <c>ContributionRates</c> in percent (<c>"23.5"</c>); an adult absent from it, <c>ActualExpenses</c> or <c>PerUnusedCeilings</c> keeps the default.
/// <c>PerCeilings</c> and <c>PerCeilingsExpiring</c>: the notice's PER ceiling and the part lost on 31 December, by adult; an adult
/// absent from <c>PerCeilings</c> has an estimated ceiling. <c>ExemptIncomes</c>: the exempt income the reference income counts, by adult.
/// <c>DonationsAidLate</c>: box 7UQ; <c>RentalEnergyWorks</c>: the energy renovation works among the rental charges.
/// #234: <c>CapitalScale</c> the option for the progressive scale (2OP); <c>DeductibleCsg</c> box 6DE; <c>CapitalLossesCarried</c>
/// the securities' losses of the ten years before not yet used.
/// </summary>
public sealed record TaxProfileView(
    IReadOnlyDictionary<Guid, string> Statuses, int? Dependents, int ChildrenUnder6, string? RentalRegime, IReadOnlyList<PinelCommitment> Pinel,
    string ChildcareOutsideHome, string HomeEmployment, string Donations, string DonationsAid,
    IReadOnlyDictionary<Guid, string> ContributionRates, IReadOnlyDictionary<Guid, string> ActualExpenses,
    IReadOnlyDictionary<Guid, string> PerUnusedCeilings, string RentalDeficitCarried,
    IReadOnlyDictionary<Guid, string> PerCeilings, IReadOnlyDictionary<Guid, string> PerCeilingsExpiring, bool PerPooling,
    IReadOnlyDictionary<Guid, string> ExemptIncomes, string DonationsAidLate, string RentalEnergyWorks, string? Department,
    bool CapitalScale = false, string DeductibleCsg = "0.00",
    string AlimonyPaid = "0.00", string AlimonyAdultChildren = "0.00", int AlimonyAdultChildrenCount = 0, string CapitalLossesCarried = "0.00",
    int AlternateCustody = 0, bool Cohabiting = false, IReadOnlyList<Guid>? DisabledAdults = null, int DisabledDependents = 0, int AlternateUnder6 = 0)
{
    public static TaxProfileView Of(TaxProfile p) => new(
        p.Statuses, p.Dependents, p.ChildrenUnder6, p.RentalRegime, p.Pinel,
        Amount(p.ChildcareOutsideHome), Amount(p.HomeEmployment), Amount(p.Donations), Amount(p.DonationsAid),
        (p.ContributionRates ?? new Dictionary<Guid, decimal>()).ToDictionary(x => x.Key, x => Percent(x.Value)),
        (p.ActualExpenses ?? new Dictionary<Guid, decimal>()).ToDictionary(x => x.Key, x => Amount(x.Value)),
        (p.PerUnusedCeilings ?? new Dictionary<Guid, decimal>()).ToDictionary(x => x.Key, x => Amount(x.Value)), Amount(p.RentalDeficitCarried),
        (p.PerCeilings ?? new Dictionary<Guid, decimal>()).ToDictionary(x => x.Key, x => Amount(x.Value)),
        (p.PerCeilingsExpiring ?? new Dictionary<Guid, decimal>()).ToDictionary(x => x.Key, x => Amount(x.Value)), p.PerPooling,
        (p.ExemptIncomes ?? new Dictionary<Guid, decimal>()).ToDictionary(x => x.Key, x => Amount(x.Value)),
        Amount(p.DonationsAidLate), Amount(p.RentalEnergyWorks), p.Department, p.CapitalScale, Amount(p.DeductibleCsg),
        Amount(p.AlimonyPaid), Amount(p.AlimonyAdultChildren), p.AlimonyAdultChildrenCount, Amount(p.CapitalLossesCarried),
        p.AlternateCustody, p.Cohabiting, p.DisabledAdults ?? [], p.DisabledDependents, p.AlternateUnder6);
}

/// <summary>
/// <c>ContributionRate</c> in percent, null for the status's; <c>ActualExpenses</c> null for the 10 % allowance; <c>SalaryTaxable</c>
/// the net taxable income entered, counted as it is beside the estimate from <c>SalaryGross</c>. Tax-per spec §4: <c>PerCeiling</c> the
/// notice's ceiling, null for an estimated one; <c>PreviousYearIncome</c> last year's taxable income (the estimate's basis);
/// <c>PerExpiring</c> the part of the ceiling lost on 31 December; <c>PerEnvelopes</c> the names of the PERs the contributions come from.
/// <c>ExemptIncome</c>: the exempt income the reference income counts. <c>Pensions</c>: the pensions and alimony received, net taxable;
/// <c>RetirementPensions</c> the retirement ones among them, all of them when absent.
/// </summary>
public sealed record TaxDeclarantView(
    string Name, string SalaryGross, string Status, string OtherTaxable, string PerContributions, string PerUnusedCeiling,
    string? ContributionRate = null, string? ActualExpenses = null, string SalaryTaxable = "0.00",
    string? PerCeiling = null, string PreviousYearIncome = "0.00", string PerExpiring = "0.00", IReadOnlyList<string>? PerEnvelopes = null,
    string ExemptIncome = "0.00", string Pensions = "0.00", bool Disabled = false, bool Over65 = false,
    string? RetirementPensions = null);

/// <summary>
/// What the calculation read, as the simulation sends it back once edited (<c>DonationsAidLate</c>: box 7UQ). #234: <c>CapitalDividends</c>
/// the eligible dividends within <c>CapitalIncome</c>, <c>CapitalScale</c> the 2OP option, <c>DeductibleCsg</c> box 6DE,
/// <c>RealisedGains</c> the year's net gain on securities sold (negative: loss), <c>CapitalLossesCarried</c> the earlier losses.
/// <c>RetirementCapWaived</c>: the 2026 pensions keep the 2025 allowance.
/// </summary>
public sealed record TaxInputsView(
    int Year, IReadOnlyList<TaxDeclarantView> Declarants, int Dependents, int ChildrenUnder6,
    string RentalGross, string RentalInterest, string RentalCharges, string? RentalRegime,
    string CapitalIncome, string NonTaxableIncome, string PinelReduction,
    string ChildcareOutsideHome, string HomeEmployment, string Donations, string DonationsAid, string RentalDeficitCarried, bool PerPooling = false,
    string DonationsAidLate = "0.00", string RentalEnergyWorks = "0.00", string CapitalDividends = "0.00", bool CapitalScale = false,
    string DeductibleCsg = "0.00", string AlimonyPaid = "0.00", string AlimonyAdultChildren = "0.00", int AlimonyAdultChildrenCount = 0,
    string RealisedGains = "0.00", string CapitalLossesCarried = "0.00", int AlternateCustody = 0, bool SingleParent = false, int DisabledDependents = 0, int AlternateUnder6 = 0,
    bool RetirementCapWaived = false)
{
    /// <summary><paramref name="perEnvelopes"/>: the PERs' names by declarant, in the order of the declarants.</summary>
    public static TaxInputsView Of(TaxInputs i, IReadOnlyList<IReadOnlyList<string>>? perEnvelopes = null) => new(
        i.Year, i.Declarants.Select((d, n) => new TaxDeclarantView(d.Name, Amount(d.SalaryGross), Wire(d.Status), Amount(d.OtherTaxable), Amount(d.PerContributions), Amount(d.PerUnusedCeiling),
            d.ContributionRate is { } r ? Percent(r) : null, d.ActualExpenses is { } e ? Amount(e) : null, Amount(d.SalaryTaxable),
            d.PerCeiling is { } c ? Amount(c) : null, Amount(d.PreviousYearIncome), Amount(d.PerExpiring),
            perEnvelopes is not null && n < perEnvelopes.Count ? perEnvelopes[n] : [], Amount(d.ExemptIncome), Amount(d.Pensions), d.Disabled, d.Over65, Amount(d.RetirementPensions))).ToList(),
        i.Dependents, i.ChildrenUnder6, Amount(i.RentalGross), Amount(i.RentalInterest), Amount(i.RentalCharges),
        i.RentalRegime is { } r ? Wire(r) : null, Amount(i.CapitalIncome), Amount(i.NonTaxableIncome), Amount(i.PinelReduction),
        Amount(i.ChildcareOutsideHome), Amount(i.HomeEmployment), Amount(i.Donations), Amount(i.DonationsAid), Amount(i.RentalDeficitCarried), i.PerPooling,
        Amount(i.DonationsAidLate), Amount(i.RentalEnergyWorks), Amount(i.CapitalDividends), i.CapitalScale, Amount(i.DeductibleCsg),
        Amount(i.AlimonyPaid), Amount(i.AlimonyAdultChildren), i.AlimonyAdultChildrenCount, Amount(i.RealisedGains), Amount(i.CapitalLossesCarried),
        i.AlternateCustody, i.SingleParent, i.DisabledDependents, i.AlternateUnder6, i.RetirementCapWaived);
}

/// <summary>
/// <c>Method</c>: how the salary was counted, <c>entered</c> (net taxable income), <c>estimated</c> (from the gross), <c>mixed</c>; null
/// without salary. <c>Pensions</c> and <c>PensionAllowance</c>: the pensions and alimony received, and their 10 % allowance.
/// </summary>
public sealed record TaxDeclarantResultView(
    string Name, string NetSalary, string NetTaxableIncome, string Allowance, string Taxable, string PerDeducted, string? Method = null, Guid? Person = null,
    TaxDeclarantPerView? Per = null, string Pensions = "0.00", string PensionAllowance = "0.00");

/// <summary>
/// Tax-per spec §4.2: a declarant's PER, in euros. <c>Source</c> <c>notice</c> (the avis d'imposition's ceiling) or <c>estimated</c> (on
/// last year's income); <c>Remaining</c> is the household's under pooling. Spec §4.3: <c>Minimum</c> what to pay before 31 December
/// so that <c>Expiring</c> is not lost, <c>MinimumEstimated</c> when the year's own ceiling in it is estimated.
/// </summary>
public sealed record TaxDeclarantPerView(
    string Ceiling, string Source, string Expiring, string Contributions, string Deducted, string Excess, string Remaining, string Minimum, bool MinimumEstimated)
{
    public static TaxDeclarantPerView Of(PerDeclarant p) => new(
        Amount(p.Ceiling), p.Source == PerCeilingSource.Notice ? "notice" : "estimated", Amount(p.Expiring), Amount(p.Contributions),
        Amount(p.Deducted), Amount(p.Excess), Amount(p.Remaining), Amount(p.Minimum), p.MinimumEstimated);
}

/// <summary>Tax-per spec §4.3: the household's PER. <c>TaxSaved</c> the tax the deductions save; <c>RoomInBracket</c> the income left in the marginal bracket.</summary>
public sealed record TaxPerView(bool Pooled, string Remaining, string TaxSaved, string RoomInBracket, string RemainingTaxSaved = "0.00")
{
    public static TaxPerView Of(PerHousehold p) => new(p.Pooled, Amount(p.Remaining), Amount(p.TaxSaved), Amount(p.RoomInBracket), Amount(p.RemainingTaxSaved));
}

/// <summary>
/// #726: when a tip's saving exceeds the year's total tax, the refund the tax would turn into (the saving less the total tax); null
/// otherwise. <c>Per</c>: paying the PER room left in; <c>RentalRegime</c> and <c>CapitalOption</c>: switching when it saves.
/// </summary>
public sealed record TaxTipRefundsView(string? Per, string? RentalRegime, string? CapitalOption)
{
    public static TaxTipRefundsView? Of(TaxResult r)
    {
        string? Refund(decimal? saving) => saving is { } s && s > r.TotalTax ? Amount(s - r.TotalTax) : null;
        var view = new TaxTipRefundsView(Refund(r.Per?.RemainingTaxSaved), Refund(-r.RentalRegimeGap), Refund(-r.CapitalOptionGap));
        return view is { Per: null, RentalRegime: null, CapitalOption: null } ? null : view;
    }
}

/// <summary>One step of the walk from the income to the tax (<c>TaxStep</c>).</summary>
public sealed record TaxStepView(string Code, string Group, string Amount, string From, string To);

/// <summary>A band of the scale: <c>To</c> null for the top one; <c>Rate</c> a percent.</summary>
public sealed record TaxBandView(string From, string? To, string Rate);

/// <summary>A simulation minus the estimate of the same year, signed: what the change brings.</summary>
public sealed record TaxDifferencesView(string TotalTax, string NetAfterTaxMonthly, string Balance);

/// <summary>The household's place on the scale (<see cref="TaxBracketPosition"/>); the page compares a band's <c>Rate</c> with the marginal rate.</summary>
public sealed record TaxBracketView(IReadOnlyList<TaxBandView> Bands, string Quotient, string? NextFrom, string? ToNext, string DisplayEnd)
{
    public static TaxBracketView Of(TaxBracketPosition p) => new(
        p.Bands.Select(b => new TaxBandView(Amount(b.From), b.To is { } to ? Amount(to) : null, TaxResultView.Rate(b.Rate))).ToList(),
        Amount(p.Quotient), p.NextFrom is { } n ? Amount(n) : null, p.ToNext is { } t ? Amount(t) : null, Amount(p.DisplayEnd));
}

/// <summary>
/// Spec §4, each step's figure as a decimal string; rates in percent (<c>"30"</c>, <c>"4.27"</c>). <c>ReferenceIncome</c>: the
/// revenu fiscal de référence. <c>RentalRegimeGap</c>: the total tax under the other rental regime minus this one, null when there is no choice.
/// <c>RentalDeficitCarriedForward</c>: the rental deficit left for the next years. #234: <c>CapitalScale</c> the capital option computed
/// (2OP), <c>CapitalOptionGap</c> the total under the other one minus this one (null without capital income), <c>DividendAllowance</c>
/// the 40 %, <c>DeductibleCsgNextYear</c> next year's 6DE, <c>HighIncomeContribution</c> the CEHR (in <c>TotalTax</c>), smoothed or not.
/// <c>AlimonyDeducted</c>: the alimony paid off the global income.
/// <c>RealisedGainsTaxable</c> the 3VG after the earlier losses, <c>CapitalLossesCarriedForward</c> the losses left for the next years.
/// <c>AgeDisabilityAllowance</c>: the allowance of CGI art. 157 bis off the net global income (65 or over, or disabled).
/// </summary>
public sealed record TaxResultView(
    int Year, int RulesYear, string Parts, IReadOnlyList<TaxDeclarantResultView> Declarants,
    string RentalRegime, string RentalTaxable, string RentalDeficitCarriedUsed, string RentalDeficit, string NetTaxableIncome,
    string GrossTax, bool FamilyCapApplied, string Decote, string PinelReduction, string DonationReduction,
    string ChildcareCredit, string HomeEmploymentCredit, string NicheCapExcess,
    string IncomeTax, string CapitalFlatTax, string SocialLevies, string TotalTax,
    string MarginalRate, string? AverageRate, string NetBeforeTax, string NetAfterTax, string NetAfterTaxMonthly,
    IReadOnlyList<string> Warnings, WithholdingView Withholding, TaxPerView? Per = null, string ReferenceIncome = "0.00", string? RentalRegimeGap = null,
    string RentalDeficitCarriedForward = "0.00", bool CapitalScale = false, string? CapitalOptionGap = null, string DividendAllowance = "0.00",
    string DeductibleCsgNextYear = "0.00", string HighIncomeContribution = "0.00", bool HighIncomeSmoothed = false, string AlimonyDeducted = "0.00",
    string RealisedGainsTaxable = "0.00", string CapitalLossesCarriedForward = "0.00", string AgeDisabilityAllowance = "0.00",
    IReadOnlyList<TaxStepView>? Steps = null, TaxBracketView? Bracket = null, TaxDifferencesView? Differences = null,
    TaxTipRefundsView? TipRefunds = null)
{
    /// <summary><paramref name="persons"/>: the adults' ids in the order of the declarants (the estimate's); a simulation passes none.</summary>
    public static TaxResultView Of(TaxResult r, IReadOnlyList<Guid>? persons = null) => new(
        r.Year, r.RulesYear, r.Parts.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture),
        r.Declarants.Select((d, i) => new TaxDeclarantResultView(d.Name, Amount(d.NetSalary), Amount(d.NetTaxableIncome), Amount(d.Allowance), Amount(d.Taxable), Amount(d.PerDeducted), WireMethod(d.Method), persons is not null && i < persons.Count ? persons[i] : null,
            d.Per is { } per ? TaxDeclarantPerView.Of(per) : null, Amount(d.Pensions), Amount(d.PensionAllowance))).ToList(),
        Wire(r.RentalRegime), Amount(r.RentalTaxable), Amount(r.RentalDeficitCarriedUsed), Amount(r.RentalDeficit), Amount(r.NetTaxableIncome),
        Amount(r.GrossTax), r.FamilyCapApplied, Amount(r.Decote), Amount(r.PinelReduction), Amount(r.DonationReduction),
        Amount(r.ChildcareCredit), Amount(r.HomeEmploymentCredit), Amount(r.NicheCapExcess),
        Amount(r.IncomeTax), Amount(r.CapitalFlatTax), Amount(r.SocialLevies), Amount(r.TotalTax),
        Rate(r.MarginalRate), r.AverageRate is { } a ? Rate(a) : null, Amount(r.NetBeforeTax), Amount(r.NetAfterTax), Amount(r.NetAfterTaxMonthly),
        r.Warnings, WithholdingView.Of(r.Withholding), r.Per is { } household ? TaxPerView.Of(household) : null, Amount(r.ReferenceIncome),
        r.RentalRegimeGap is { } gap ? Amount(gap) : null, Amount(r.RentalDeficitCarriedForward),
        r.CapitalScale, r.CapitalOptionGap is { } option ? Amount(option) : null, Amount(r.DividendAllowance), Amount(r.DeductibleCsgNextYear),
        Amount(r.HighIncomeContribution), r.HighIncomeSmoothed, Amount(r.AlimonyDeducted), Amount(r.RealisedGainsTaxable), Amount(r.CapitalLossesCarriedForward), Amount(r.AgeDisabilityAllowance),
        (r.Steps ?? []).Select(s => new TaxStepView(s.Code, s.Group, Amount(s.Amount), Amount(s.From), Amount(s.To))).ToList(),
        r.Bracket is { } b ? TaxBracketView.Of(b) : null, TipRefunds: TaxTipRefundsView.Of(r));

    private static string? WireMethod(SalaryMethod method) => method switch
    {
        SalaryMethod.Entered => "entered",
        SalaryMethod.Estimated => "estimated",
        SalaryMethod.Mixed => "mixed",
        _ => null,
    };

    internal static string Rate(decimal rate) => (rate * 100).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// <c>Pensions</c>: the pensions to declare beside the salaries, both withheld at the rate. <c>Rate</c>: the person's recorded rate in
/// force, the one <c>Monthly</c> is at; null when the household recorded none (the household rate applies).
/// </summary>
public sealed record DeclarantWithholdingView(string Name, string Salaries, string Monthly, string Pensions = "0.00", string? Rate = null);

/// <summary>A change of rate (<see cref="WithholdingRateChange"/>): the rates in percent, to the tenth.</summary>
public sealed record WithholdingRateChangeView(int FromMonth, string Origin, IReadOnlyDictionary<Guid, string> Rates, string? RentalMonthly);

/// <summary>
/// The year's recorded rates in month order, to send back whole with <c>PUT /tax/withholding/{year}</c> and their <c>Version</c> (null:
/// none yet). <c>RenewalDue</c>: in December, the year's last rate is a modulation, which stops on the 31st.
/// </summary>
public sealed record AppliedRatesView(IReadOnlyList<WithholdingRateChangeView> Changes, uint? Version, bool RenewalDue)
{
    public static AppliedRatesView Of(StoredWithholding? stored, int year, NodaTime.LocalDate today)
    {
        var changes = stored?.Changes ?? [];
        return new AppliedRatesView(
            changes.Select(c => new WithholdingRateChangeView(c.FromMonth, c.Origin,
                c.Rates.ToDictionary(r => r.Key, r => WithholdingView.TenthRate(r.Value)), c.RentalMonthly is { } rental ? Amount(rental) : null)).ToList(),
            stored?.Version, today.Year == year && today.Month == 12 && changes.Count > 0 && changes[^1].Origin == WithholdingOrigins.Modulation);
    }
}

/// <summary>Spec §4bis. <c>Rate</c> in percent, to the tenth (<c>"4.5"</c>).</summary>
public sealed record WithholdingView(
    string Rate, string TaxBase, string Income, IReadOnlyList<DeclarantWithholdingView> Declarants,
    string RentalDeclared, string RentalMonthly, string Annual, string LeftOut, string Balance, WithholdingCutView? Cut = null)
{
    public static WithholdingView Of(Withholding w) => new(
        TenthRate(w.Rate), Amount(w.TaxBase), Amount(w.Income), DeclarantViews(w.Declarants),
        Amount(w.RentalDeclared), Amount(w.RentalMonthly), Amount(w.Annual), Amount(w.LeftOut), Amount(w.Balance),
        w.Cut is { } c ? new WithholdingCutView(TenthRate(c.Rate), DeclarantViews(c.Declarants), Amount(c.RentalMonthly), Amount(c.Annual), Amount(c.Less), Amount(c.Balance), c.Months) : null);

    internal static string TenthRate(decimal rate) => rate.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    private static List<DeclarantWithholdingView> DeclarantViews(IReadOnlyList<DeclarantWithholding> declarants)
        => declarants.Select(d => new DeclarantWithholdingView(d.Name, Amount(d.Salaries), Amount(d.Monthly), Amount(d.Pensions), d.Rate is { } rate ? TenthRate(rate) : null)).ToList();
}

/// <summary>
/// Spec §4bis, the « baisse sans risque ». <c>Declarants[i].Salaries</c>: the salaries to enter; <c>Less</c> and <c>Balance</c> over the
/// <c>Months</c> of the year the new rate still applies to (#717).
/// </summary>
public sealed record WithholdingCutView(
    string Rate, IReadOnlyList<DeclarantWithholdingView> Declarants, string RentalMonthly, string Annual, string Less, string Balance, int Months = 12);

/// <summary>Tax assessments spec §5: what the notices of <c>Year</c> handed to the estimate, in euros; only the figures they print. <c>RentalDeficitCarried</c> is a suggestion for the profile's field, not laid over the estimate.</summary>
public sealed record TaxCarryView(
    int Year, IReadOnlyDictionary<Guid, string> PerCeilings, IReadOnlyDictionary<Guid, string> PerCeilingsExpiring,
    IReadOnlyDictionary<Guid, string> PerUnusedCeilings, string? RentalDeficitCarried)
{
    public static TaxCarryView Of(TaxCarryOver c) => new(
        c.Year - 1, c.PerCeilings.ToDictionary(x => x.Key, x => Amount(x.Value)), c.PerCeilingsExpiring.ToDictionary(x => x.Key, x => Amount(x.Value)),
        c.PerUnusedCeilings.ToDictionary(x => x.Key, x => Amount(x.Value)), c.RentalDeficitCarried is { } d ? Amount(d) : null);
}

/// <summary>Tax assessments spec §6: one compared figure, <c>Gap</c> the notice minus Nid; <c>Nid</c> and <c>Gap</c> null for a line Nid does not compute.</summary>
public sealed record TaxGapLineView(string Code, string Notice, string? Nid, string? Gap);

public sealed record TaxDeclarantGapView(Guid Person, string Notice, string Nid, string Gap);

/// <summary>Tax assessments spec §6: the notice <c>Assessment</c> against the estimate of its year, computed by the server.</summary>
public sealed record TaxGapsView(Guid Assessment, IReadOnlyList<TaxGapLineView> Lines, IReadOnlyList<TaxDeclarantGapView> Declarants)
{
    public static TaxGapsView Of(Guid assessment, TaxGapsResult g) => new(
        assessment,
        g.Lines.Select(l => new TaxGapLineView(l.Code, Amount(l.Notice), l.Nid is { } n ? Amount(n) : null, l.Gap is { } d ? Amount(d) : null)).ToList(),
        g.Declarants.Select(d => new TaxDeclarantGapView(d.Person, Amount(d.Notice), Amount(d.Nid), Amount(d.Gap))).ToList());
}

/// <summary>Issue #410: a line of « Ce qui a changé » (<see cref="TaxChangeLine"/>), amounts in euros; <c>shares</c> counts shares.</summary>
public sealed record TaxChangeLineView(string Code, Guid? Person, string Before, string Now, string Effect, bool FromNotice);

/// <summary>
/// Issue #410: <c>Year</c> against <c>Year − 1</c> (<see cref="TaxChangesResult"/>); no line and no <c>TaxBefore</c> when last year has
/// neither an estimate nor a notice.
/// </summary>
public sealed record TaxChangesView(
    int Year, string? TaxBefore, bool TaxBeforeFromNotice, string? TaxNow, string? Remainder, IReadOnlyList<TaxChangeLineView> Lines)
{
    public static TaxChangesView Of(int year, TaxChangesResult? r) => r is null
        ? new TaxChangesView(year, null, false, null, null, [])
        : new TaxChangesView(year, r.TaxBefore is { } b ? Amount(b) : null, r.TaxBeforeFromNotice, Amount(r.TaxNow),
            r.Remainder is { } rest ? Amount(rest) : null,
            r.Lines.Select(l => new TaxChangeLineView(l.Code, l.Person, Amount(l.Before), Amount(l.Now), Amount(l.Effect), l.FromNotice)).ToList());
}
