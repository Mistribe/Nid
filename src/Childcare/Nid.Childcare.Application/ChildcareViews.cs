using System.Globalization;
using Nid.Childcare.Contracts;
using Nid.Childcare.Domain;
using Nid.Core.Contracts;
using NodaTime;

namespace Nid.Childcare.Application;

/// <summary>An amount on the wire, computed and rounded to the cent server-side.</summary>
public sealed record ChildcareMoneyView(string Amount, string Currency)
{
    public static ChildcareMoneyView Of(decimal amount, Currency currency)
        => new(Math.Round(amount, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture), currency.Code);
}

/// <summary>
/// Spec §5: an arrangement in a list. <c>MonthlyBasePay</c>, <c>WeeklyHours</c>: the terms in force today, which start on <c>InForceFrom</c>
/// (the first terms before the contract starts; a revision dated after today waits). <c>End</c>: the last terms' end.
/// <c>ToPrepare</c> (#19): the months gone by whose statement is not validated, newest first, as <c>yyyy-MM</c>.
/// </summary>
public sealed record ChildcareSummary(
    Guid Id, string Name, Guid ChildId, string ChildName, string CarerName, IReadOnlyList<ItemOwnerView> Owners, string Visibility, bool Closed,
    bool CanWrite, LocalDate Start, LocalDate? End, LocalDate InForceFrom, ChildcareMoneyView MonthlyBasePay, string WeeklyHours,
    IReadOnlyList<string> ToPrepare);

/// <summary>
/// #802: the listed arrangements of the same owners and shares. <paramref name="MonthlyBasePay"/> adds up the open ones' in the household's
/// currency (a closed arrangement pays nothing any more); null when a rate is missing or none is open.
/// </summary>
public sealed record ChildcareGroupView(IReadOnlyList<ItemOwnerView> Owners, IReadOnlyList<Guid> Items, ChildcareMoneyView? MonthlyBasePay);

/// <param name="Groups">The rows by owners and shares, in the rows' order.</param>
public sealed record ChildcareList(IReadOnlyList<ChildcareSummary> Items, IReadOnlyList<ChildcareGroupView> Groups) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems() => Items.Select(i => new ItemId(i.Id));
}

/// <summary>One day of the template: ISO day (1 = Monday), times as <c>HH:mm</c>.</summary>
public sealed record WeekdaySlotView(int Day, string Arrival, string Departure, bool Lunch, bool Snack);

/// <summary>One template week: its name, weeks in the contract, slots and hours per week (<c>"39.00"</c>).</summary>
public sealed record WeekTypeView(string Name, int Weeks, IReadOnlyList<WeekdaySlotView> Schedule, string WeeklyHours);

/// <summary>
/// One revision with its figures; rates as entered (decimal strings), <c>OvertimePct</c> in percent, the base pay and
/// <c>MonthlyHours</c> (annual hours over 12, <c>"143.96"</c>) computed. <c>FullYear</c>: care over 52 weeks, leave included (année complète).
/// </summary>
public sealed record ChildcareTermsView(
    LocalDate From, LocalDate? To, string NetHourlyRate, string? GrossHourlyRate, string OvertimePct, string UpkeepPer9h, string? LunchPrice, string? SnackPrice, string LunchProvider, string SnackProvider,
    IReadOnlyList<WeekTypeView> WeekTypes, int ProgrammedWeeks, ChildcareMoneyView MonthlyBasePay, string MonthlyHours, int NormalHours, IReadOnlyList<string> UnpaidAbsences,
    bool FullYear = false);

/// <summary>
/// A full year's leave days to this month: accrued since the start up to last month, taken and paid by the validated months, and
/// those left, which a leave day past them is deducted for.
/// </summary>
public sealed record LeaveCounterView(int Accrued, int Taken, int Left);

