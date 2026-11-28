using Nid.Childcare.Application;
using Nid.Childcare.Contracts;
using Nid.Childcare.Domain;
using Nid.Core.Contracts;
using NodaTime;
using static Nid.Childcare.Tests.Fixture;

namespace Nid.Childcare.Tests;

/// <summary>Childcare decision 25: a month computed from data in memory, as an import re-checks a statement before anything is stored.</summary>
public class MonthAssemblerTests
{
    private static readonly ItemId Item = new(Guid.NewGuid());

    private static MonthTerms TermsOf(YearMonth month)
        => MonthTerms.For([new Terms(Item, D(2025, 9, 1), null, 4.30m, null, 0.10m, 3.80m, 3.20m, [new WeekType("Semaine type", ProgrammedWeeks, Schedule)])], [], [], month);

    [Fact]
    public void Same_figures_as_the_store_path()
    {
        var month = new YearMonth(2025, 9);
        var terms = TermsOf(month);
        var days = MonthAssembler.Prepared(terms).Select(d => d.Date.Day switch
        {
            8 => d with { Present = false, Arrival = null, Departure = null, Lunch = false, Absence = AbsenceReason.ChildSick },
            9 => d with { Departure = new LocalTime(19, 0) },
            _ => d,
        }).ToList();
        var figures = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 0m).Figures!;
        // 1.5 h extra paid as worked, declared as 2 h, the normal hours left to the pay at the normal rate.
        Assert.Equal(598.02m, figures.Declaration.NetPay);
        Assert.Equal(2m, figures.Declaration.ComplementaryHours);
        Assert.Equal(137, figures.Declaration.NormalHours); // (598.02 − 1.5 × 4.30) ÷ 4.30 = 137.57
        Assert.Equal(16, figures.Declaration.ActivityDays); // 16 × 17 ÷ 18 = 15.11, rounded up
    }

    /// <summary>Friday 2026-05-01 shares April's last week, but the hours worked that day are May's, not April's.</summary>
    [Fact]
    public void A_day_of_the_next_month_counts_in_its_own_month()
    {
        var month = new YearMonth(2026, 4);
        var terms = TermsOf(month);
        var may = MonthAssembler.Prepared(TermsOf(new YearMonth(2026, 5)))
            .Select(d => d.Date.Day == 1 ? d with { Present = true, Arrival = Arrival, Departure = Departure.PlusHours(2), Absence = null } : d).ToList();
        var days = MonthAssembler.Prepared(terms);

        var without = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 0m).Figures!;
        var with = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 0m, next: new Statement(Item, month.PlusMonths(1), false, 0m, null, [may[0]], null, 1)).Figures!;

        Assert.Equal(without.Declaration.ComplementaryHours, with.Declaration.ComplementaryHours);
    }

    private static MonthTerms Revised(LocalDate from, YearMonth month, decimal rate = 4.30m)
        => MonthTerms.For([
            new Terms(Item, D(2025, 9, 1), from.PlusDays(-1), 4.30m, null, 0.10m, 4.50m, 3.20m, [new WeekType("Semaine type", ProgrammedWeeks, Schedule)]),
            new Terms(Item, from, null, rate, null, 0.10m, 5.00m, 4.00m, [new WeekType("Semaine type", ProgrammedWeeks, Schedule)], 1.00m),
        ], [], [], month);

    /// <summary>#227: a new hourly rate from Thursday 2026-07-16 splits the mensualised pay by the template hours on each side of the date.</summary>
    [Fact]
    public void A_revision_taking_effect_mid_month_splits_the_base_pay_at_its_date()
    {
        var terms = Revised(D(2026, 7, 16), new YearMonth(2026, 7), 4.50m);
        // Monday the 20th goes home two hours late and Monday the 13th is an unpaid absence: each at its own day's rate. (The week of
        // the 16th has 14 July off, paid, which would offset two hours late that week.)
        var days = MonthAssembler.Prepared(terms).Select(d => d.Date.Day switch
        {
            13 => d with { Present = false, Arrival = null, Departure = null, Absence = AbsenceReason.ChildSick },
            20 => d with { Departure = d.Departure!.Value.PlusHours(2) },
            _ => d,
        }).ToList();
        var plan = terms.Plan;
        var potential = days.Sum(d => plan.HoursOn(d.Date));
        var before = days.Where(d => d.Date.Day < 16).Sum(d => plan.HoursOn(d.Date));
        var annual = Mensualisation.AnnualHours(plan.Types);
        var (oldPay, newPay) = (Mensualisation.BasePay(4.30m, annual), Mensualisation.BasePay(4.50m, annual));

        var figures = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 0m).Figures!;

        var (oldBase, newBase) = (Mensualisation.Round(oldPay * before / potential), Mensualisation.Round(newPay * (potential - before) / potential));
        var deduction = Mensualisation.Round(oldPay * plan.HoursOn(D(2026, 7, 13)) / potential);
        Assert.Equal(oldBase + newBase, figures.BasePay);
        Assert.Equal(deduction, figures.Deduction);
        Assert.Equal(ExtraHours.Pay(2m, 0m, 4.50m, 0.10m), figures.ExtraPay);
        Assert.Equal((int)Math.Floor((oldBase - deduction) / 4.30m + newBase / 4.50m), figures.Declaration.NormalHours);
        Assert.NotEqual(Mensualisation.BasePay(4.30m, annual), figures.BasePay);
    }

    /// <summary>A revision taking effect on Friday 2026-07-31 prices that day's upkeep, lunch and snack, the days before keep the old prices.</summary>
    [Fact]
    public void A_revision_taking_effect_mid_month_prices_its_own_days()
    {
        var terms = Revised(D(2026, 7, 31), new YearMonth(2026, 7));
        var days = MonthAssembler.Prepared(terms).Select(d => d.Date.Day == 31 ? d with { Snack = true } : d).ToList();
        var before = days.Count(d => d.Present) - 1;

        var figures = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 0m).Figures!;

        // 9.5 h a day: 4.50 × 9.5 ÷ 9 = 4.75 before, 5.00 × 9.5 ÷ 9 = 5.28 on the 31st.
        Assert.Equal(before * 4.75m + 5.28m, figures.Declaration.Upkeep);
        Assert.Equal(before * 3.20m + 4.00m + 1.00m, figures.Declaration.Meals);
        Assert.Equal((before * 3.20m + 4.00m, 1.00m), Upkeep.MealCharges(days, terms.On));
    }

    [Fact]
    public void A_revision_from_the_first_prices_the_whole_month_as_before()
    {
        var terms = Revised(D(2026, 7, 1), new YearMonth(2026, 7));
        var days = MonthAssembler.Prepared(terms);
        var present = days.Count(d => d.Present);

        var figures = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 0m).Figures!;

        Assert.Equal(Upkeep.Month(days, terms.Contract), (figures.Declaration.Upkeep, figures.Declaration.Meals));
        Assert.Equal((present * 5.28m, present * 4.00m), (figures.Declaration.Upkeep, figures.Declaration.Meals));
    }

    /// <summary>Decision 30.</summary>
    [Fact]
    public void Declared_amounts_replace_the_computed_ones_and_the_parts_still_add_up()
    {
        var terms = TermsOf(new YearMonth(2025, 9));
        var days = MonthAssembler.Prepared(terms);
        var computed = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 10m).Figures!;
        var figures = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 10m, new DeclaredFigures(600m, 50m, 40m)).Figures!;

        Assert.Equal(600m, figures.Declaration.NetPay);
        Assert.Equal(50m, figures.Declaration.Upkeep);
        Assert.Equal(40m, figures.Declaration.Meals);
        Assert.Equal(680m, figures.Cost);
        Assert.Equal(640m, figures.TaxBase);
        Assert.Equal(600m, figures.BasePay - figures.Deduction + figures.ExtraPay + figures.PaidLeavePay);
        Assert.Equal(computed.BasePay, figures.BasePay);

        var onlyMeals = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 10m, new DeclaredFigures(null, null, 40m)).Figures!;
        Assert.Equal(computed.Declaration.NetPay, onlyMeals.Declaration.NetPay);
        Assert.Equal(computed.Declaration.Upkeep, onlyMeals.Declaration.Upkeep);
    }

    /// <summary>Decision 30: entered hours are paid, and the other fields replace the month's as they are.</summary>
    [Fact]
    public void Declared_hours_and_days_replace_the_computed_ones()
    {
        var terms = TermsOf(new YearMonth(2025, 9));
        var days = MonthAssembler.Prepared(terms);
        var computed = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 0m).Figures!;
        var figures = MonthAssembler.Evaluate(terms, days, [], [], null, 0m, 0m,
            new DeclaredFigures(NormalHours: 120, ActivityDays: 11, PaidLeaveDays: 3, ComplementaryHours: 2m, OvertimeHours: 1m)).Figures!;

        var declaration = figures.Declaration;
        Assert.Equal((120, 11, 3, 2m, 1m), (declaration.NormalHours, declaration.ActivityDays, declaration.PaidLeaveDays!.Value, declaration.ComplementaryHours, declaration.OvertimeHours));
        Assert.Equal(ExtraHours.Pay(2m, 1m, 4.30m, 0.10m), figures.ExtraPay);
        Assert.Equal(computed.Declaration.NetPay + figures.ExtraPay - computed.ExtraPay, declaration.NetPay);
    }

    [Fact]
    public void June_without_its_reference_months_has_no_figures()
    {
        var terms = TermsOf(new YearMonth(2026, 6));
        var evaluation = MonthAssembler.Evaluate(terms, MonthAssembler.Prepared(terms), [], [], null, 0m, 0m);
        Assert.Null(evaluation.Figures);
        Assert.NotEmpty(evaluation.Missing);
    }

    /// <summary>Code du travail L3141-24: the tenth of June 2027 is taken on the reference period's pay, the leave paid in June 2026 included.</summary>
    [Fact]
    public void The_tenth_counts_last_junes_leave_pay()
    {
        var validated = new List<Statement>();
        for (var m = new YearMonth(2025, 9); m.CompareTo(new YearMonth(2027, 6)) < 0; m = m.PlusMonths(1))
        {
            var t = TermsOf(m);
            var d = MonthAssembler.Prepared(t);
            validated.Add(new Statement(Item, m, true, 0m, 0m, d, MonthAssembler.Evaluate(t, d, [], validated, validated.LastOrDefault(), 0m, 0m).Figures!, 1));
        }
        var terms = TermsOf(new YearMonth(2027, 6));
        var june = MonthAssembler.Evaluate(terms, MonthAssembler.Prepared(terms), [], validated, validated[^1], 0m, 0m).Figures!;

        var lastJune = validated.Single(s => s.Month == new YearMonth(2026, 6)).Figures!.PaidLeavePay;
        var reference = validated.Where(s => s.Month.CompareTo(new YearMonth(2026, 6)) >= 0)
            .Sum(s => s.Figures!.BasePay - s.Figures.Deduction + s.Figures.ExtraPay + s.Figures.PaidLeavePay);
        Assert.True(lastJune > 0m);
        Assert.Equal(Mensualisation.Round(reference / 10m), june.PaidLeavePay);
    }

    private static IReadOnlyList<WeekdaySlot> Days(LocalTime tuesdayDeparture)
        => [.. new[] { IsoDayOfWeek.Monday, IsoDayOfWeek.Tuesday, IsoDayOfWeek.Thursday, IsoDayOfWeek.Friday }
            .Select(d => new WeekdaySlot(d, new LocalTime(8, 15), d == IsoDayOfWeek.Tuesday ? tuesdayDeparture : new LocalTime(18, 0), true))];

    /// <summary>The household's two weeks from Monday 2025-09-01: the exception moves the week of 2025-09-08 from Courte to Longue.</summary>
    [Fact]
    public void An_override_changes_the_days_the_month_prepares()
    {
        Terms[] revisions = [new(Item, D(2025, 9, 1), null, 4.40m, null, 0.10m, 3.80m, 3.20m,
            [new WeekType("Longue", 23, Days(new LocalTime(18, 0))), new WeekType("Courte", 22, Days(new LocalTime(16, 45)))])];
        var month = new YearMonth(2025, 9);
        LocalTime? TuesdayDeparture(MonthTerms terms) => MonthAssembler.Prepared(terms).Single(d => d.Date == D(2025, 9, 9)).Departure;

        Assert.Equal(new LocalTime(16, 45), TuesdayDeparture(MonthTerms.For(revisions, [], [], month)));
        var moved = MonthTerms.For(revisions, [], [new WeekOverride(D(2025, 9, 8), 0)], month);
        Assert.Equal(new LocalTime(18, 0), TuesdayDeparture(moved));
        Assert.Equal(0, moved.Plan.TypeOf(D(2025, 9, 9)));
    }
}
