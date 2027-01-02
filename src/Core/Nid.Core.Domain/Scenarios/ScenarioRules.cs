using Nid.Core.Contracts;
using NodaTime;

namespace Nid.Core.Domain.Scenarios;

/// <summary>Property purchase scenario spec §3: the limits of a document and its balance. Fields are the camelCase wire paths.</summary>
public static class ScenarioRules
{
    public const int MaxLoans = 4;
    public const int MinLoanMonths = 12;
    public const int MaxLoanMonths = 420;
    public const int MaxHorizonYears = 30;

    /// <summary>The pre-filled annual rates per class, as fractions: the household's defaults.</summary>
    public static IReadOnlyDictionary<string, decimal> Defaults => ProjectionDefaults.ClassRates;

    /// <summary>Every refusal of the document; empty when valid. A purchase date in the past is not refused (it is warned about).</summary>
    public static IReadOnlyList<(string Field, string Message)> Check(PropertyPurchase doc, LocalDate today)
    {
        var errors = new List<(string, string)>();
        void Refuse(string field, string message) => errors.Add((field, message));
        void NotNegative(string field, decimal value)
        {
            if (value < 0m) Refuse(field, "Must not be negative.");
        }

        if (doc.Price <= 0m) Refuse("price", "Must be greater than zero.");
        NotNegative("notaryFees", doc.NotaryFees);
        NotNegative("agencyFees", doc.AgencyFees);
        NotNegative("otherCosts", doc.OtherCosts);
        NotNegative("monthlyCharges", doc.MonthlyCharges);
        NotNegative("currentRent", doc.CurrentRent);
        NotNegative("expectedRent", doc.ExpectedRent);
        if (doc.VacancyMonths is < 0 or > 12) Refuse("vacancyMonths", "Must be from 0 to 12.");
        if (doc.RentalRegime is not (null or "micro" or "real")) Refuse("rentalRegime", "Must be micro, real or empty.");

        var seen = new HashSet<ItemId>();
        for (var i = 0; i < doc.Funding.Count; i++)
        {
            if (doc.Funding[i].Amount <= 0m) Refuse($"funding[{i}].amount", "Must be greater than zero.");
            if (!seen.Add(doc.Funding[i].Item)) Refuse($"funding[{i}].item", "An envelope can be used only once.");
        }

        if (doc.Sale is { } sale)
        {
            errors.AddRange(Amounts(sale.Price, sale.AgencyFees, sale.Penalties).Select(e => ($"sale.{e.Field}", e.Message)));
            if (sale.SaleOn > doc.PurchaseOn) Refuse("sale.saleOn", "Must not be after the purchase.");
        }

        if (doc.Loans.Count is < 1 or > MaxLoans) Refuse("loans", $"Between 1 and {MaxLoans} loans.");
        for (var i = 0; i < doc.Loans.Count; i++)
        {
            var loan = doc.Loans[i];
            var at = $"loans[{i}]";
            if (loan.Amount <= 0m) Refuse($"{at}.amount", "Must be greater than zero.");
            NotNegative($"{at}.rate", loan.Rate);
            if (loan.Months is < MinLoanMonths or > MaxLoanMonths) Refuse($"{at}.months", $"Must be from {MinLoanMonths} to {MaxLoanMonths}.");
            NotNegative($"{at}.fileFees", loan.FileFees);
            NotNegative($"{at}.guaranteeFees", loan.GuaranteeFees);
            NotNegative($"{at}.insurance.value", loan.Insurance.Value);
            if (loan.Deferral is { } deferral && (deferral.Months < 1 || deferral.Months >= loan.Months))
                Refuse($"{at}.deferral.months", "Must be at least 1 and shorter than the loan.");
        }

        var a = doc.Assumptions;
        if (a.HorizonYears is < 1 or > MaxHorizonYears) Refuse("assumptions.horizonYears", $"Must be from 1 to {MaxHorizonYears}.");
        NotNegative("assumptions.monthlySavings", a.MonthlySavings);
        if (!AllocationClasses.All.Contains(a.SavingsClass)) Refuse("assumptions.savingsClass", "Unknown asset class.");
        foreach (var key in a.ClassRates.Keys.Where(k => !AllocationClasses.All.Contains(k)))
            Refuse($"assumptions.classRates.{key}", "Unknown asset class.");

        return errors;
    }

    /// <summary>
    /// Issue #416: every refusal of a sale document; empty when valid. A sale date in the past is not refused (it is taken today and
    /// warned about); one past the horizon is, the projection would not see it.
    /// </summary>
    public static IReadOnlyList<(string Field, string Message)> Check(SaleScenario doc, LocalDate today)
    {
        var errors = Amounts(doc.Price, doc.AgencyFees, doc.Penalties);
        if (doc.HorizonYears is < 1 or > MaxHorizonYears) errors.Add(("horizonYears", $"Must be from 1 to {MaxHorizonYears}."));
        else if (doc.SaleOn > today.PlusYears(doc.HorizonYears)) errors.Add(("saleOn", "Must fall within the horizon."));
        return errors;
    }

    /// <summary>The refusals of a sale's amounts, in a sale scenario or in a purchase's.</summary>
    private static List<(string Field, string Message)> Amounts(decimal price, decimal agencyFees, decimal penalties)
    {
        var errors = new List<(string, string)>();
        if (price <= 0m) errors.Add(("price", "Must be greater than zero."));
        if (agencyFees < 0m) errors.Add(("agencyFees", "Must not be negative."));
        else if (agencyFees >= price && price > 0m) errors.Add(("agencyFees", "Must be below the price."));
        if (penalties < 0m) errors.Add(("penalties", "Must not be negative."));
        return errors;
    }

    /// <summary>
    /// (price + acquisition fees + loan fees) − (funding + loans + <paramref name="fromSale"/>, the down payment the sale gives);
    /// <c>null</c> when within 1 €.
    /// </summary>
    public static decimal? FundingGap(PropertyPurchase doc, decimal fromSale = 0m)
    {
        var gap = Unfunded(doc) - fromSale;
        return Math.Abs(gap) <= 1m ? null : gap;
    }

    /// <summary>What the purchase takes of the sale's <paramref name="netSeller"/>: what the envelopes and the loans leave to pay; the rest is savings.</summary>
    public static decimal FromSale(PropertyPurchase doc, decimal netSeller) => TakenFromSale(Unfunded(doc), netSeller);

    /// <summary>
    /// The down payment before any loan is known: the envelopes, then what the purchase still needs of the sale's <paramref name="netSeller"/>;
    /// <c>ToBorrow</c> is the rest of the cost, 0 when the down payment covers it.
    /// </summary>
    public static (decimal Total, decimal FromSale, decimal ToBorrow) DownPayment(decimal cost, decimal envelopes, decimal netSeller)
    {
        var fromSale = TakenFromSale(cost - envelopes, netSeller);
        return (envelopes + fromSale, fromSale, Math.Max(cost - envelopes - fromSale, 0m));
    }

    private static decimal TakenFromSale(decimal unfunded, decimal netSeller) => Math.Clamp(unfunded, 0m, Math.Max(netSeller, 0m));

    /// <summary>The purchase's cost less its envelopes and loans, before any sale.</summary>
    private static decimal Unfunded(PropertyPurchase doc)
    {
        var needs = doc.Price + doc.NotaryFees + doc.AgencyFees + doc.OtherCosts + doc.Loans.Sum(l => l.FileFees + l.GuaranteeFees);
        return needs - (doc.Funding.Sum(f => f.Amount) + doc.Loans.Sum(l => l.Amount));
    }
}
