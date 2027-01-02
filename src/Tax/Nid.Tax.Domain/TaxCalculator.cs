using NodaTime;

namespace Nid.Tax.Domain;

public enum EmploymentStatus { NonExecutive, Executive, Public }

public enum RentalRegime { Micro, Real }

/// <summary>
/// A declarant's year, in euros: the gross salary, other taxable income already net (unemployment), PER contributions.
/// <c>ContributionRate</c> (a fraction) replaces the status's flat rate when the payslip's is known; <c>ActualExpenses</c>, when
/// given, replace the 10 % allowance (frais réels). <c>PerUnusedCeiling</c>: the unused PER ceilings of the three previous years,
/// added to an estimated ceiling only. <c>SalaryTaxable</c>: the net taxable income (« net imposable ») entered on the payslips,
/// counted as it is beside the estimate from <c>SalaryGross</c>. Spec §4.2: <c>PerCeiling</c> is the avis d'imposition's PER
/// ceiling, already total; null, the ceiling is estimated on <c>PreviousYearIncome</c> (last year's taxable income). <c>PerExpiring</c>:
/// the part of the ceiling lost on 31 December. <c>ExemptIncome</c>: the exempt income the reference income counts (overtime, the
/// value-sharing bonus), outside the tax itself. <c>Pensions</c>: the net taxable pensions and alimony received (box 1AS, 1AO), under
/// the pensions' own 10 % allowance. <c>Disabled</c>: the declarant holds a disability card (box P or F), half a share more.
/// <c>Over65</c>: the declarant is 65 or older on 31 December of the revenue year; with <c>Disabled</c>, it opens the allowance of
/// CGI art. 157 bis. <c>RetirementPensions</c>: the retirement pensions among <c>Pensions</c>, whose allowance has its own cap from the
/// 2026 revenues.
/// </summary>
public sealed record TaxDeclarant(
    string Name, decimal SalaryGross, EmploymentStatus Status, decimal OtherTaxable, decimal PerContributions,
    decimal? ContributionRate = null, decimal? ActualExpenses = null, decimal PerUnusedCeiling = 0m, decimal SalaryTaxable = 0m,
    decimal? PerCeiling = null, decimal PreviousYearIncome = 0m, decimal PerExpiring = 0m, decimal ExemptIncome = 0m, Guid? Person = null,
    decimal Pensions = 0m, bool Disabled = false, bool Over65 = false, decimal RetirementPensions = 0m)
{
    public decimal EffectiveContributionRate => ContributionRate ?? TaxRules.ContributionRate(Status);
}

/// <summary>
/// Tax estimate spec §4: everything the calculation reads, in euros for the revenue year. <c>RentalRegime</c> null: micro when the
/// rents allow it. <c>RentalCharges</c> already holds the 20 € per property. <c>PinelReduction</c> is the year's (<see cref="Pinel"/>).
/// <c>RentalDeficitCarried</c>: the earlier years' rental deficits not yet imputed, which only offset the year's rental income.
/// <c>PerPooling</c>: the spouses pool their PER ceilings (spec §4.3), a joint declaration only. <c>DonationsAid</c> is box 7UD,
/// <c>DonationsAidLate</c> 7UQ: the aid donations of 2025 made from 14 October. <c>RentalEnergyWorks</c>: the energy renovation works
/// among the rental charges, which raise the deficit's cap. <c>CapitalIncome</c> is every interest and dividend, gross;
/// <c>CapitalDividends</c> the part of it that is dividends eligible to the 40 % allowance. <c>CapitalScale</c>: the household opts for
/// the progressive scale (box 2OP) instead of the flat tax. <c>DeductibleCsg</c>: box 6DE, the CSG deductible on last year's capital
/// income taxed at the scale. <c>ReferenceIncomesBefore</c>: the reference incomes of the two years before (N−1, N−2) from their
/// notices, which the high-income contribution's smoothing reads; null when one is not known.
/// <c>AlimonyPaid</c>: the alimony deducted whole (an ex-spouse, a minor child living elsewhere, box 6GP); <c>AlimonyAdultChildren</c>
/// what is paid to <c>AlimonyAdultChildrenCount</c> adult children outside the household (6GI, 6GJ), deducted within the cap of each.
/// <c>RealisedGains</c>: the net gain (or loss, negative) on the securities sold in the year (3VG / 3VH); <c>CapitalLossesCarried</c>
/// the net losses of the ten years before not yet used, which only offset those gains.
/// <c>AlternateCustody</c>: how many of the <c>Dependents</c> live in alternate custody (box H), counted as quarter shares.
/// <c>SingleParent</c>: a single declarant living alone with the dependents (box T), half a share more (a quarter with only
/// alternate custody). <c>DisabledDependents</c>: how many of the <c>Dependents</c> hold a disability card (box G, or I in
/// alternate custody), half a share more each (a quarter in alternate custody). <c>AlternateUnder6</c>: how many of the
/// <c>ChildrenUnder6</c> live in alternate custody, each with half the childcare cap. <c>RetirementCapWaived</c>: the 2026 pensions keep
/// the allowance of 2025 (loi n° 2026-1330 art. 7 II), for a household with a retirement pension and next to no tax in 2025.
/// </summary>
public sealed record TaxInputs(
    int Year, IReadOnlyList<TaxDeclarant> Declarants, int Dependents, int ChildrenUnder6,
    decimal RentalGross, decimal RentalInterest, decimal RentalCharges, RentalRegime? RentalRegime,
    decimal CapitalIncome, decimal NonTaxableIncome, decimal PinelReduction,
    decimal ChildcareOutsideHome, decimal HomeEmployment, decimal Donations, decimal DonationsAid, decimal RentalDeficitCarried = 0m,
    bool PerPooling = false, decimal DonationsAidLate = 0m, decimal RentalEnergyWorks = 0m,
    decimal CapitalDividends = 0m, bool CapitalScale = false, decimal DeductibleCsg = 0m, (decimal N1, decimal N2)? ReferenceIncomesBefore = null,
    decimal AlimonyPaid = 0m, decimal AlimonyAdultChildren = 0m, int AlimonyAdultChildrenCount = 0,
    decimal RealisedGains = 0m, decimal CapitalLossesCarried = 0m, int AlternateCustody = 0, bool SingleParent = false, int DisabledDependents = 0, int AlternateUnder6 = 0,
    bool RetirementCapWaived = false);

