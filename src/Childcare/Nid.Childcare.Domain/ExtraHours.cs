using Nid.Childcare.Contracts;
using NodaTime;

namespace Nid.Childcare.Domain;

/// <summary>
/// Childcare spec §3: the hours worked in a week beyond its planned hours, complementary up to 45 h worked, overtime beyond
/// (service-public F12812: hours « au-delà de la durée hebdomadaire prévue au contrat », those « travaillées au-delà de 45 heures »
/// majorées). An hour short on one day, paid, offsets one past the plan on another. Each day's extra hours count in the month of
/// that day, as the payroll tools declare them: a week across two months is split, its totals still reckoned over the whole week,
/// the complementary hours first in day order. Pure.
/// </summary>
public static class ExtraHours
{
    /// <summary><paramref name="days"/> covers every ISO week touching <paramref name="month"/>; <paramref name="counts"/>: the days whose hours to count, of the month (#227: those of one revision).</summary>
    public static (decimal Complementary, decimal Overtime) Compute(YearMonth month, IReadOnlyList<StatementDay> days, WeekPlan plan, ContractTerms? terms = null,
        Func<LocalDate, bool>? counts = null)
    {
        var reasons = terms?.UnpaidAbsences ?? AbsenceCodes.DefaultUnpaid;
        decimal complementary = 0m, overtime = 0m;
        foreach (var week in days.GroupBy(d => d.Date.PlusDays(1 - (int)d.Date.DayOfWeek)))
        {
            if (!week.Any(d => InMonth(d.Date, month))) continue;
            // The week's own plan, not a template's fixed hours: a paid absence stays planned, an unpaid one (or its missing hours) and a gap week do not.
            // A reason deducted whatever the contract (AbsenceDeduction) is never planned either.
            var planned = week.Where(d => d.Planned).Sum(d => d.Absence is { } r && (reasons.Contains(r) || AbsenceCodes.AlwaysUnpaid.Contains(r))
                ? d.Present ? Math.Min(plan.HoursOn(d.Date), Mensualisation.Hours(d.Arrival!.Value, d.Departure!.Value)) : 0m
                : plan.HoursOn(d.Date));
            var present = week.Where(d => d.Present).OrderBy(d => d.Date).ToList();
            var worked = present.Sum(d => Mensualisation.Hours(d.Arrival!.Value, d.Departure!.Value));
            // Over the week: what was worked past the plan, the part past 45 h worked being overtime.
            var pool = Math.Max(0m, worked - planned);
            var left = pool - Math.Min(pool, Math.Max(0m, worked - ChildcareRules.OvertimeThresholdHours));
            // The days past their own plan carry the week's extra hours, in day order, so each month takes its own.
            foreach (var d in present)
            {
                var extra = Math.Min(pool, Math.Max(0m, Mensualisation.Hours(d.Arrival!.Value, d.Departure!.Value) - (d.Planned ? plan.HoursOn(d.Date) : 0m)));
                pool -= extra;
                var under = Math.Min(extra, left);
                left -= under;
                if (!InMonth(d.Date, month) || counts?.Invoke(d.Date) == false) continue;
                complementary += under;
                overtime += extra - under;
            }
        }
        return (complementary, overtime);
    }

    /// <summary>
    /// The whole hours Pajemploi is told: the month's hours to the nearest hour, half an hour up (19 h 15 declared as 19 h,
    /// 1 h 30 as 2 h), as the payroll tools declare them, while the pay keeps the hours really worked. Rounded to the
    /// minute first so sums of thirds do not tip over a half hour.
    /// </summary>
    public static decimal Whole(decimal hours) => Math.Round(Math.Round(hours * 60m) / 60m, MidpointRounding.AwayFromZero);

    public static decimal Pay(decimal complementary, decimal overtime, decimal rate, decimal overtimeRate)
        => Mensualisation.Round(complementary * rate + overtime * rate * (1m + overtimeRate));

    /// <summary>
    /// The salary contributions waived on the extra hours (code de la sécurité sociale, art. D241-21: at most 11,31 % of their gross pay),
    /// as a share of their net pay at the contract's rate. Pajemploi computes the exact amount from the declaration; its summary gives it.
    /// </summary>
    // shortcut: 14,9 % of the net matches Pajemploi to about 0,10 € a month; the summary's figure replaces it once entered.
    public const decimal ExemptionShareOfNet = 0.149m;

    /// <summary>The exemption Pajemploi will add for these declared extra hours, to the cent.</summary>
    public static decimal ExemptionEstimate(decimal complementary, decimal overtime, decimal rate, decimal overtimeRate)
        => Mensualisation.Round((complementary * rate + overtime * rate * (1m + overtimeRate)) * ExemptionShareOfNet);

    /// <summary>
    /// IDCC 3239: the hours worked on a public holiday are paid 10 % more, on 1 May 100 % more, on top of their pay in the
    /// mensualisation or as extra hours.
    /// </summary>
    public static decimal HolidayPremium(IEnumerable<StatementDay> days, decimal rate)
        => Mensualisation.Round(days.Where(d => d.Present && FrenchHolidays.In(d.Date.Year).Contains(d.Date))
            .Sum(d => Mensualisation.Hours(d.Arrival!.Value, d.Departure!.Value) * rate * (d.Date is { Month: 5, Day: 1 } ? 1m : 0.10m)));

    private static bool InMonth(LocalDate d, YearMonth month) => d.Year == month.Year && d.Month == month.Month;

}
