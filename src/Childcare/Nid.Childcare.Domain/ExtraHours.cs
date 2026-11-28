using Nid.Childcare.Contracts;
using NodaTime;

namespace Nid.Childcare.Domain;

/// <summary>
/// Childcare spec §3: the hours worked in a week beyond its planned hours, complementary up to 45 h worked, overtime beyond
/// (service-public F12812: hours « au-delà de la durée hebdomadaire prévue au contrat », those « travaillées au-delà de 45 heures »
/// majorées). Each day counts its hours past its own plan: an hour short on another day, paid (a holiday, an early pickup), does
/// not take them back, the household asked for both. Each day's extra hours count in the month of that day, as the payroll tools
/// declare them: a week across two months is split, its 45 h still reckoned over the whole week, the complementary hours first in
/// day order. Pure.
/// </summary>
public static class ExtraHours
{
    /// <summary><paramref name="days"/> covers every ISO week touching <paramref name="month"/>; <paramref name="counts"/>: the days whose hours to count, of the month (#227: those of one revision).</summary>
    public static (decimal Complementary, decimal Overtime) Compute(YearMonth month, IReadOnlyList<StatementDay> days, WeekPlan plan, Func<LocalDate, bool>? counts = null)
    {
        decimal complementary = 0m, overtime = 0m;
        foreach (var week in days.GroupBy(d => d.Date.PlusDays(1 - (int)d.Date.DayOfWeek)))
        {
            if (!week.Any(d => InMonth(d.Date, month))) continue;
            var present = week.Where(d => d.Present).OrderBy(d => d.Date).ToList();
            var worked = present.Sum(d => Mensualisation.Hours(d.Arrival!.Value, d.Departure!.Value));
            // The week's hours past 45 h worked are overtime, taken from the last extra hours; the first ones are complementary.
            var extras = present.Select(d => Math.Max(0m, Mensualisation.Hours(d.Arrival!.Value, d.Departure!.Value) - (d.Planned ? plan.HoursOn(d.Date) : 0m))).ToList();
            var left = extras.Sum() - Math.Min(extras.Sum(), Math.Max(0m, worked - ChildcareRules.OvertimeThresholdHours));
            for (var i = 0; i < present.Count; i++)
            {
                var under = Math.Min(extras[i], left);
                left -= under;
                if (!InMonth(present[i].Date, month) || counts?.Invoke(present[i].Date) == false) continue;
                complementary += under;
                overtime += extras[i] - under;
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