/// <summary>Where a declarant's salary comes from: none, the entered net taxable income, the gross estimated, or both.</summary>
public enum SalaryMethod { None, Entered, Estimated, Mixed }

/// <summary>Where a declarant's PER ceiling comes from (spec §4.2): the avis d'imposition, or estimated on last year's income.</summary>
public enum PerCeilingSource { Notice, Estimated }

/// <summary>
/// Spec §4.3, a declarant's PER: <c>Deducted</c> includes the part the spouse's free ceiling covers under pooling, <c>Excess</c> is
/// what stays undeducted, <c>Remaining</c> the declarant's own ceiling still free; pooled, the household's free ceiling (the same
/// figure on each declarant and in <see cref="PerHousehold.Remaining"/>). <c>Minimum</c>: what is still to pay before 31 December so
/// that <c>Expiring</c> is not lost, the year's own ceiling being used first; <c>MinimumEstimated</c> when that year's ceiling is
/// estimated on last year's income (a notice ceiling entered without the unused ceilings it holds).
/// </summary>
public sealed record PerDeclarant(
    decimal Ceiling, PerCeilingSource Source, decimal Expiring, decimal Contributions, decimal Deducted, decimal Excess, decimal Remaining,
    decimal Minimum = 0m, bool MinimumEstimated = false);

/// <summary>
/// <c>PerDeducted</c> is <c>Per.Deducted</c>, deducted from this declarant's income. <c>ExemptNet</c>: the exempt income after the
/// allowance, which the next year's PER ceiling counts with <c>Taxable</c>. <c>Taxable</c> holds the pensions after <c>PensionAllowance</c>.
/// </summary>
public sealed record DeclarantResult(
    string Name, decimal NetSalary, decimal NetTaxableIncome, decimal Allowance, decimal Taxable, decimal PerDeducted,
    SalaryMethod Method = SalaryMethod.None, PerDeclarant? Per = null, decimal ExemptNet = 0m, Guid? Person = null,
    decimal Pensions = 0m, decimal PensionAllowance = 0m);

/// <summary>
/// Spec §4.3, the household's PER: <c>Remaining</c> the free ceiling left, <c>TaxSaved</c> the income tax without any PER deduction
/// minus the actual one, <c>RoomInBracket</c> what can still be deducted at the marginal rate (0 in the 0 % bracket).
/// </summary>
public sealed record PerHousehold(bool Pooled, decimal Remaining, decimal TaxSaved, decimal RoomInBracket, decimal RemainingTaxSaved = 0m);

/// <summary>
/// Spec §4, each step's figure. <c>IncomeTax</c> is negative for a refund; <c>AverageRate</c> null without taxable income.
/// <c>RentalTaxable</c> is after <c>RentalDeficitCarriedUsed</c>, the part of the earlier deficits the year's rents absorb.
/// <c>Per</c> is always set by <see cref="TaxCalculator.Compute"/> (nullable only for the record's default). <c>ReferenceIncome</c>:
/// the revenu fiscal de référence (art. 1417 IV CGI), the net taxable income plus the PER deduction, the flat-taxed capital income
/// and the exempt income after the 10 % allowance, to the euro below. <c>RentalRegimeGap</c>: the total tax under the other rental
/// regime minus this one (negative: the other costs less); null without rents, or when the micro-foncier is shut (rents over its
/// ceiling, a Pinel property). <c>RentalDeficitCarriedForward</c>: the rental deficit left for the next years, the earlier ones the year's
/// rents did not absorb plus the year's own beyond what the global income takes (2044 line 441 and the interest's).
/// #234: <c>CapitalScale</c> the option the year is computed under (2OP), <c>CapitalOptionGap</c> the total tax under the other option
/// minus this one (negative: the other costs less), null without capital income. <c>DividendAllowance</c>: the 40 % on the dividends,
/// under the scale only. <c>DeductibleCsgNextYear</c>: the CSG the year's capital income under the scale makes deductible next year (6DE).
/// <c>HighIncomeContribution</c>: the CEHR on the reference income, in <c>TotalTax</c>; <c>HighIncomeSmoothed</c> when its quotient applied.
/// <c>AlimonyDeducted</c>: the alimony paid taken off the global income, the adult children's within their cap.
/// <c>RealisedGainsTaxable</c>: the year's net gain after the earlier losses, taxed with the capital income; <c>CapitalLossesCarriedForward</c>
/// the losses left for the next years. <c>AgeDisabilityAllowance</c>: CGI art. 157 bis, taken off the net global income for each
/// declarant aged 65 or over, or disabled, when that income is low. <c>Steps</c>: the walk from the income to the tax (<see cref="TaxSteps"/>). <c>Bracket</c>: the household's place on the scale.
/// </summary>
public sealed record TaxResult(
    int Year, int RulesYear, decimal Parts, IReadOnlyList<DeclarantResult> Declarants,
    RentalRegime RentalRegime, decimal RentalTaxable, decimal RentalDeficitCarriedUsed, decimal RentalDeficit, decimal NetTaxableIncome,
    decimal GrossTax, bool FamilyCapApplied, decimal Decote, decimal PinelReduction, decimal DonationReduction,
    decimal ChildcareCredit, decimal HomeEmploymentCredit, decimal NicheCapExcess,
    decimal IncomeTax, decimal CapitalFlatTax, decimal SocialLevies, decimal TotalTax,
    decimal MarginalRate, decimal? AverageRate, decimal NetBeforeTax, decimal NetAfterTax, decimal NetAfterTaxMonthly,
    IReadOnlyList<string> Warnings, Withholding Withholding, PerHousehold? Per = null, decimal ReferenceIncome = 0m, decimal? RentalRegimeGap = null,
    decimal RentalDeficitCarriedForward = 0m, bool CapitalScale = false, decimal? CapitalOptionGap = null, decimal DividendAllowance = 0m,
    decimal DeductibleCsgNextYear = 0m, decimal HighIncomeContribution = 0m, bool HighIncomeSmoothed = false, decimal AlimonyDeducted = 0m,
    decimal RealisedGainsTaxable = 0m, decimal CapitalLossesCarriedForward = 0m, decimal AgeDisabilityAllowance = 0m,
    IReadOnlyList<TaxStep>? Steps = null, TaxBracketPosition? Bracket = null)
{
    /// <summary>#717, #759: the safe cut as asked on <paramref name="today"/>, over the months of the year it still reaches.</summary>
    public TaxResult CutFrom(LocalDate today) => this with
    {
        Withholding = Withholding with
        {
            Cut = Withholding.Months is { } months ? AppliedWithholding.Cut(Withholding, months, today, Year) : Withholding.Cut?.AppliedFrom(today, Year),
        },
    };
}

