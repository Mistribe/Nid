using Nid.Core.Contracts;
using Nid.Core.Domain.Projection;
using Nid.Core.Domain.Scenarios;
using NodaTime;

namespace Nid.Core.Tests;

/// <summary>A purchase paid for, in part or whole, by the sale of a property the household owns.</summary>
public class PurchaseSaleTests
{
    private static readonly LocalDate Today = new(2026, 10, 22);
    private static readonly LocalDate Sold = new(2026, 11, 10);
    private static readonly LocalDate Bought = new(2026, 12, 1);
    private static readonly ItemId Home = ItemId.New();

    /// <summary>300 000 to pay with a 200 000 loan: 100 000 left to find.</summary>
    private static PropertyPurchase Doc(PurchaseSale? sale = null, decimal loan = 200_000m) => new(
        1, PurchaseUse.Primary, Bought, 300_000m, 0m, 0m, 0m, 0m, 0m, 0m, 0, null, [],
        [new ScenarioLoan("Loan", loan, 0m, 240, null, new ScenarioInsurance(ScenarioInsuranceKind.FixedMonthly, 0m), 0m, 0m)],
        new ScenarioAssumptions(1, new Dictionary<string, decimal>(), 0m, 0m, AllocationClasses.Cash))
    {
        Sale = sale,
    };

    private static PurchaseSale Sale(LocalDate? on = null, decimal price = 250_000m, decimal fees = 10_000m, decimal penalties = 0m)
        => new(Home, on ?? Sold, price, fees, penalties);

    private static IReadOnlyList<RealEstateMonth> Months(Func<int, RealEstateMonth> at) => Enumerable.Range(0, 24).Select(at).ToList();

    private static YearMonth Month(int k) => Today.ToYearMonth().PlusMonths(k);

    /// <summary>A home worth 250 000 with 100 000 owed and 500 a month, sold in month 1 for <paramref name="proceeds"/> net.</summary>
    private static ScenarioFacts Facts(decimal proceeds, decimal rent = 0m, decimal costs = 0m, decimal propertyCosts = 0m) => new(
        Today, 5_000m, 0m, propertyCosts, [], Months(k => new RealEstateMonth(Month(k), 250_000m, 100_000m, 500m)),
        [new SimulatedLoan("Loan", Enumerable.Range(1, 240).Select(n => new SimulatedPayment(n, Bought.PlusMonths(n), 1_000m, 0m, 1_000m, 0m, 200_000m - 1_000m * n)).ToList(), 0m)],
        0m, rent)
    {
        Sale = new PurchaseSaleFacts(Sold, 0m,
            new SaleOutcome(Guid.NewGuid(), 1, proceeds, costs - rent) { Settled = 100_000m, LoanPayments = 500m, MonthlyCosts = costs, MonthlyRent = rent },
            Months(k => k < 1 ? new RealEstateMonth(Month(k), 250_000m, 100_000m, 500m) : new RealEstateMonth(Month(k), 0m, 0m, 0m))),
    };

    [Theory]
    [InlineData(140_000, 100_000)] // more than needed: the rest is savings
    [InlineData(60_000, 60_000)]   // less: a gap is left
    [InlineData(-5_000, 0)]        // the loans owe more than the price
    public void The_purchase_takes_what_it_needs_of_the_net_seller(decimal netSeller, decimal expected)
        => Assert.Equal(expected, ScenarioRules.FromSale(Doc(Sale()), netSeller));

    [Theory]
    [InlineData(30_000, 0, 30_000, 0, 190_000)]
    [InlineData(30_000, 100_000, 130_000, 100_000, 90_000)]
    [InlineData(30_000, 500_000, 220_000, 190_000, 0)]  // the sale's surplus is no down payment
    [InlineData(30_000, -5_000, 30_000, 0, 190_000)]    // nor is its shortfall
    [InlineData(250_000, 100_000, 250_000, 0, 0)]       // the envelopes alone are enough
    public void The_down_payment_adds_the_envelopes_and_the_sale_and_leaves_the_rest_to_borrow(
        decimal envelopes, decimal netSeller, decimal total, decimal fromSale, decimal toBorrow)
        => Assert.Equal((total, fromSale, toBorrow), ScenarioRules.DownPayment(220_000m, envelopes, netSeller));