/// <summary>
/// A legal minimum the terms fall below (<see cref="LegalMinimums"/>): <c>Code</c> names the figure, <c>Since</c> the day the minimum took
/// effect, <c>Minimum</c> and <c>Value</c> as decimal strings. A warning to revise the terms; nothing is refused.
/// </summary>
public sealed record LegalMinimumView(string Code, LocalDate Since, string Minimum, string Value)
{
    public static IReadOnlyList<LegalMinimumView> Of(IReadOnlyList<LegalMinimums.Breach> breaches)
        => breaches.Select(b => new LegalMinimumView(b.Code, b.Since, Rate(b.Minimum), Rate(b.Value))).ToList();

    private static string Rate(decimal value) => value.ToString("0.00##", CultureInfo.InvariantCulture);
}

public sealed record CareGapView(LocalDate Monday, int Weeks, LocalDate Sunday);

/// <summary>A contract year: its weeks without care allowed, placed and still to place, and the gaps that start in it.</summary>
public sealed record GapYearView(LocalDate From, LocalDate To, int Allowed, int Placed, int ToPlace, IReadOnlyList<CareGapView> Gaps);

/// <summary>A week of the contract year: its Monday, the rank of its week type, whether an exception sets it, whether care is off.</summary>
public sealed record ContractWeekView(LocalDate Monday, int WeekType, bool Overridden, bool Gap);

/// <summary>The weeks with care allocated to a week type against the weeks it has in the contract (a mark, not a limit).</summary>
public sealed record WeekTypeCountView(string Name, int Allocated, int Contract);

/// <summary>
/// How the contract ends (IDCC 3239 art. 119–121): the reason (<c>EndReasonCodes</c>), the day the letter was presented, the seniority
/// then in whole months, the notice's last day (the default end) and whether the breach indemnity is due; <c>GrossRateKnown</c>: the
/// terms have the gross hourly rate the indemnity needs.
/// </summary>
public sealed record ContractEndView(string Reason, LocalDate Notified, int SeniorityMonths, LocalDate NoticeEnd, bool IndemnityDue, bool GrossRateKnown)
{
    public static ContractEndView Of(ContractEnd end, IReadOnlyList<Terms> revisions)
    {
        var start = revisions[0].From;
        return new(EndReasonCodes.Of(end.Reason), end.Notified, EndOfContract.SeniorityMonths(start, end.Notified), EndOfContract.NoticeEnd(end.Reason, start, end.Notified),
            EndOfContract.IndemnityDue(end.Reason, start, end.Notified), revisions.Any(r => r.GrossHourlyRate is not null));
    }
}

/// <summary>
/// An arrangement in full: every revision, oldest first, its weeks without care, those still to place this contract year, the same per contract year (<c>GapYears</c>), and the paid-leave days accrued (decision 16).
/// <c>Weeks</c> and <c>Allocation</c>: the contract year in progress, under the revision in force.
/// <c>ChildSickDaysUsed</c>: sick-child days deducted this contract year (validated months) out of <c>ChildSickQuota</c> (decision 15).
/// <c>BelowMinimums</c>: the minimums the terms in force fall below today or at the latest revaluation known, empty once the contract has ended.
/// <c>Leave</c>: the leave counter of a full year in force, null in an incomplete year.
/// <c>MonthCost</c> (#723): this month's net cost after the CMG as the dashboard's « Garde » counts it, <c>MonthCostEstimated</c> until the
/// month is validated; null when none is known (the list leaves it out).
/// </summary>
public sealed record ChildcareDetail(
    ChildcareSummary Summary, string? CarerPajemploi, string? CarerApproval, IReadOnlyList<ChildcareTermsView> Terms, IReadOnlyList<CareGapView> Gaps,
    int GapWeeksToPlace, int LeaveDaysAccrued, uint Version, IReadOnlyList<ContractWeekView> Weeks, IReadOnlyList<WeekTypeCountView> Allocation,
    IReadOnlyList<GapYearView> GapYears, ChildcareMoneyView? CmgEstimate = null, int ChildSickDaysUsed = 0, int ChildSickQuota = ChildcareRules.ChildSickQuotaDays,
    IReadOnlyList<LegalMinimumView>? BelowMinimums = null,
    ContractEndView? End = null, LeaveCounterView? Leave = null, ChildcareMoneyView? MonthCost = null, bool MonthCostEstimated = false) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems() => [new ItemId(Summary.Id)];
}