/// <summary>
/// Spec §4bis: the withholding rate the year's income gives, and what « Actualiser suite à une hausse ou une baisse de vos revenus »
/// asks per declarant. <c>Rate</c> in percent, to the tenth; <c>Balance</c> is the income tax minus what the rate withholds
/// (negative: paid back the year after, the reductions and credits the rate leaves out). <c>Months</c>: what each month withholds
/// once the household recorded the rates really applied (<see cref="AppliedWithholding"/>), null at the computed rate all year.
/// </summary>
public sealed record Withholding(
    decimal Rate, decimal TaxBase, decimal Income, IReadOnlyList<DeclarantWithholding> Declarants,
    decimal RentalDeclared, decimal RentalMonthly, decimal Annual, decimal LeftOut, decimal Balance, WithholdingCut? Cut = null,
    IReadOnlyList<decimal>? Months = null);

/// <summary>
/// A declarant's salaries and pensions to declare (net taxable, before the 10 % allowances) and the monthly amount withheld on both
/// at the household rate, or at <c>Rate</c>, the person's recorded rate in force (percent).
/// </summary>
public sealed record DeclarantWithholding(string Name, decimal Salaries, decimal Monthly, Guid? Person = null, decimal Pensions = 0m, decimal? Rate = null);

/// <summary>
/// Spec §4bis, the « baisse sans risque »: the salaries to enter (<c>Declarants[i].Salaries</c>) for the rate <c>Rate</c>, and the
/// monthly amounts that rate withholds on the real salaries. <c>Less</c>: withheld less over the <c>Months</c> of the year the rate
/// still applies to; <c>Balance</c>: what is left at the declaration (negative: paid back).
/// </summary>
public sealed record WithholdingCut(
    decimal Rate, IReadOnlyList<DeclarantWithholding> Declarants, decimal RentalMonthly, decimal Annual, decimal Less, decimal Balance,
    int Months = 12)
{
    /// <summary>
    /// #717: a rate asked for on <paramref name="today"/> applies from the month after next (the administration takes one to three
    /// months): <c>Less</c> and <c>Balance</c> keep only the months of <paramref name="year"/> left by then; the rest is next year's.
    /// </summary>
    public WithholdingCut AppliedFrom(LocalDate today, int year)
    {
        var months = MonthsLeft(today, year);
        var less = Math.Round(Less * months / 12, 2, MidpointRounding.AwayFromZero);
        return this with { Less = less, Balance = Balance - Less + less, Months = months };
    }

    internal static int MonthsLeft(LocalDate today, int year)
    {
        var first = new LocalDate(today.Year, today.Month, 1).PlusMonths(2);
        return first.Year < year ? 12 : first.Year > year ? 0 : 13 - first.Month;
    }
}

public static class TaxWarnings
{
    public const string RulesCarriedForward = "rules_carried_forward";
    /// <summary>The year's scale is the finance bill's, not yet the law's.</summary>
    public const string RulesProvisional = "rules_provisional";
    public const string MicroOverCeiling = "micro_over_ceiling";
    public const string PinelRequiresReal = "pinel_requires_real";
    /// <summary>The profile's contribution rate is far from the one the phases holding both gross and net taxable show.</summary>
    public const string ContributionRateDiffers = "contribution_rate_differs";
    /// <summary>Spec §4.4: a declarant's PER contributions exceed the ceiling, once per declarant concerned.</summary>
    public const string PerOverCeiling = "per_over_ceiling";
    /// <summary>Spec §4.4: a declarant with PER contributions has no notice ceiling, so it is estimated.</summary>
    public const string PerCeilingEstimated = "per_ceiling_estimated";
}

/// <summary>Tax estimate spec §4: a joint declaration (or a single one), pure and in exact decimals.</summary>
public static class TaxCalculator
{
    public static TaxResult Compute(TaxInputs inputs)
    {
        var result = Compute(inputs, withTaxSaved: true);
        return result with { Withholding = result.Withholding with { Cut = SafeCut(inputs, result) } };
    }

    /// <summary>
    /// Spec §4bis: the lowest entered salaries (same ratio between the declarants, PER and rents unchanged) whose rate, one tenth
    /// lower for the DGFiP's rounding, still withholds at least 90 % of the real figures' (art. 1729 G CGI), and no less than the
    /// income tax. Null when that cut is under 5 % (art. 204 J refuses it), or when the balance is no refund.
    /// </summary>
    private static WithholdingCut? SafeCut(TaxInputs inputs, TaxResult result)
    {
        var w = result.Withholding;
        if (w.Balance >= 0m || w.Income == 0m)
            return null;
        var floor = Math.Max(0.9m * w.Rate + 0.1m, result.IncomeTax / w.Income * 100);
        var minRate = Math.Ceiling(floor * 10) / 10;
        if (minRate > 0.95m * w.Rate)
            return null;

        var salaries = w.Declarants.Select(d => d.Salaries).ToList();
        var pensions = w.Declarants.Select(d => d.Pensions).ToList();
        decimal[] Entered(decimal f) => [.. salaries.Select(s => Math.Ceiling(f * s))];
        // The pensions are cut by the same factor as the salaries.
        decimal[] Pensions(decimal f) => [.. pensions.Select(p => Math.Ceiling(f * p))];
        decimal RateOf(decimal f) => Compute(inputs with
        {
            Declarants = [.. inputs.Declarants.Select((d, i) => d with
            {
                SalaryGross = 0m, SalaryTaxable = Entered(f)[i], OtherTaxable = 0m, ContributionRate = null, Pensions = Pensions(f)[i],
                RetirementPensions = d.Pensions > 0m ? Pensions(f)[i] * d.RetirementPensions / d.Pensions : 0m,
            })],
        }, withTaxSaved: false).Withholding.Rate;

        // The rate is rounded, so no closed form: the smallest factor whose rate reaches minRate (the factor 1 does).
        var (low, high) = (0m, 1m);
        for (var i = 0; i < 40; i++)
        {
            var mid = (low + high) / 2;
            if (RateOf(mid) >= minRate) high = mid; else low = mid;
        }
        var (final, finalPensions) = (Entered(high), Pensions(high));
        var rate = RateOf(high);
        // A rounding step may jump over minRate and land within 5 % of the real rate.
        if (rate > 0.95m * w.Rate)
            return null;
        var annual = Euros(rate / 100 * w.Income);
        return new WithholdingCut(
            rate, w.Declarants.Select((d, i) => new DeclarantWithholding(d.Name, final[i], Euros(rate / 100 * (d.Salaries + d.Pensions) / 12), d.Person, finalPensions[i])).ToList(),
            Euros((rate / 100 + TaxRules.For(inputs.Year).RentalSocialRate) * w.RentalDeclared / 12), annual, w.Annual - annual, result.IncomeTax - annual);
    }