    [Fact]
    public void A_sale_closes_the_gap_and_a_surplus_opens_none()
    {
        Assert.Equal(100_000m, ScenarioRules.FundingGap(Doc()));
        Assert.Null(ScenarioRules.FundingGap(Doc(), ScenarioRules.FromSale(Doc(), 140_000m)));
        Assert.Equal(40_000m, ScenarioRules.FundingGap(Doc(), ScenarioRules.FromSale(Doc(), 60_000m)));
        // Overfunded by its loan alone: the gap stays told, the sale is all savings.
        Assert.Equal(-50_000m, ScenarioRules.FundingGap(Doc(loan: 350_000m), ScenarioRules.FromSale(Doc(loan: 350_000m), 140_000m)));
    }

    [Fact]
    public void A_sale_is_checked_at_its_own_fields()
    {
        Assert.Empty(ScenarioRules.Check(Doc(Sale(Bought)), Today));
        Assert.Equal(["sale.saleOn"], ScenarioRules.Check(Doc(Sale(Bought.PlusDays(1))), Today).Select(e => e.Field));
        Assert.Equal(["sale.price", "sale.penalties"], ScenarioRules.Check(Doc(Sale(price: 0m, penalties: -1m)), Today).Select(e => e.Field));
        Assert.Equal(["sale.agencyFees"], ScenarioRules.Check(Doc(Sale(fees: 250_000m)), Today).Select(e => e.Field));
    }

    [Fact]
    public void The_sold_propertys_loan_rent_and_charges_leave_the_capacity()
    {
        var facts = Facts(140_000m, rent: 800m, costs: 150m, propertyCosts: 200m);

        var r = ScenarioCalculator.Capacity(Doc(Sale()), facts);

        Assert.Equal(500m / (5_000m - 0.3m * 800m), r.DebtRatioBefore);
        Assert.Equal(1_000m / (5_000m - 800m), r.DebtRatioAfter);
        Assert.Equal(5_000m - 500m - 200m, r.LeftBefore);
        Assert.Equal(5_000m - 800m - 1_000m - 50m, r.LeftAfter);
        Assert.Equal(40_000m, r.SavingsAfterByLiquidity[AllocationLiquidity.Available]);
    }

    [Fact]
    public void Charges_not_paid_this_month_are_not_saved()
        => Assert.Equal(4_000m, ScenarioCalculator.Capacity(Doc(Sale()), Facts(140_000m, costs: 150m)).LeftAfter);

    [Fact]
    public void The_net_worth_trades_the_sold_home_for_the_bought_one()
    {
        var doc = Doc(Sale());
        var facts = Facts(140_000m);

        var r = ScenarioCalculator.Project(doc, facts, ScenarioCalculator.Capacity(doc, facts));

        Assert.Equal((150_000m, 150_000m), (r.Points[1].Without, r.Points[1].With));
        // November: 150 000 of equity becomes 140 000 of cash, the 10 000 of agency fees gone.
        Assert.Equal(140_000m, r.Points[2].With);
        // December: 40 000 left of it and 300 000 − 200 000 of the new home; the old loan's 500 is no longer paid.
        Assert.Equal(140_500m, r.Points[3].With);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void A_sale_that_does_not_repay_its_loans_empties_the_savings()
    {
        var doc = Doc(Sale());
        var facts = Facts(-5_000m);

        var r = ScenarioCalculator.Project(doc, facts, ScenarioCalculator.Capacity(doc, facts));

        Assert.Equal(new YearMonth(2026, 11), r.SavingsExhaustedIn);
    }

    [Fact]
    public void In_a_projection_the_purchase_takes_its_part_of_the_sale_in_its_month()
    {
        var inputs = new ProjectionInputs(Today, 12, [], Enumerable.Repeat(0m, 13).ToList(), [], 0m,
            new ProjectionAssumptions(new Dictionary<string, decimal> { [AllocationClasses.Cash] = 0m }, 0m, null, AllocationClasses.Cash, true), []);
        var sold = new RealEstateProjection([], []) { Sales = [new SaleOutcome(Guid.NewGuid(), 1, 140_000m, 0m)] };

        var applied = ScenarioEvents.Apply(inputs, Today, 12, [], sold, new Dictionary<Guid, decimal>(),
            [new ScenarioPurchase(2, Doc(Sale()), [], 0m) { FromSale = 100_000m }], 0m, [], [], []);

        Assert.Equal((140_000m, -100_000m), (applied.CashFlows![1], applied.CashFlows[2]));
    }
}