/// <summary>Decision 13: a month of the arrangement. <c>State</c>: <c>none</c>, <c>draft</c> or <c>validated</c>; <c>Cost</c> once validated.</summary>
public sealed record ChildcareStatementRow(string Month, string State, ChildcareMoneyView? Cost);

/// <summary>Every month a statement exists for, newest first.</summary>
public sealed record ChildcareStatementList(Guid Id, IReadOnlyList<ChildcareStatementRow> Months) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems() => [new ItemId(Id)];
}

/// <summary>A day of the statement; times <c>HH:mm</c>, the template's beside them; <c>Changed</c>: differs from the template's day.</summary>
public sealed record StatementDayView(
    LocalDate Date, bool Planned, bool Present, string? Arrival, string? Departure, bool Lunch, bool Snack, string? Absence, string? TemplateArrival,
    string? TemplateDeparture, bool Changed, string? WeekType = null, bool Confirmed = false);

/// <summary>#18: the declaration's meal line by meal, when it is the sum of the two.</summary>
public sealed record MealChargesView(string Lunch, string Snack);

/// <summary>
/// Spec §3: the Pajemploi fields, hours as <c>"1.50"</c>, amounts as <c>"612.50"</c>. <c>LeaveIndemnity</c>, <c>RuptureIndemnity</c>: the
/// last declaration's end-of-contract fields, null on any other month.
/// </summary>
public sealed record DeclarationView(
    int NormalHours, int ActivityDays, int? PaidLeaveDays, string ComplementaryHours, string OvertimeHours, string NetPay, string Upkeep, string Meals,
    string Mileage, string? LeaveIndemnity = null, string? RuptureIndemnity = null);

/// <summary>
/// The declaration with the pay's parts and the month's cost; <c>CostBeforeCmg</c> while the CMG is not entered (decision 17).
/// <c>Regularisation</c>: the last month's salary balance of an incomplete year, in the net pay; null on any other month.
/// </summary>
public sealed record StatementFiguresView(
    DeclarationView Declaration, ChildcareMoneyView BasePay, ChildcareMoneyView Deduction, ChildcareMoneyView ExtraPay, ChildcareMoneyView PaidLeavePay,
    ChildcareMoneyView Cost, bool CostBeforeCmg, ChildcareMoneyView? Exemption = null, ChildcareMoneyView? Regularisation = null);

public sealed record FieldProblemView(string Field, string Code);

/// <summary>Decision 30: the declaration's fields entered by hand, null where the month's own stands.</summary>
public sealed record DeclaredView(
    int? NormalHours, int? ActivityDays, int? PaidLeaveDays, string? ComplementaryHours, string? OvertimeHours, string? NetPay, string? Upkeep, string? Meals);