    /// <summary><paramref name="withTaxSaved"/> false: the inner run without PER, which needs no tax saved of its own.</summary>
    private static TaxResult Compute(TaxInputs inputs, bool withTaxSaved)
    {
        if (inputs.Declarants.Count is < 1 or > 2)
            throw new ArgumentException("A declaration has one or two declarants.", nameof(inputs));
        var rules = TaxRules.For(inputs.Year);
        var warnings = new List<string>();
        if (rules.CarriedForward)
            warnings.Add(TaxWarnings.RulesCarriedForward);
        else if (rules.Provisional)
            warnings.Add(TaxWarnings.RulesProvisional);

        // Spec §4.3: the PER deduction is a household step, pooling needs both declarants.
        var pooled = inputs.PerPooling && inputs.Declarants.Count == 2;
        var (pers, perRemaining) = PerDeductions(inputs, pooled);
        var pensionRules = inputs is { RetirementCapWaived: true, Year: 2026 } ? TaxRules.For(2025) : rules;
        var pensionAllowances = pensionRules.PensionAllowances(
            [.. inputs.Declarants.Select(d => d.Pensions)], [.. inputs.Declarants.Select(d => d.RetirementPensions)]);
        var declarants = inputs.Declarants.Select((d, i) => Declarant(d, rules, pensionAllowances[i]) with { PerDeducted = pers[i].Deducted, Per = pers[i] }).ToList();
        warnings.AddRange(pers.Where(p => p.Excess > 0m).Select(_ => TaxWarnings.PerOverCeiling));
        warnings.AddRange(pers.Where(p => p.Source == PerCeilingSource.Estimated && p.Contributions > 0m).Select(_ => TaxWarnings.PerCeilingEstimated));

        var pinelOwner = inputs.PinelReduction > 0m;
        var regime = inputs.RentalRegime ?? (inputs.RentalGross <= rules.MicroRentalCeiling && !pinelOwner ? RentalRegime.Micro : RentalRegime.Real);
        if (regime == RentalRegime.Micro && inputs.RentalGross > rules.MicroRentalCeiling)
        {
            warnings.Add(TaxWarnings.MicroOverCeiling);
            regime = RentalRegime.Real;
        }
        // A Pinel property shuts the micro-foncier for all the household's rents.
        if (regime == RentalRegime.Micro && pinelOwner)
        {
            warnings.Add(TaxWarnings.PinelRequiresReal);
            regime = RentalRegime.Real;
        }
        decimal rentalTaxable, deficit = 0m, loss = 0m;
        if (regime == RentalRegime.Micro)
            rentalTaxable = inputs.RentalGross * (1 - rules.MicroRentalAllowance);
        else
        {
            rentalTaxable = Math.Max(0m, inputs.RentalGross - inputs.RentalInterest - inputs.RentalCharges);
            loss = Math.Max(0m, inputs.RentalInterest + inputs.RentalCharges - inputs.RentalGross);
            // Interest only offsets rents; the other charges' deficit goes on the global income, capped, the rest carried.
            deficit = Rental2044.GlobalDeficit(inputs.RentalGross, inputs.RentalCharges, inputs.RentalInterest,
                rules.DeficitCap(inputs.RentalEnergyWorks, inputs.RentalCharges));
        }
        // Earlier deficits offset the net rental income, micro or real, never the global income.
        var carriedUsed = Math.Min(rentalTaxable, Math.Max(0m, inputs.RentalDeficitCarried));
        rentalTaxable -= carriedUsed;

        // #234: under the scale (2OP) the capital income joins the global income, the eligible dividends after 40 %.
        // The year's gains net of its losses, then of the earlier losses (art. 150-0 D 11 CGI); a net loss is carried forward.
        var carriedLosses = Math.Max(0m, inputs.CapitalLossesCarried);
        var lossesUsed = Math.Min(carriedLosses, Math.Max(0m, inputs.RealisedGains));
        var gainsTaxable = Math.Max(0m, inputs.RealisedGains) - lossesUsed;
        // shortcut: the 10-year limit is not followed, as for the rental deficit; nothing Nid computes expires before 2031, follow it by then.
        var lossesForward = carriedLosses - lossesUsed + Math.Max(0m, -inputs.RealisedGains);
        var income = Math.Max(0m, inputs.CapitalIncome);
        var capital = income + gainsTaxable;
        var dividendAllowance = inputs.CapitalScale ? Euros(TaxRules.DividendAllowanceRate * Math.Min(Math.Max(0m, inputs.CapitalDividends), income)) : 0m;
        var capitalInGlobal = inputs.CapitalScale ? capital - dividendAllowance : 0m;
        var global = Math.Max(0m, declarants.Sum(d => d.Taxable) + rentalTaxable - deficit + capitalInGlobal - Math.Max(0m, inputs.DeductibleCsg));
        var alimony = Euros(Math.Max(0m, inputs.AlimonyPaid)
            + Math.Min(Math.Max(0m, inputs.AlimonyAdultChildren), rules.AlimonyAdultChildCap * Math.Max(0, inputs.AlimonyAdultChildrenCount)));
        var netGlobal = Math.Max(0m, global - declarants.Sum(d => d.PerDeducted) - alimony);
        var ageDisability = rules.AgeDisabilityAllowance(netGlobal, inputs.Declarants.Count(d => d.Over65 || d.Disabled));
        var taxable = Math.Floor(Math.Max(0m, netGlobal - ageDisability));

        var baseParts = inputs.Declarants.Count;
        var (parts, familyCap) = Shares(rules, inputs);
        var (grossTax, familyCapped) = GrossTax(rules, taxable, baseParts, parts, familyCap);

        var (threshold, decoteBase) = baseParts == 2
            ? (rules.DecoteCoupleThreshold, rules.DecoteCoupleBase)
            : (rules.DecoteSingleThreshold, rules.DecoteSingleBase);
        var decote = grossTax < threshold ? Math.Min(grossTax, Math.Max(0m, decoteBase - rules.DecoteRate * grossTax)) : 0m;
        var tax = grossTax - decote;

        // Reductions never go below zero; credits are paid back.
        var pinel = Math.Min(Math.Max(0m, inputs.PinelReduction), tax);
        tax -= pinel;
        // The aid donations at 75 % within their cap (2025: those before 14 October within the sub-cap), the rest at 66 % with the
        // others, within 20 % of the income; the 75 % ones stay outside the 20 % (BOI-IR-RICI-250-30 § 35).
        var aidGiven = Math.Max(0m, inputs.DonationsAid) + Math.Max(0m, inputs.DonationsAidLate);
        var early = rules.DonationAidEarlyCap is { } sub ? Math.Min(Math.Max(0m, inputs.DonationsAid), sub) : Math.Max(0m, inputs.DonationsAid);
        var aid = Math.Min(early + Math.Max(0m, inputs.DonationsAidLate), rules.DonationAidCap);
        var otherDonations = Math.Min(inputs.Donations + aidGiven - aid, rules.DonationIncomeShare * taxable);
        var donation = Math.Min(rules.DonationAidRate * aid + rules.DonationRate * otherDonations, tax);
        tax -= donation;
        // A child under 6 in alternate custody has half the cap (CGI art. 200 quater B, boxes 7GE to 7GG).
        var under6 = Math.Max(0, inputs.ChildrenUnder6);
        var childcareCap = rules.ChildcareCapPerChild * (under6 - Math.Clamp(inputs.AlternateUnder6, 0, under6) / 2m);
        var childcare = rules.ChildcareRate * Math.Min(inputs.ChildcareOutsideHome, childcareCap);
        // A child in alternate custody raises the cap by half as much.
        var alternate = Math.Clamp(inputs.AlternateCustody, 0, Math.Max(0, inputs.Dependents));
        var homeCap = Math.Min(rules.HomeEmploymentBase + rules.HomeEmploymentPerChild * (inputs.Dependents - alternate / 2m), rules.HomeEmploymentMax);
        var home = rules.HomeEmploymentRate * Math.Min(inputs.HomeEmployment, homeCap);
        var excess = Math.Max(0m, pinel + childcare + home - rules.NicheCap);
        var incomeTax = Math.Round(tax - childcare - home + excess, 0, MidpointRounding.AwayFromZero);

        var flat = inputs.CapitalScale ? 0m : Euros(rules.FlatTaxRate * capital);
        var levies = Euros(rules.CapitalSocialRate * income + TaxRules.GainsSocialRate(inputs.Year) * gainsTaxable + rules.RentalSocialRate * rentalTaxable);
        // The reference income adds back the PER deduction, the dividends' allowance, the flat-taxed capital income and the exempt income.
        var reference = Math.Floor(taxable + declarants.Sum(d => d.PerDeducted) + dividendAllowance + (inputs.CapitalScale ? 0m : capital)
            + inputs.Declarants.Sum(d => ExemptNet(d, rules)));
        var (cehr, smoothed) = HighIncome(reference, baseParts == 2, inputs.ReferenceIncomesBefore);
        var total = incomeTax + flat + levies + cehr;

        var netBefore = declarants.Sum(d => d.NetSalary) + inputs.Declarants.Sum(d => d.OtherTaxable + Math.Max(0m, d.Pensions))
            + inputs.RentalGross + inputs.CapitalIncome + inputs.NonTaxableIncome;
        var netAfter = netBefore - total;

        // Spec §4.3: the tax the PER saves, by the same inputs without any contribution.
        var taxSaved = 0m;
        if (withTaxSaved && inputs.Declarants.Any(d => d.PerContributions > 0m))
        {
            var withoutPer = inputs with { Declarants = [.. inputs.Declarants.Select(d => d with { PerContributions = 0m })] };
            taxSaved = Math.Max(0m, Compute(withoutPer, withTaxSaved: false).IncomeTax - incomeTax);
        }
        // The tax the free ceiling would save if paid in full; pooled, the household's free ceiling counts once, on the first declarant.
        var remainingTaxSaved = 0m;
        if (withTaxSaved && perRemaining > 0m)
        {
            var paidLeft = inputs with { Declarants = [.. inputs.Declarants.Select((d, i) => d with
            {
                PerContributions = Math.Max(0m, d.PerContributions) + (pooled ? (i == 0 ? perRemaining : 0m) : pers[i].Remaining)
            })] };
            remainingTaxSaved = Math.Max(0m, incomeTax - Compute(paidLeft, withTaxSaved: false).IncomeTax);
        }
        var perHousehold = new PerHousehold(pooled, perRemaining, taxSaved, RoomInBracket(rules, taxable, parts), remainingTaxSaved);
        // The same year under the other regime, when the household may choose: the outer run only, the inner ones need none.
        decimal? regimeGap = withTaxSaved && inputs.RentalGross > 0m && inputs.RentalGross <= rules.MicroRentalCeiling && !pinelOwner
            ? Compute(inputs with { RentalRegime = regime == RentalRegime.Micro ? RentalRegime.Real : RentalRegime.Micro }, withTaxSaved: false).TotalTax - total
            : null;
        // #234: the same year under the other capital option, the outer run only.
        decimal? optionGap = withTaxSaved && capital > 0m
            ? Compute(inputs with { CapitalScale = !inputs.CapitalScale }, withTaxSaved: false).TotalTax - total
            : null;
        return new TaxResult(
            inputs.Year, rules.RulesYear, parts, declarants, regime, Euros(rentalTaxable), Euros(carriedUsed), Euros(deficit), taxable,
            Euros(grossTax), familyCapped, Euros(decote), Euros(pinel), Euros(donation), Euros(childcare), Euros(home), Euros(excess),
            incomeTax, flat, levies, total, MarginalRate(rules, taxable / parts),
            taxable == 0m ? null : Math.Round(Math.Max(0m, incomeTax) / taxable, 4, MidpointRounding.AwayFromZero),
            Euros(netBefore), Euros(netAfter), Euros(netAfter / 12), warnings,
            Withhold(rules, declarants, rentalTaxable, grossTax - decote, pinel + donation + childcare + home - excess, incomeTax, capitalInGlobal),
            perHousehold, reference, regimeGap,
            // shortcut: the 10-year limit is not followed; the rules start in 2020, so no deficit Nid computes expires before 2031, follow it by then.
            Euros(Math.Max(0m, inputs.RentalDeficitCarried) - carriedUsed + loss - deficit),
            inputs.CapitalScale, optionGap, dividendAllowance, inputs.CapitalScale ? Euros(TaxRules.DeductibleCsgRate * capital) : 0m, cehr, smoothed, alimony,
            Euros(gainsTaxable), Euros(lossesForward), ageDisability,
            TaxSteps.Build(
            [
                ("salaries", TaxStepGroups.Income, declarants.Sum(d => d.NetTaxableIncome) - inputs.Declarants.Sum(d => d.OtherTaxable)),
                ("salary_allowance", TaxStepGroups.Income, -declarants.Sum(d => d.Allowance)),
                ("pensions", TaxStepGroups.Income, declarants.Sum(d => d.Pensions)),
                ("pension_allowance", TaxStepGroups.Income, -declarants.Sum(d => d.PensionAllowance)),
                ("other_taxable", TaxStepGroups.Income, inputs.Declarants.Sum(d => d.OtherTaxable)),
                ("rental", TaxStepGroups.Income, rentalTaxable),
                ("rental_deficit", TaxStepGroups.Income, -deficit),
                ("capital_scale", TaxStepGroups.Income, capitalInGlobal),
                ("deductible_csg", TaxStepGroups.Income, -Math.Max(0m, inputs.DeductibleCsg)),
                ("per", TaxStepGroups.Income, -declarants.Sum(d => d.PerDeducted)),
                ("alimony", TaxStepGroups.Income, -alimony),
                ("age_disability", TaxStepGroups.Income, -ageDisability),
                ("gross_tax", TaxStepGroups.Tax, grossTax),
                ("decote", TaxStepGroups.Tax, -decote),
                ("pinel", TaxStepGroups.Tax, -pinel),
                ("donations", TaxStepGroups.Tax, -donation),
                ("childcare", TaxStepGroups.Tax, -childcare),
                ("home_employment", TaxStepGroups.Tax, -home),
                ("niche_cap", TaxStepGroups.Tax, excess),
                (TaxStepCodes.FlatTax, TaxStepGroups.Tax, flat),
                (TaxStepCodes.SocialLevies, TaxStepGroups.Tax, levies),
                (TaxStepCodes.HighIncome, TaxStepGroups.Tax, cehr),
            ], taxable, incomeTax, total),
            TaxBracketPosition.Of(rules, taxable, parts));
    }

