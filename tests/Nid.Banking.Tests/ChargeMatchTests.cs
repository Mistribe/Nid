using Nid.Banking.Domain;
using NodaTime;

namespace Nid.Banking.Tests;

public class ChargeMatchTests
{
    private static LocalDate D(int month, int day) => new(2026, month, day);

    private static Line L(LocalDate on, decimal amount, string currency = "EUR") => new(Guid.NewGuid(), Guid.NewGuid(), on, amount, currency, "STEM");

    private static Due C(int index, LocalDate on, decimal amount, bool credit = false, string currency = "EUR", int tolerance = 5)
        => new(index, on, amount, credit, currency, tolerance);

    [Fact]
    public void Same_amount_within_tolerance_agrees()
    {
        var line = L(D(3, 7), -12.99m);
        var charge = C(0, D(3, 5), 12.99m);
        Assert.Equal([0], ChargeMatch.Near(line, [charge]));
        Assert.True(ChargeMatch.Agrees(line, charge, null));
    }

    [Theory]
    [InlineData(1800.00, true)]
    [InlineData(2200.00, true)]
    [InlineData(1799.99, false)]
    [InlineData(2200.01, false)]
    public void An_income_payment_agrees_within_its_spread(decimal amount, bool agrees)
        => Assert.Equal(agrees, ChargeMatch.Agrees(L(D(3, 28), amount), C(0, D(3, 27), 2000m, credit: true) with { Spread = 0.10m }, null));

    [Theory]
    [InlineData(1800.00, true)]
    [InlineData(3500.00, true)] // a bonus paid with the pay
    [InlineData(1799.99, false)]
    public void An_income_payment_open_above_agrees_with_a_bonus_on_top(decimal amount, bool agrees)
        => Assert.Equal(agrees, ChargeMatch.Agrees(L(D(3, 28), amount), C(0, D(3, 27), 2000m, credit: true) with { Spread = 0.10m, Above = true }, null));

    [Fact]
    public void A_foreign_income_payment_open_above_agrees_with_a_bonus_on_top()
        => Assert.True(ChargeMatch.Agrees(L(D(3, 28), 3500m), C(0, D(3, 27), 2000m, credit: true, currency: "USD") with { Spread = 0.10m, Above = true }, 1900m));

    [Fact]
    public void An_income_paid_a_little_less_is_paid()
        => Assert.True(ChargeMatch.Paid(C(0, D(3, 27), 2000m, credit: true) with { Spread = 0.10m }, [L(D(3, 28), 1950m)]));

    [Fact]
    public void A_charge_outside_tolerance_is_not_near()
        => Assert.Empty(ChargeMatch.Near(L(D(3, 11), -12.99m), [C(0, D(3, 5), 12.99m)]));

    [Theory]
    [InlineData(6, true)] // due the 1st, usually taken the 5th
    [InlineData(10, true)]
    [InlineData(11, false)]
    [InlineData(-3, true)] // still near its own date
    public void A_charge_is_near_its_usual_day_too(int late, bool expected)
        => Assert.Equal(expected, ChargeMatch.Near(L(D(3, 1).PlusDays(late - 1), -20m), [C(0, D(3, 1), 20m) with { Delay = 4 }]).Count == 1);

    [Fact]
    public void The_nearest_usual_day_wins_over_the_nearest_date()
        => Assert.Equal([0, 1], ChargeMatch.Near(L(D(3, 28), -20m), [C(0, D(3, 1), 20m) with { Delay = 27 }, C(1, D(4, 1), 20m) with { Delay = 27 }]));

    [Fact]
    public void The_usual_delay_is_the_median_of_the_last_links()
    {
        (string?, LocalDate)[] links =
        [
            ("2026-01-01", D(1, 31)), // the seventh last: out
            ("2026-02-01", D(2, 5)), ("2026-03-01", D(3, 5)), ("2026-04-01", D(4, 7)), ("2026-05-01", D(5, 5)), ("2026-06-01", D(6, 6)), ("2026-07-01", D(7, 20)),
            ("insurance:2026-07-01", D(7, 1)), ("purchase:0a1b", D(7, 2)), ("rent:2026-07", D(7, 9)), (null, D(7, 3)),
        ];
        Assert.Equal(4, ChargeDelay.Usual("", links));
        Assert.Equal(0, ChargeDelay.Usual("insurance", links));
        Assert.Equal(0, ChargeDelay.Usual("rent", links));
        Assert.Equal(-2, ChargeDelay.Usual("cost:0a1b", [("cost:0a1b:2026-03-05", D(3, 3))]));
        Assert.Equal(0, ChargeDelay.Usual("", []));
    }

