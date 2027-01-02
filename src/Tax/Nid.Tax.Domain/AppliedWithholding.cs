using Nid.Tax.Contracts;
using NodaTime;

namespace Nid.Tax.Domain;

/// <summary>
/// The year's withholding at the rates really applied: a modulation the household asked for, or the administration's own changes. The
/// income is spread over twelve equal months; a month or a person without a recorded rate keeps the computed household rate.
/// </summary>
public static class AppliedWithholding
{
    /// <summary>
    /// <paramref name="result"/> with <paramref name="changes"/> in its withholding: the year's total and balance, and the monthly amounts
    /// in force on <paramref name="today"/> (a past year's last ones, next year's first ones). The tax itself does not move.
    /// </summary>
    public static TaxResult Apply(TaxResult result, IReadOnlyList<WithholdingRateChange> changes, LocalDate today)
    {
        if (changes.Count == 0) return result;
        var w = result.Withholding;
        var ordered = changes.OrderByDescending(c => c.FromMonth).ToList();

        decimal RateOf(DeclarantWithholding d, int month)
            => d.Person is { } person && ordered.FirstOrDefault(c => c.FromMonth <= month && c.Rates.ContainsKey(person)) is { } change ? change.Rates[person] : w.Rate;

        decimal Withheld(DeclarantWithholding d, int month) => RateOf(d, month) / 100m * (d.Salaries + d.Pensions) / 12m;

        // The rents are taxed at the household's rate: the declarants' when they share one, else the computed one.
        decimal Rental(int month)
        {
            if (ordered.FirstOrDefault(c => c.FromMonth <= month && c.RentalMonthly is not null) is { } entered) return entered.RentalMonthly!.Value;
            var rates = w.Declarants.Where(d => d.Salaries + d.Pensions > 0m).Select(d => RateOf(d, month)).Distinct().ToList();
            return (rates.Count == 1 ? rates[0] : w.Rate) / 100m * w.RentalDeclared / 12m;
        }

        var months = Enumerable.Range(1, 12).Select(m => w.Declarants.Sum(d => Withheld(d, m)) + Rental(m)).ToList();
        var annual = Cents(months.Sum());
        var now = today.Year == result.Year ? today.Month : today.Year > result.Year ? 12 : 1;
        return result with
        {
            Withholding = w with
            {
                Declarants = w.Declarants.Select(d => d with { Rate = RateOf(d, now), Monthly = Cents(Withheld(d, now)) }).ToList(),
                RentalMonthly = Cents(Rental(now) + TaxRules.For(result.Year).RentalSocialRate * w.RentalDeclared / 12m),
                Annual = annual, Balance = result.IncomeTax - annual, Months = months,
            },
        };
    }

    /// <summary>
    /// The safe cut against the rates in force over the months it still reaches; null when they already withhold as little (a cut under
    /// 5 % is refused, art. 204 J CGI) or when it would leave tax to pay.
    /// </summary>
    internal static WithholdingCut? Cut(Withholding w, IReadOnlyList<decimal> months, LocalDate today, int year)
    {
        if (w.Cut is not { } cut) return null;
        var left = WithholdingCut.MonthsLeft(today, year);
        var monthly = cut.Annual / 12m;
        // Asked too late for this year, the cut is compared with December's rate.
        var reached = months.Skip(12 - Math.Max(left, 1)).ToList();
        if (monthly > 0.95m * reached.Average()) return null;
        var less = left == 0 ? 0m : Cents(reached.Sum() - monthly * left);
        return w.Balance + less > 0m ? null : cut with { Less = less, Balance = w.Balance + less, Months = left };
    }

    private static decimal Cents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