    /// <summary>
    /// #234, art. 223 sexies CGI: 3 % of the reference income from 250 000 € (500 000 € for a couple) to twice that, 4 % beyond. The
    /// quotient (BOI-IR-CHR § 140–200): when both earlier reference incomes are within the threshold and this one reaches 1.5 times their
    /// mean, twice the contribution on the mean plus half the excess over it. Without both earlier figures, no smoothing.
    /// </summary>
    public static (decimal Contribution, bool Smoothed) HighIncome(decimal reference, bool couple, (decimal N1, decimal N2)? before)
    {
        var threshold = couple ? 500_000m : 250_000m;
        decimal On(decimal income) => 0.03m * Math.Clamp(income - threshold, 0m, threshold) + 0.04m * Math.Max(0m, income - 2 * threshold);
        if (before is var (n1, n2) && n1 <= threshold && n2 <= threshold && reference >= 1.5m * (n1 + n2) / 2 && reference > threshold)
        {
            var mean = (n1 + n2) / 2;
            return (Math.Round(2 * On((reference - mean) / 2 + mean), 0, MidpointRounding.AwayFromZero), true);
        }
        return (Math.Round(On(reference), 0, MidpointRounding.AwayFromZero), false);
    }

    /// <summary>
    /// Spec §4.2–§4.3: each declarant's ceiling (the notice's as it is, or estimated on last year's income with last year's PASS,
    /// plus the unused ceilings), then <c>min(contributions, ceiling)</c>; pooled, each excess goes against the other's free ceiling
    /// and every declarant's <c>Remaining</c> is the household's free ceiling, also returned on its own. The minimum to pay: the
    /// year's own ceiling is used first, then the oldest unused one, so keeping the expiring part takes both (spec §4.3).
    /// </summary>
    private static (IReadOnlyList<PerDeclarant> Declarants, decimal Remaining) PerDeductions(TaxInputs inputs, bool pooled)
    {
        // The floor and the cap as impots.gouv.fr prints them, to the euro (4 637 € and 37 094 € on the 2024 PASS).
        var passN1 = TaxRules.Pass(inputs.Year - 1);
        var (floor, cap) = (Math.Round(0.10m * passN1, 0, MidpointRounding.AwayFromZero), Math.Round(0.80m * passN1, 0, MidpointRounding.AwayFromZero));
        var own = inputs.Declarants.Select(d =>
        {
            var unused = Math.Max(0m, d.PerUnusedCeiling);
            var estimatedYear = Math.Max(Math.Min(0.10m * d.PreviousYearIncome, cap), floor);
            var ceiling = Euros(d.PerCeiling is { } notice ? Math.Max(0m, notice) : estimatedYear + unused);
            var expiring = Math.Min(Math.Max(0m, d.PerExpiring), ceiling);
            // The year's own ceiling: the notice's without its unused ceilings, or estimated when they are not known.
            var exact = d.PerCeiling is not null && unused > 0m;
            var year = exact ? Math.Max(0m, ceiling - unused) : d.PerCeiling is null ? estimatedYear : Math.Min(estimatedYear, ceiling - expiring);
            var contributions = Math.Max(0m, d.PerContributions);
            return (Ceiling: ceiling, Source: d.PerCeiling is null ? PerCeilingSource.Estimated : PerCeilingSource.Notice,
                Expiring: expiring, Contributions: contributions, Deducted: Math.Min(contributions, ceiling),
                KeepExpiring: Math.Min(Euros(year) + expiring, ceiling), YearEstimated: !exact);
        }).ToList();

        var covered = new decimal[own.Count];
        var lent = new decimal[own.Count];
        if (pooled)
            for (var i = 0; i < 2; i++)
            {
                var other = 1 - i;
                var transfer = Math.Min(own[i].Contributions - own[i].Deducted, own[other].Ceiling - own[other].Deducted - lent[other]);
                covered[i] = transfer;
                lent[other] += transfer;
            }

        var remaining = own.Select((p, i) => Euros(p.Ceiling - p.Deducted - lent[i])).ToList();
        var household = remaining.Sum();
        return (own.Select((p, i) => new PerDeclarant(
            p.Ceiling, p.Source, Euros(p.Expiring), Euros(p.Contributions), Euros(p.Deducted + covered[i]),
            Euros(p.Contributions - p.Deducted - covered[i]), pooled ? household : remaining[i],
            // Only while some of the expiring part is still free: without it, nothing is lost on 31 December.
            p.Expiring > 0m ? Euros(Math.Max(0m, p.KeepExpiring - p.Deducted - lent[i])) : 0m, p.YearEstimated)).ToList(), household);
    }