/// <summary>
/// Spec §5 « Relevé du mois ». <c>Figures</c> null while a day is inconsistent (<c>Problems</c>) or, in June, a month of the
/// reference period is not validated (<c>MissingReferenceMonths</c>). <c>Version</c> 0: nothing stored yet. <c>CmgEstimate</c>: decision 19. <c>Declared</c>: decision 30.
/// <c>Computed</c>: #32, the declaration as Nid computes it without the fields entered by hand, beside <c>Figures</c>' (the one the month uses).
/// <c>Contributions</c>: #30, the contributions left to the household on the Pajemploi summary, in the cost; null while not entered (0 in the cost).
/// <c>Exemption</c>: the contributions Pajemploi waived on the extra hours, from its summary; null while not entered (the figures' estimate in the cost).
/// <c>BelowMinimums</c>: the minimums the month's terms fall below on its last day; a validated month keeps its figures.
/// <c>Today</c>: the household's date, the last day that can be confirmed. <c>CareDays</c>: the days planned or worked, <c>ConfirmedDays</c> those of them confirmed.
/// </summary>
public sealed record ChildcareStatementView(
    Guid Id, string Name, string Month, string State, IReadOnlyList<StatementDayView> Days, string Mileage, string? Cmg, StatementFiguresView? Figures,
    IReadOnlyList<FieldProblemView> Problems, IReadOnlyList<string> MissingReferenceMonths, bool CanWrite, bool CanReopen, uint Version,
    string? CmgEstimate = null, DeclaredView? Declared = null, DeclarationView? Computed = null, string? Contributions = null, MealChargesView? MealCharges = null, string? Exemption = null,
    IReadOnlyList<LegalMinimumView>? BelowMinimums = null, LocalDate? Today = null, int ConfirmedDays = 0, int CareDays = 0) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems() => [new ItemId(Id)];
}

/// <summary>
/// The final settlement (« reçu pour solde de tout compte ») of an ended contract: how it ended, then the last month's lines — the
/// salary (<c>LastPay</c>, the net pay less the regularisation), the incomplete year's <c>Regularisation</c>, the leave indemnity for
/// <c>LeaveDays</c>, the breach indemnity, upkeep, meals and mileage — and their <c>Total</c>. <c>Lines</c> null while the last month
/// cannot be computed (<c>Problems</c>, <c>MissingMonths</c> to validate first); <c>Validated</c>: its statement is validated.
/// </summary>
public sealed record ChildcareSettlementView(
    Guid Id, string Name, string ChildName, string CarerName, LocalDate Start, LocalDate LastDay, ContractEndView End, string Month, bool Validated,
    SettlementLinesView? Lines, IReadOnlyList<FieldProblemView> Problems, IReadOnlyList<string> MissingMonths) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems() => [new ItemId(Id)];
}

public sealed record SettlementLinesView(
    ChildcareMoneyView LastPay, ChildcareMoneyView Regularisation, int? LeaveDays, ChildcareMoneyView LeaveIndemnity, ChildcareMoneyView RuptureIndemnity,
    ChildcareMoneyView Upkeep, ChildcareMoneyView Meals, ChildcareMoneyView Mileage, ChildcareMoneyView Total);

/// <summary>
/// #411 « Récapitulatif {année} »: the year's validated months summed, as the tax estimate counts them. <c>Retained</c> is the
/// « reste à charge retenu pour le crédit d'impôt » (net pay + upkeep + contributions left to the household − CMG), to write in <c>Box</c> (7GA, 7GB or 7GC; null past the
/// third child). <c>NotValidated</c>: the year's months, <c>yyyy-MM</c>, left out because they are not validated. <c>Years</c>: those the
/// arrangement has months in, newest first. <c>Contributions</c>: #30, those the CMG left to the household, in <c>Retained</c>. <c>Exemption</c>:
/// the contributions Pajemploi waived on the extra hours and paid the carer, in <c>Retained</c>.
/// </summary>
public sealed record ChildcareYearView(
    Guid Id, string Name, string ChildName, string CarerName, int Year, IReadOnlyList<int> Years, string? Box, ChildcareMoneyView NetPay,
    ChildcareMoneyView Cmg, ChildcareMoneyView Upkeep, ChildcareMoneyView Meals, ChildcareMoneyView Retained, IReadOnlyList<string> ValidatedMonths,
    IReadOnlyList<string> NotValidated, ChildcareMoneyView? Contributions = null, ChildcareMoneyView? Exemption = null) : IExposesItems
{
    public IEnumerable<ItemId> ExposedItems() => [new ItemId(Id)];
}