    [Fact]
    public void A_credit_never_matches_a_debit_charge()
        => Assert.Empty(ChargeMatch.Near(L(D(3, 5), 12.99m), [C(0, D(3, 5), 12.99m)]));

    [Fact]
    public void Nearest_date_comes_first()
        => Assert.Equal([1, 0], ChargeMatch.Near(L(D(3, 5), -5m), [C(0, D(3, 7), 5m), C(1, D(3, 5), 5m)]));

    [Fact]
    public void A_foreign_charge_agrees_within_three_percent()
    {
        var charge = C(0, D(3, 5), 11m, currency: "USD");
        Assert.True(ChargeMatch.Agrees(L(D(3, 5), -10.49m), charge, 10.20m));
        Assert.False(ChargeMatch.Agrees(L(D(3, 5), -10.52m), charge, 10.20m));
    }

    [Fact]
    public void A_foreign_charge_without_rate_is_null()
        => Assert.Null(ChargeMatch.Agrees(L(D(3, 5), -10.49m), C(0, D(3, 5), 11m, currency: "USD"), null));

    [Fact]
    public void Two_equal_charges_are_no_candidate()
        => Assert.Null(ChargeMatch.SingleCandidate(L(D(3, 5), -9.99m), [C(0, D(3, 4), 9.99m), C(1, D(3, 6), 9.99m)], _ => null));

    [Fact]
    public void One_agreeing_charge_among_near_ones_is_the_candidate()
        => Assert.Equal(1, ChargeMatch.SingleCandidate(L(D(3, 5), -9.99m), [C(0, D(3, 4), 19.99m), C(1, D(3, 6), 9.99m)], _ => null));

    [Theory]
    [InlineData(5, -13.99, 31, false)] // a price change, one line a month
    [InlineData(5, -80.00, 5, true)]
    [InlineData(5, -80.00, 6, false)]
    [InlineData(5, -12.99, 0, false)] // the same amount twice
    public void Two_amounts_too_close_to_be_two_charges(int tolerance, double amount, int days, bool expected)
        => Assert.Equal(expected, ChargeMatch.SeveralAmounts([L(D(3, 5).PlusDays(days), (decimal)amount), L(D(3, 5), -12.99m), L(D(2, 5), -12.99m)], tolerance));

    [Theory]
    [InlineData(-400.00, -600.00, 0, true)] // 1 000 in two lines
    [InlineData(-400.00, -600.00, 6, false)] // the second is not near the charge
    [InlineData(-400.00, -500.00, 0, false)]
    [InlineData(-400.00, 600.00, 0, false)] // a refund is not a part
    public void Lines_near_a_charge_that_add_up_to_it_pay_it_in_parts(double first, double second, int late, bool expected)
        => Assert.Equal(expected, ChargeMatch.PaidInParts([L(D(3, 4), (decimal)first), L(D(3, 7).PlusDays(late), (decimal)second)], C(0, D(3, 5), 1000m)));

    [Theory]
    [InlineData(new double[0], false)]
    [InlineData(new[] { -20.0 }, true)]
    [InlineData(new[] { -22.0 }, true)]
    [InlineData(new[] { -12.0 }, false)] // a first part
    [InlineData(new[] { -12.0, -8.0 }, true)]
    [InlineData(new[] { 20.0 }, false)] // a refund pays nothing
    public void A_charge_is_paid_when_its_lines_add_up_to_it(double[] linked, bool expected)
        => Assert.Equal(expected, ChargeMatch.Paid(C(0, D(3, 5), 20m), linked.Select(a => L(D(3, 5), (decimal)a))));

    [Theory]
    [InlineData("2026-10-05", "")]
    [InlineData("insurance:2026-10-05", "insurance")]
    [InlineData("cost:0a1b:2026-10-05", "cost:0a1b")]
    [InlineData("rent:2026-10", "rent")]
    [InlineData("purchase:0a1b", "")]
    [InlineData("payment:2026-10-27", "payment")] // an income's pay, whichever phase pays it
    public void A_charge_family_is_its_key_without_the_date(string key, string expected) => Assert.Equal(expected, ChargeFamily.Of(key));
}