    /// <summary>
    /// Spec §4.3: <c>(RNI ÷ parts − the marginal bracket's floor) × parts</c>, to the euro below; 0 in the 0 % bracket. Under the
    /// family-quotient cap the tax follows the shares without the children, so this figure may overstate the room.
    /// </summary>
    private static decimal RoomInBracket(TaxRules rules, decimal taxable, decimal parts)
    {
        var bracket = MarginalBracket(rules, taxable / parts);
        return bracket is null || bracket.Rate == 0m ? 0m : Math.Floor((taxable / parts - bracket.From) * parts);
    }

    /// <summary>
    /// Spec §4bis, the DGFiP's « fiche de calcul du taux » : the tax after the family quotient and the decote, before reductions and
    /// credits, over the income within the withholding (salaries before the 10 % allowance, positive rental income). Capital income
    /// is outside it: under the scale (<paramref name="capitalInGlobal"/>) the tax is prorated by the share of the global income it leaves.
    /// </summary>
    private static Withholding Withhold(TaxRules rules, IReadOnlyList<DeclarantResult> declarants, decimal rentalTaxable, decimal baseTax, decimal leftOut, decimal incomeTax, decimal capitalInGlobal)
    {
        var within = declarants.Sum(d => d.Taxable) + Math.Max(0m, rentalTaxable);
        var share = capitalInGlobal > 0m && within + capitalInGlobal > 0m ? within / (within + capitalInGlobal) : 1m;
        var taxBase = Math.Round(baseTax * share, 0, MidpointRounding.AwayFromZero);
        var income = declarants.Sum(d => d.NetTaxableIncome + d.Pensions) + Euros(rentalTaxable);
        var rate = income == 0m ? 0m : Math.Round(taxBase / income * 100, 1, MidpointRounding.AwayFromZero);
        var annual = Euros(rate / 100 * income);
        return new Withholding(
            rate, taxBase, income,
            declarants.Select(d => new DeclarantWithholding(d.Name, d.NetTaxableIncome, Euros(rate / 100 * (d.NetTaxableIncome + d.Pensions) / 12), d.Person, d.Pensions)).ToList(),
            Euros(rentalTaxable), Euros((rate / 100 + rules.RentalSocialRate) * rentalTaxable / 12), annual, Euros(leftOut), incomeTax - annual);
    }

