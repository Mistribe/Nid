using Nid.Tax.Contracts;
using Nid.Tax.Domain;
using NodaTime;

namespace Nid.Tax.Tests;

/// <summary>The rates really applied in the year (a modulation, September's new rate) against the one Nid computes.</summary>
public class AppliedWithholdingTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly LocalDate June = new(2025, 6, 15);

    private static TaxResult Couple(decimal a = 36_000m, decimal b = 24_000m, decimal rents = 0m)
        => TaxCalculator.Compute(new TaxInputs(2025,
            [new("A", 0m, EmploymentStatus.NonExecutive, a, 0m, Person: A), new("B", 0m, EmploymentStatus.NonExecutive, b, 0m, Person: B)],
            0, 0, rents, 0m, 0m, null, 0m, 0m, 0m, 0m, 0m, 0m, 0m));

    private static WithholdingRateChange Change(int month, decimal? a, decimal? b, decimal? rental = null)
        => new(month, WithholdingOrigins.Modulation,
            new[] { (A, a), (B, b) }.Where(x => x.Item2 is not null).ToDictionary(x => x.Item1, x => x.Item2!.Value), rental);

    [Fact]
    public void Without_a_recorded_rate_nothing_changes()
    {
        var result = Couple();

        Assert.Same(result, AppliedWithholding.Apply(result, [], June));
    }

    [Fact]
    public void Each_rate_holds_until_the_next_one()
    {
        var result = Couple();

        // A earns 3 000 a month, B 2 000: 10 % and 5 % for four months, then 8 % and 2 % for eight.
        var w = AppliedWithholding.Apply(result, [Change(5, 8m, 2m), Change(1, 10m, 5m)], June).Withholding;

        Assert.Equal(4 * (300m + 100m) + 8 * (240m + 40m), w.Annual);
        Assert.Equal(result.IncomeTax - w.Annual, w.Balance);
        Assert.Equal(result.Withholding.Rate, w.Rate); // the computed rate stays beside the applied ones
    }

    [Fact]
    public void The_months_before_the_first_rate_and_a_person_left_out_keep_the_computed_rate()
    {
        var result = Couple();
        var computed = result.Withholding.Rate / 100m;

        var w = AppliedWithholding.Apply(result, [Change(7, 0m, null)], June).Withholding;

        Assert.Equal(Math.Round(6 * computed * 3_000m + 12 * computed * 2_000m, 2, MidpointRounding.AwayFromZero), w.Annual);
    }

    [Theory]
    [InlineData(2025, 4, 10)]  // before the change
    [InlineData(2025, 5, 8)]   // from its month
    [InlineData(2026, 2, 8)]   // a past year: its last rate
    [InlineData(2024, 12, 10)] // next year: its first
    public void The_monthly_amount_is_the_one_in_force(int year, int month, int rate)
    {
        var w = AppliedWithholding.Apply(Couple(), [Change(1, 10m, 10m), Change(5, 8m, 8m)], new LocalDate(year, month, 20)).Withholding;

        Assert.Equal((rate, rate * 30m), (w.Declarants[0].Rate, w.Declarants[0].Monthly));
    }

    [Fact]
    public void A_rental_instalment_counts_as_entered_with_the_social_levies_shown_beside()
    {
        var result = Couple(rents: 12_000m);
        var levies = TaxRules.For(2025).RentalSocialRate * result.Withholding.RentalDeclared / 12m;

        var w = AppliedWithholding.Apply(result, [Change(1, 10m, 10m, rental: 50m)], June).Withholding;

        Assert.Equal(12 * (500m + 50m), w.Annual);
        Assert.Equal(Math.Round(50m + levies, 2, MidpointRounding.AwayFromZero), w.RentalMonthly);
    }

    [Theory]
    [InlineData(10, 10, true)]  // one household rate: the rents follow it
    [InlineData(12, 6, false)]  // individualised rates: the rents keep the computed household rate
    public void Without_an_instalment_the_rents_follow_a_common_rate_only(int a, int b, bool common)
    {
        var result = Couple(rents: 12_000m);
        var rate = common ? a : result.Withholding.Rate;

        var w = AppliedWithholding.Apply(result, [Change(1, a, b)], June).Withholding;

        Assert.Equal(Math.Round(360m * a + 240m * b + rate / 100m * result.Withholding.RentalDeclared, 2, MidpointRounding.AwayFromZero), w.Annual);
    }

    [Fact]
    public void The_safe_cut_starts_from_the_rate_in_force()
    {
        var result = TaxCalculator.Compute(new TaxInputs(2025,
            [new("A", 0m, EmploymentStatus.NonExecutive, 42_000m, 0m, Person: A), new("B", 0m, EmploymentStatus.NonExecutive, 30_000m, 0m, Person: B)],
            2, 2, 0m, 0m, 0m, null, 0m, 0m, 0m, 6_000m, 0m, 0m, 0m));
        var cut = result.Withholding.Cut!;

        // At 10 % until the cut asked in June reaches August: five months from 600 to the cut's amount.
        var applied = AppliedWithholding.Apply(result, [Change(1, 10m, 10m)], June).CutFrom(June).Withholding;
        Assert.Equal((5, Math.Round(5 * (600m - cut.Annual / 12m), 2, MidpointRounding.AwayFromZero)), (applied.Cut!.Months, applied.Cut.Less));
        Assert.Equal(applied.Balance + applied.Cut.Less, applied.Cut.Balance);

        // Already modulated at the cut's rate: nothing left to ask.
        Assert.Null(AppliedWithholding.Apply(result, [Change(1, cut.Rate, cut.Rate)], June).CutFrom(June).Withholding.Cut);
    }

    [Fact]
    public void No_safe_cut_when_the_applied_rates_leave_tax_to_pay()
    {
        var result = TaxCalculator.Compute(new TaxInputs(2025,
            [new("A", 0m, EmploymentStatus.NonExecutive, 60_000m, 0m, Person: A)], 1, 1, 0m, 0m, 0m, null, 0m, 0m, 0m, 1_000m, 0m, 0m, 0m));

        // Nothing withheld for eleven months, far too much in December.
        var w = AppliedWithholding.Apply(result, [Change(1, 0m, null), Change(12, 20m, null)], June).CutFrom(June).Withholding;

        Assert.True(w.Balance > 0m);
        Assert.Null(w.Cut);
    }

    [Theory]
    [InlineData(0, "modulation", 5, false)]
    [InlineData(13, "modulation", 5, false)]
    [InlineData(5, "other", 5, false)]
    [InlineData(5, "administration", 61, false)]
    [InlineData(5, "administration", -1, false)]
    [InlineData(5, "administration", 0, true)]
    public void A_change_needs_a_month_a_known_origin_and_a_rate_within_bounds(int month, string origin, int rate, bool ok)
        => Assert.Equal(ok, TaxChecks.WithholdingOk([new(month, origin, new Dictionary<Guid, decimal> { [A] = rate })]));

    [Fact]
    public void A_month_has_one_change_and_a_change_says_something()
    {
        Assert.False(TaxChecks.WithholdingOk([Change(5, 8m, 2m), Change(5, 7m, 2m)]));
        Assert.False(TaxChecks.WithholdingOk([Change(5, null, null)]));
        Assert.False(TaxChecks.WithholdingOk([Change(5, 8.25m, null)])); // the administration's rates have one decimal
        Assert.True(TaxChecks.WithholdingOk([Change(5, null, null, rental: 40m)]));
    }
}