    /// <summary>
    /// Income #408: the rate the year's income tax (after reductions and credits, 0 at least) gives on the income within the
    /// withholding, in percent to the tenth; null without that income. The withholding rate leaves the reductions and credits out.
    /// </summary>
    public static decimal? RealRate(TaxResult r)
        => r.Withholding.Income == 0m ? null : Math.Round(Math.Max(0m, r.IncomeTax) / r.Withholding.Income * 100, 1, MidpointRounding.AwayFromZero);

    /// <summary>Income #408: what the household rate withholds each month on the declarant's salaries beyond the real rate (negative: short).</summary>
    public static decimal MonthlyGap(TaxResult r, DeclarantWithholding d)
        => r.Withholding.Income == 0m ? 0m : Euros(d.Monthly - Math.Max(0m, r.IncomeTax) * (d.Salaries + d.Pensions) / r.Withholding.Income / 12);

    /// <summary>
    /// The scale on the net taxable income over <paramref name="parts"/>, the shares beyond <paramref name="baseParts"/> (the
    /// declarants' own) capped by the family quotient: <paramref name="cap"/>, or the plain cap of each half-share when not given.
    /// </summary>
    public static (decimal Tax, bool FamilyCapped) GrossTax(TaxRules rules, decimal taxable, decimal baseParts, decimal parts, decimal? cap = null)
    {
        var withShares = Scale(rules, taxable / parts) * parts;
        var withoutChildren = Scale(rules, taxable / baseParts) * baseParts;
        var limit = cap ?? rules.FamilyCapPerHalfShare * (parts - baseParts) * 2;
        if (withoutChildren - withShares > limit)
            return (withoutChildren - limit, true);
        return (withShares, false);
    }

    /// <summary>
    /// CGI art. 194–195 and 197 I 2: the household's shares and the cap on what the shares beyond the declarants' save. Children are
    /// ranked those at home first: half a share each for the first two, a whole one from the third, half that in alternate custody
    /// (a quarter cap each). Box T adds half a share with the first child's (with alternate custody only, a quarter for one child, half
    /// a share from two), capped together at their own amount. A disabled declarant's or dependent's half share is capped with its complementary reduction (art. 197 I 2
    /// al. 4), a disabled child in alternate custody a quarter share with half of it.
    /// </summary>
    public static (decimal Parts, decimal Cap) Shares(TaxRules rules, TaxInputs inputs)
    {
        var children = Math.Max(0, inputs.Dependents);
        var alternate = Math.Clamp(inputs.AlternateCustody, 0, children);
        var home = children - alternate;
        var homeParts = ChildParts(home);
        var alternateParts = (ChildParts(children) - homeParts) / 2;
        var disabled = inputs.Declarants.Count(d => d.Disabled);
        // ponytail: the disabled children are taken at home first; a disabled child in alternate custody beside one at home is
        // counted at home (a quarter share too many). Two counts (boxes G and I) if a household needs it.
        var disabledChildren = Math.Clamp(inputs.DisabledDependents, 0, children);
        var disabledHome = Math.Min(disabledChildren, home);
        var disabledAlternate = disabledChildren - disabledHome;
        var single = inputs.SingleParent && inputs.Declarants.Count == 1 && children > 0;
        // Box T with alternate custody only (art. 194 II): a quarter share for one child, half a share from two.
        var singleParts = !single ? 0m : home > 0 || alternate >= 2 ? 0.5m : 0.25m;
        var cap = rules.FamilyCapPerHalfShare * homeParts * 2 + rules.FamilyCapPerQuarterShare * alternateParts * 4
                  + rules.DisabilityHalfShareCap * (disabled + disabledHome + disabledAlternate / 2m)
                  // Box T and the first child's share, capped together instead of each on its own.
                  // With alternate custody only, half the cap for each of the first two children (art. 197 I 2 al. 2).
                  + (!single ? 0m : home > 0 ? rules.SingleParentCap - rules.FamilyCapPerHalfShare
                      : Math.Min(alternate, 2) * (rules.SingleParentCap / 2 - rules.FamilyCapPerQuarterShare));
        return (inputs.Declarants.Count + 0.5m * (disabled + disabledHome) + 0.25m * disabledAlternate + homeParts + alternateParts + singleParts, cap);
    }

    /// <summary>2 shares for a couple; half a share for each of the first two children, a whole one from the third.</summary>
    public static decimal ChildParts(int children) => children <= 2 ? 0.5m * children : 1m + (children - 2);

    /// <summary>The progressive scale on one share's income.</summary>
    public static decimal Scale(TaxRules rules, decimal quotient)
    {
        var tax = 0m;
        for (var i = 0; i < rules.Brackets.Count; i++)
        {
            var upper = i + 1 < rules.Brackets.Count ? rules.Brackets[i + 1].From : decimal.MaxValue;
            tax += rules.Brackets[i].Rate * Math.Max(0m, Math.Min(quotient, upper) - rules.Brackets[i].From);
        }
        return tax;
    }

    public static decimal MarginalRate(TaxRules rules, decimal quotient) => MarginalBracket(rules, quotient)?.Rate ?? 0m;

    /// <summary>The bracket one share's income ends in; null at zero.</summary>
    private static TaxBracket? MarginalBracket(TaxRules rules, decimal quotient) => rules.Brackets.LastOrDefault(b => quotient > b.From);

    private static decimal NetSalary(TaxDeclarant d) => d.SalaryGross * (1 - d.EffectiveContributionRate) + d.SalaryTaxable;

    private static decimal Income(TaxDeclarant d) => NetSalary(d) + TaxRules.NonDeductibleCsg * d.SalaryGross + d.OtherTaxable;

    private static decimal Allowance(TaxDeclarant d, TaxRules rules, decimal income) => Math.Min(income, d.ActualExpenses ?? rules.SalaryAllowance(income));

    /// <summary>
    /// The exempt income as the reference income counts it: the notice's « revenus exonérés nets », after the 10 % allowance the
    /// overtime adds to the salaries' (within the ceiling). Under actual expenses it counts whole.
    /// </summary>
    private static decimal ExemptNet(TaxDeclarant d, TaxRules rules)
    {
        var exempt = Math.Max(0m, d.ExemptIncome);
        if (d.ActualExpenses is not null)
            return exempt;
        var income = Income(d);
        return exempt - (Allowance(d, rules, income + exempt) - Allowance(d, rules, income));
    }

    /// <summary><paramref name="pensionAllowance"/>: the declarant's share of the household's pension allowance.</summary>
    private static DeclarantResult Declarant(TaxDeclarant d, TaxRules rules, decimal pensionAllowance)
    {
        var pensions = Math.Max(0m, d.Pensions);
        var net = NetSalary(d);
        var income = Income(d);
        var method = (d.SalaryTaxable > 0m, d.SalaryGross > 0m) switch
        {
            (true, true) => SalaryMethod.Mixed,
            (true, false) => SalaryMethod.Entered,
            (false, true) => SalaryMethod.Estimated,
            _ => SalaryMethod.None,
        };
        var allowance = Allowance(d, rules, income);
        var taxable = income - allowance + pensions - pensionAllowance;
        // The PER deduction comes after, from the household step (PerDeductions).
        return new DeclarantResult(d.Name, Euros(net), Euros(income), Euros(allowance), Euros(taxable), 0m, method, ExemptNet: Euros(ExemptNet(d, rules)), Person: d.Person,
            Pensions: Euros(pensions), PensionAllowance: Euros(pensionAllowance));
    }

    private static decimal Euros(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}

/// <summary>Tax estimate spec §5: a Pinel investment's reduction for one revenue year.</summary>
public static class Pinel
{
    public const decimal PriceCap = 300_000m;
    public const decimal PerSquareMetreCap = 5_500m;

    /// <summary>The cost price capped at 300 000 € and 5 500 €/m² (no surface: the first cap only).</summary>
    public static decimal Base(decimal costPrice, decimal? surfaceM2)
        => Math.Min(Math.Min(costPrice, PriceCap), surfaceM2 is { } s ? PerSquareMetreCap * s : decimal.MaxValue);

    /// <summary>Total rates for 6, 9 and 12 years by acquisition year; Pinel+ keeps the first ones.</summary>
    public static (decimal Six, decimal Nine, decimal Twelve) Rates(int acquisitionYear, bool plus) => (plus, acquisitionYear) switch
    {
        (true, _) or (_, <= 2022) => (0.12m, 0.18m, 0.21m),
        (_, 2023) => (0.105m, 0.15m, 0.175m),
        _ => (0.09m, 0.12m, 0.14m),
    };

    /// <summary>
    /// The initial commitment's rate spread over its years, then each 3-year extension's increase over its 3 years; nothing outside
    /// [startYear, startYear + totalYears). <paramref name="initialYears"/> is 6 or 9, <paramref name="totalYears"/> 6, 9 or 12.
    /// </summary>
    public static decimal AnnualReduction(decimal pinelBase, int acquisitionYear, bool plus, int initialYears, int totalYears, int startYear, int year)
    {
        if (initialYears is not (6 or 9) || totalYears is not (6 or 9 or 12) || totalYears < initialYears)
            throw new ArgumentOutOfRangeException(nameof(totalYears), "A Pinel commitment starts at 6 or 9 years and lasts 6, 9 or 12.");
        var k = year - startYear + 1;
        if (k < 1 || k > totalYears)
            return 0m;
        var (six, nine, twelve) = Rates(acquisitionYear, plus);
        decimal rate;
        if (k <= initialYears)
            rate = (initialYears == 6 ? six : nine) / initialYears;
        else if (k <= 9)
            rate = (nine - six) / 3;
        else
            rate = (twelve - nine) / 3;
        return Math.Round(pinelBase * rate, 2, MidpointRounding.AwayFromZero);
    }
}
